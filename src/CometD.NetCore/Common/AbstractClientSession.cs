using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Bayeux.Client;

namespace CometD.NetCore.Common
{
    /// <summary> <p>Partial implementation of {@link ClientSession}.</p>
    /// <p>It handles extensions and batching, and provides utility methods to be used by subclasses.</p>
    /// </summary>
    public abstract class AbstractClientSession : IClientSession
    {
        private readonly ConcurrentDictionary<string, object> _attributes = new ConcurrentDictionary<string, object>();
        private readonly ThreadSafeList<IExtension> _extensions = new ThreadSafeList<IExtension>();
        private readonly object _asyncLock = new object();
        private int _batch;
        private int _idGen;
        private Task _asyncTail = Task.CompletedTask;
        private CancellationTokenSource _asyncCts = new CancellationTokenSource();

        public void AddExtension(IExtension extension)
        {
            _extensions.Add(extension);
        }

        public void RemoveExtension(IExtension extension)
        {
            _extensions.Remove(extension);
        }

        public abstract void Handshake();

        public abstract void Handshake(IDictionary<string, object> fields);

        public IClientSessionChannel GetChannel(string channelId)
        {
            // default
            return GetChannel(channelId, ReplayToken.NewEvents);
        }

        public IClientSessionChannel GetChannel(string channelId, long replayId)
        {
            return GetChannel(channelId, new ReplayToken(replayId));
        }

        /// <summary>
        /// Returns the channel, creating it with the replay token if it does not exist yet.
        /// An existing channel keeps the token it has.
        /// </summary>
        /// <param name="channelId">The specific or wild channel name.</param>
        /// <param name="replayToken">The replay token for a new channel.</param>
        /// <returns>A channel scoped by this session.</returns>
        public IClientSessionChannel GetChannel(string channelId, ReplayToken replayToken)
        {
            Channels.TryGetValue(channelId, out var channel);

            if (channel == null)
            {
                var id = NewChannelId(channelId);
                var new_channel = NewChannel(id, replayToken);

                if (Channels.ContainsKey(channelId))
                {
                    channel = Channels[channelId];
                }
                else
                {
                    Channels[channelId] = new_channel;
                }

                if (channel == null)
                {
                    channel = new_channel;
                }
            }

            return channel;
        }

        public ICollection<string> AttributeNames => _attributes.Keys;

        public abstract bool Connected { get; }

        public abstract bool Handshook { get; }

        public abstract string Id { get; }

        public void Batch(Action batch)
        {
            StartBatch();
            try
            {
                batch();
            }
            finally
            {
                EndBatch();
            }
        }

        public abstract void Disconnect();

        public bool EndBatch()
        {
            if (Interlocked.Decrement(ref _batch) == 0)
            {
                SendBatch();
                return true;
            }

            return false;
        }

        public object GetAttribute(string name)
        {
            _attributes.TryGetValue(name, out var obj);
            return obj;
        }

        public object RemoveAttribute(string name)
        {
            try
            {
                var old = _attributes[name];

                if (_attributes.TryRemove(name, out var va))
                {
                    return va;
                }

                return old;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public void SetAttribute(string name, object val)
        {
            _attributes[name] = val;
        }

        public void StartBatch()
        {
            Interlocked.Increment(ref _batch);
        }

        protected bool Batching => _batch > 0;

        protected Dictionary<string, AbstractSessionChannel> Channels { get; } = new Dictionary<string, AbstractSessionChannel>();

        /// <summary> <p>Receives a message (from the server) and process it.</p>
        /// <p>Processing the message involves calling the receive {@link ClientSession.Extension extensions}
        /// and the channel {@link ClientSessionChannel.ClientSessionChannelListener listeners}.</p>
        /// </summary>
        /// <param name="message">the message received.
        /// </param>
        public void Receive(IMutableMessage message)
        {
            var id = message.Channel;
            if (id == null)
            {
                throw new ArgumentException("Bayeux messages must have a channel, " + message);
            }

            if (!ExtendReceive(message))
            {
                return;
            }

            var channel = (AbstractSessionChannel)GetChannel(id);
            var channelId = channel.ChannelId;

            channel.NotifyMessageListeners(message);
            QueueAsyncListeners(channel, message);

            foreach (var channelPattern in channelId.Wilds)
            {
                var channelIdPattern = NewChannelId(channelPattern);
                if (channelIdPattern.Matches(channelId))
                {
                    var wildChannel = (AbstractSessionChannel)GetChannel(channelPattern);
                    wildChannel.NotifyMessageListeners(message);
                }
            }
        }

        /// <summary>
        /// Gets a task that is completed when no async listener invocation is pending.
        /// </summary>
        internal Task AsyncDispatchIdle
        {
            get
            {
                lock (_asyncLock)
                {
                    return _asyncTail;
                }
            }
        }

        /// <summary>
        /// Cancels the token handed to async listeners of the current session.
        /// </summary>
        protected internal void CancelAsyncDispatch()
        {
            CancellationTokenSource cts;
            lock (_asyncLock)
            {
                cts = _asyncCts;
            }

            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <summary>
        /// Replaces a cancelled token source with a new one.
        /// </summary>
        protected internal void RenewAsyncDispatch()
        {
            lock (_asyncLock)
            {
                if (!_asyncCts.IsCancellationRequested)
                {
                    return;
                }

                var old = _asyncCts;
                _asyncCts = new CancellationTokenSource();
                _asyncTail.ContinueWith(_ => old.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }

        private void QueueAsyncListeners(AbstractSessionChannel channel, IMutableMessage message)
        {
            var snapshot = channel.AsyncSubscriptionsSnapshot();
            if (snapshot.Count == 0)
            {
                return;
            }

            lock (_asyncLock)
            {
                var token = _asyncCts.Token;
                _asyncTail = _asyncTail.ContinueWith(
                    _ => channel.InvokeAsyncListenersAsync(message, snapshot, token),
                    CancellationToken.None,
                    TaskContinuationOptions.None,
                    TaskScheduler.Default).Unwrap().ContinueWith(
                    t => { _ = t.Exception; },
                    CancellationToken.None,
                    TaskContinuationOptions.None,
                    TaskScheduler.Default);
            }
        }

        public void ResetSubscriptions()
        {
            foreach (var channel in Channels)
            {
                channel.Value.ResetSubscriptions();
            }
        }

        protected bool ExtendReceive(IMutableMessage message)
        {
            if (message.Meta)
            {
                foreach (var extension in _extensions)
                {
                    if (!extension.ReceiveMeta(this, message))
                    {
                        return false;
                    }
                }
            }
            else
            {
                foreach (var extension in _extensions)
                {
                    if (!extension.Receive(this, message))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        protected bool ExtendSend(IMutableMessage message)
        {
            if (message.Meta)
            {
                foreach (var extension in _extensions)
                {
                    if (!extension.SendMeta(this, message))
                    {
                        return false;
                    }
                }
            }
            else
            {
                foreach (var extension in _extensions)
                {
                    if (!extension.Send(this, message))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        protected abstract AbstractSessionChannel NewChannel(ChannelId channelId, long replayId);

        /// <summary>
        /// Creates a channel for a replay token. The default supports numeric tokens only.
        /// </summary>
        /// <param name="channelId">The channel ID.</param>
        /// <param name="replayToken">The replay token.</param>
        /// <returns>The new channel.</returns>
        /// <exception cref="NotSupportedException">The token is not numeric.</exception>
        protected virtual AbstractSessionChannel NewChannel(ChannelId channelId, ReplayToken replayToken)
        {
            if (replayToken.TryGetInt64(out var replayId))
            {
                return NewChannel(channelId, replayId);
            }

            throw new NotSupportedException("This session supports numeric replay tokens only.");
        }

        protected abstract ChannelId NewChannelId(string channelId);

        protected string NewMessageId()
        {
            return Convert.ToString(Interlocked.Increment(ref _idGen));
        }

        protected abstract void SendBatch();
    }
}
