using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Bayeux.Client;
using CometD.NetCore.Client.Transport;
using CometD.NetCore.Common;
using CometD.NetCore.Tests.TestInfrastructure;

using Microsoft.Extensions.Logging;

using Xunit;

using State = CometD.NetCore.Client.BayeuxClient.State;

namespace CometD.NetCore.Tests.Client.BayeuxClientTests
{
    [Collection(AsyncApiCollection.Name)]
    public class AsyncEndToEndTests : ClientTestBase
    {
        private const string Topic = "/topic/async-e2e";

        [Fact]
        public async Task AsyncListener_SeesEventsInOrder_AndNextConnectWaitsForListener()
        {
            var timeline = new Timeline();
            var batch = 0;
            var armed = 0;
            using var server = new FakeBayeuxServer();
            server.On(ChannelFields.META_CONNECT, r =>
            {
                timeline.Add("connect");
                if (Volatile.Read(ref armed) == 0)
                {
                    return null;
                }

                var reply = BayeuxMessages.SuccessReplyTo(r.Messages[0], server.ClientId, server.ConnectTimeout);
                switch (Interlocked.Increment(ref batch))
                {
                    case 1:
                        timeline.Add("reply1");
                        return ServerReply.With(BayeuxMessages.Event(Topic, "e1"), BayeuxMessages.Event(Topic, "e2"), reply);
                    case 2:
                        timeline.Add("reply2");
                        return ServerReply.With(BayeuxMessages.Event(Topic, "e3"), reply);
                    default:
                        return null;
                }
            });
            server.Start();
            var client = NewClient(server);

            Assert.Equal(State.CONNECTING, await client.HandshakeAsync(5000));
            Reach(client, State.CONNECTED);
            var listener = new SlowListener(timeline);
            client.GetChannel(Topic).Subscribe(listener);
            server.WaitForRequest(r => r.HasChannel(ChannelFields.META_SUBSCRIBE), TimeSpan.FromSeconds(5));

            Volatile.Write(ref armed, 1);

            Eventually.True(() => timeline.Snapshot().Contains("done:e3"), "listener completed e3");
            Eventually.True(() => AfterMarker(timeline.Snapshot(), "reply2", "done:e3"), "connect after e3");
            var entries = timeline.Snapshot();
            Assert.Equal(new[] { "e1", "e2", "e3" }, listener.Seen);
            Assert.True(
                IndexOfFirstConnectAfter(entries, "reply1") > entries.IndexOf("done:e2"),
                "connect after reply1 must follow the listener for e2: " + string.Join(",", entries));
            Assert.True(
                IndexOfFirstConnectAfter(entries, "reply2") > entries.IndexOf("done:e3"),
                "connect after reply2 must follow the listener for e3: " + string.Join(",", entries));
            Assert.True(entries.IndexOf("done:e1") < entries.IndexOf("start:e2"), "listener runs serially");
            Assert.True(entries.IndexOf("done:e2") < entries.IndexOf("start:e3"), "listener runs serially (e2 before e3)");
        }

        [Fact]
        public async Task Disconnect_CancelsListenerStillAwaiting()
        {
            using var server = new FakeBayeuxServer();
            server.Start();
            var client = NewClient(server);
            await client.HandshakeAsync(5000);
            Reach(client, State.CONNECTED);
            var listener = new BlockingListener();
            client.GetChannel(Topic).Subscribe(listener);
            server.WaitForRequest(r => r.HasChannel(ChannelFields.META_SUBSCRIBE), TimeSpan.FromSeconds(5));
            server.EnqueueEvent(Topic, "block");
            await listener.Started.Task.WithTimeout();
            Assert.False(listener.Finished.Task.IsCompleted);

            client.Disconnect();

            await listener.Finished.Task.WithTimeout();
            Assert.True(listener.Cancelled);
            Reach(client, State.DISCONNECTED);
        }

        [Fact]
        public async Task MixedListeners_SyncRunsFirst_BothSeeEvery_AndUnsubscribeKeepsSubscription()
        {
            var timeline = new Timeline();
            using var server = new FakeBayeuxServer();
            server.Start();
            var client = NewClient(server);
            await client.HandshakeAsync(5000);
            Reach(client, State.CONNECTED);
            var channel = client.GetChannel(Topic);
            var sync = new TimelineSync(timeline);
            var asyncL = new SlowListener(timeline);
            channel.Subscribe(sync);
            channel.Subscribe(asyncL);
            server.WaitForRequest(r => r.HasChannel(ChannelFields.META_SUBSCRIBE), TimeSpan.FromSeconds(5));

            server.EnqueueEvent(Topic, "m1");
            server.EnqueueEvent(Topic, "m2");

            Eventually.True(() => timeline.Snapshot().Contains("done:m2"), "async saw both");
            var entries = timeline.Snapshot();
            Assert.Equal(new[] { "m1", "m2" }, sync.Seen);
            Assert.Equal(new[] { "m1", "m2" }, asyncL.Seen);
            Assert.True(entries.IndexOf("sync:m1") < entries.IndexOf("start:m1"), "sync before async for m1");
            Assert.True(entries.IndexOf("sync:m2") < entries.IndexOf("start:m2"), "sync before async for m2");

            channel.Unsubscribe(sync);
            server.EnqueueEvent(Topic, "m3");

            Eventually.True(() => asyncL.Seen.Contains("m3"), "async still receives after the sync listener is removed");
            Assert.Equal(new[] { "m1", "m2" }, sync.Seen);
            Assert.Single(server.Requests, r => r.HasChannel(ChannelFields.META_SUBSCRIBE));
            Assert.DoesNotContain(server.Requests, r => r.HasChannel(ChannelFields.META_UNSUBSCRIBE));
        }

        [Fact]
        public void Subscribe_OnNonAsyncChannel_ThrowsNotSupported_ForSubscribeAndUnsubscribe()
        {
            var channel = new SyncOnlyChannel();
            var listener = new BlockingListener();

            var subscribe = Assert.Throws<NotSupportedException>(() => channel.Subscribe(listener));
            var unsubscribe = Assert.Throws<NotSupportedException>(() => channel.Unsubscribe(listener));

            Assert.Contains(nameof(SyncOnlyChannel), subscribe.Message);
            Assert.Contains(nameof(IAsyncClientSessionChannel), unsubscribe.Message);
        }

        [Fact]
        public void Subscribe_NullArguments_Throw()
        {
            Assert.Throws<ArgumentNullException>(() => AsyncChannelExtensions.Subscribe(null, new BlockingListener()));
            Assert.Throws<ArgumentNullException>(() => AsyncChannelExtensions.Unsubscribe(null, new BlockingListener()));
            Assert.Throws<ArgumentNullException>(() => new SyncOnlyChannel().Subscribe((IAsyncMessageListener)null));
        }

        [Fact]
        public async Task ListenerCancelledByDisconnect_IsNotLogged_ButOtherCancellationIs()
        {
            var logger = new CapturingLogger();
            var session = new LoggingSession(logger);
            var channel = (LoggingChannel)session.GetChannel("/a");
            var listener = new CancellingListener();
            channel.Subscribe((IAsyncMessageListener)listener);

            session.Receive(new DictionaryMessage { Channel = "/a", Data = "one" });
            await listener.Started.Task.WithTimeout();
            session.Cancel();
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(listener.TokenWasCancelled);
            Assert.Empty(logger.Errors);

            // the same exception type with a live token is a listener bug and must be logged
            session.Renew();
            listener.ThrowUnrelatedCancellation = true;
            session.Receive(new DictionaryMessage { Channel = "/a", Data = "two" });
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Single(logger.Errors);
            Assert.Contains("OperationCanceledException", logger.Errors[0]);
        }

        private static bool AfterMarker(List<string> entries, string marker, string after)
            => IndexOfFirstConnectAfter(entries, marker) > entries.IndexOf(after);

        private static int IndexOfFirstConnectAfter(List<string> entries, string marker)
        {
            var start = entries.IndexOf(marker);
            for (var i = start + 1; start >= 0 && i < entries.Count; i++)
            {
                if (entries[i] == "connect")
                {
                    return i;
                }
            }

            return -1;
        }

        private TestClient NewClient(FakeBayeuxServer server)
            => Track(new TestClient(server.Url, new LongPollingTransport(null, new System.Collections.Specialized.NameValueCollection())));

        private sealed class Timeline
        {
            private readonly List<string> _entries = new List<string>();

            public void Add(string entry)
            {
                lock (_entries)
                {
                    _entries.Add(entry);
                }
            }

            public List<string> Snapshot()
            {
                lock (_entries)
                {
                    return new List<string>(_entries);
                }
            }
        }

        private sealed class SlowListener : IAsyncMessageListener
        {
            private readonly Timeline _timeline;
            private readonly List<string> _seen = new List<string>();

            public SlowListener(Timeline timeline) => _timeline = timeline;

            public string[] Seen
            {
                get
                {
                    lock (_seen)
                    {
                        return _seen.ToArray();
                    }
                }
            }

            public async Task OnMessageAsync(IClientSessionChannel channel, IMessage message, CancellationToken cancellationToken)
            {
                var data = (string)message.Data;
                lock (_seen)
                {
                    _seen.Add(data);
                }

                _timeline.Add("start:" + data);
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                _timeline.Add("done:" + data);
            }
        }

        private sealed class TimelineSync : IMessageListener
        {
            private readonly Timeline _timeline;
            private readonly List<string> _seen = new List<string>();

            public TimelineSync(Timeline timeline) => _timeline = timeline;

            public string[] Seen
            {
                get
                {
                    lock (_seen)
                    {
                        return _seen.ToArray();
                    }
                }
            }

            public void OnMessage(IClientSessionChannel channel, IMessage message)
            {
                var data = (string)message.Data;
                lock (_seen)
                {
                    _seen.Add(data);
                }

                _timeline.Add("sync:" + data);
            }
        }

        private sealed class BlockingListener : IAsyncMessageListener
        {
            private int _cancelled;

            public TaskCompletionSource<bool> Started { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public TaskCompletionSource<bool> Finished { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public bool Cancelled => Volatile.Read(ref _cancelled) == 1;

            public async Task OnMessageAsync(IClientSessionChannel channel, IMessage message, CancellationToken cancellationToken)
            {
                Started.TrySetResult(true);
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    Volatile.Write(ref _cancelled, 1);
                }
                finally
                {
                    Finished.TrySetResult(true);
                }
            }
        }

        private sealed class CancellingListener : IAsyncMessageListener
        {
            private int _tokenCancelled;

            public TaskCompletionSource<bool> Started { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public bool ThrowUnrelatedCancellation { get; set; }

            public bool TokenWasCancelled => Volatile.Read(ref _tokenCancelled) == 1;

            public async Task OnMessageAsync(IClientSessionChannel channel, IMessage message, CancellationToken cancellationToken)
            {
                if (ThrowUnrelatedCancellation)
                {
                    throw new OperationCanceledException("not ours");
                }

                Started.TrySetResult(true);
                try
                {
                    await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    Volatile.Write(ref _tokenCancelled, 1);
                    throw;
                }
            }
        }

        private sealed class CapturingLogger : ILogger
        {
            private readonly List<string> _errors = new List<string>();

            public List<string> Errors
            {
                get
                {
                    lock (_errors)
                    {
                        return new List<string>(_errors);
                    }
                }
            }

            public IDisposable BeginScope<TState>(TState state) => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
            {
                if (logLevel == LogLevel.Error)
                {
                    lock (_errors)
                    {
                        _errors.Add(formatter(state, exception));
                    }
                }
            }
        }

        // The BayeuxClient does not hand its logger to its channels, so the log path is driven through the base session.
        private sealed class LoggingSession : AbstractClientSession
        {
            private readonly ILogger _logger;

            public LoggingSession(ILogger logger) => _logger = logger;

            public override bool Connected => false;

            public override bool Handshook => false;

            public override string Id => null;

            public Task Idle() =>
                (Task)typeof(AbstractClientSession)
                    .GetProperty("AsyncDispatchIdle", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .GetValue(this);

            public void Cancel() => CancelAsyncDispatch();

            public void Renew() => RenewAsyncDispatch();

            public override void Handshake()
            {
            }

            public override void Handshake(IDictionary<string, object> fields)
            {
            }

            public override void Disconnect()
            {
            }

            protected override AbstractSessionChannel NewChannel(ChannelId channelId, long replayId)
                => new LoggingChannel(channelId, replayId, _logger);

            protected override ChannelId NewChannelId(string channelId) => new ChannelId(channelId);

            protected override void SendBatch()
            {
            }
        }

        private sealed class LoggingChannel : AbstractSessionChannel
        {
            public LoggingChannel(ChannelId id, long replayId, ILogger logger)
                : base(id, replayId, logger)
            {
            }

            public override IClientSession Session => null;

            public override void Publish(object param1)
            {
            }

            public override void Publish(object param1, string param2)
            {
            }

            protected override void SendSubscribe()
            {
            }

            protected override void SendUnSubscribe()
            {
            }
        }

        private sealed class SyncOnlyChannel : IClientSessionChannel
        {
            public ICollection<string> AttributeNames => new List<string>();

            public ChannelId ChannelId => new ChannelId("/sync");

            [Obsolete("test double")]
            public long ReplayId => 0;

            public bool DeepWild => false;

            public string Id => "/sync";

            public bool Meta => false;

            public bool Service => false;

            public bool Wild => false;

            public IClientSession Session => null;

            public object GetAttribute(string name) => null;

            public object RemoveAttribute(string name) => null;

            public void SetAttribute(string name, object value)
            {
            }

            public void AddListener(IClientSessionChannelListener listener)
            {
            }

            public void Publish(object data)
            {
            }

            public void Publish(object data, string messageId)
            {
            }

            public void RemoveListener(IClientSessionChannelListener listener)
            {
            }

            public void Subscribe(IMessageListener listener)
            {
            }

            public void Unsubscribe(IMessageListener listener)
            {
            }

            public void Unsubscribe()
            {
            }
        }
    }
}
