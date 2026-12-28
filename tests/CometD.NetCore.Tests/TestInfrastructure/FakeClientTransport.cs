using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Client.Transport;

namespace CometD.NetCore.Tests.TestInfrastructure
{
    /// <summary>Network-free <see cref="ClientTransport"/> that records sends and replies from a script.</summary>
    public sealed class FakeClientTransport : ClientTransport
    {
        private readonly ConcurrentQueue<SendRecord> _sends = new ConcurrentQueue<SendRecord>();
        private readonly ConcurrentQueue<Exception> _callbackErrors = new ConcurrentQueue<Exception>();
        private int _pending;
        private int _abortCount;
        private int _resetCount;

        /// <summary>Creates the fake with the given transport name and options.</summary>
        public FakeClientTransport(string name = "long-polling", IDictionary<string, object> options = null)
            : base(name, options ?? new Dictionary<string, object>())
        {
        }

        /// <summary>Scripted responder; null result means the default (success for every meta message).</summary>
        public Func<SendRecord, TransportReply> Responder { get; set; }

        /// <summary>When true, replies are delivered inside <see cref="Send"/> instead of on the thread pool.</summary>
        public bool Synchronous { get; set; }

        /// <summary>Delay before an asynchronous reply to /meta/connect, to avoid busy connect loops.</summary>
        public TimeSpan ConnectDelay { get; set; } = TimeSpan.FromMilliseconds(50);

        /// <summary>Client id in default replies.</summary>
        public string ClientId { get; set; } = BayeuxMessages.DefaultClientId;

        /// <summary>Snapshot of all sends in order.</summary>
        public IReadOnlyList<SendRecord> Sends => _sends.ToArray();

        /// <summary>Exceptions thrown by listener callbacks during asynchronous delivery.</summary>
        public IReadOnlyList<Exception> CallbackErrors => _callbackErrors.ToArray();

        /// <summary>Number of <see cref="Abort"/> calls.</summary>
        public int AbortCount => _abortCount;

        /// <summary>Number of <see cref="Reset"/> calls.</summary>
        public int ResetCount => _resetCount;

        /// <summary>True while a reply is still being delivered.</summary>
        public override bool IsSending => Volatile.Read(ref _pending) > 0;

        /// <summary>Counts the call.</summary>
        public override void Abort() => Interlocked.Increment(ref _abortCount);

        /// <summary>Accepts every version.</summary>
        public override bool Accept(string version) => true;

        /// <summary>Counts the call.</summary>
        public override void Reset() => Interlocked.Increment(ref _resetCount);

        /// <summary>Records the call and delivers the scripted reply.</summary>
        public override void Send(ITransportListener listener, IList<IMutableMessage> messages, int requestTimeOut)
        {
            var record = new SendRecord(listener, messages.ToList(), requestTimeOut);
            _sends.Enqueue(record);
            var reply = Responder?.Invoke(record) ?? DefaultReply(record);
            Interlocked.Increment(ref _pending);

            if (Synchronous)
            {
                try
                {
                    Deliver(record, reply);
                }
                finally
                {
                    Interlocked.Decrement(ref _pending);
                }

                return;
            }

            var delay = record.Messages.Any(m => m.Channel == ChannelFields.META_CONNECT) ? ConnectDelay : TimeSpan.Zero;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(delay);
                    Deliver(record, reply);
                }
                catch (Exception e)
                {
                    _callbackErrors.Enqueue(e);
                }
                finally
                {
                    Interlocked.Decrement(ref _pending);
                }
            });
        }

        private static void Deliver(SendRecord record, TransportReply reply)
        {
            var listener = record.Listener;
            IList<IMessage> sent = record.Messages.Cast<IMessage>().ToList();

            if (reply.Kind != TransportReplyKind.ConnectException)
            {
                listener.OnSending(sent);
            }

            switch (reply.Kind)
            {
                case TransportReplyKind.Messages:
                    if (reply.Messages.Count > 0)
                    {
                        listener.OnMessages(reply.Messages.Select(BayeuxMessages.ToMessage).ToList());
                    }

                    break;
                case TransportReplyKind.Exception:
                    listener.OnException(reply.Error, sent);
                    break;
                case TransportReplyKind.ConnectException:
                    listener.OnConnectException(reply.Error, sent);
                    break;
                case TransportReplyKind.Expire:
                    listener.OnExpire(sent);
                    break;
                case TransportReplyKind.ProtocolError:
                    listener.OnProtocolError(reply.Info, sent);
                    break;
            }
        }

        private TransportReply DefaultReply(SendRecord record)
            => TransportReply.With(record.Messages
                .Where(m => m.Meta)
                .Select(m => (IDictionary<string, object>)BayeuxMessages.SuccessReplyTo(m, ClientId))
                .ToArray());
    }
}
