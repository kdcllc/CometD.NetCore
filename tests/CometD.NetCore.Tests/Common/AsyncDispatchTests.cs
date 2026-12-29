using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Bayeux.Client;
using CometD.NetCore.Common;

using Microsoft.Extensions.Logging;

using Xunit;

namespace CometD.NetCore.Tests.Common
{
    public class AsyncDispatchTests
    {
        [Fact]
        public void FirstAsyncSubscribe_SendsSubscribe_AndCountIsSharedWithSync()
        {
            var session = new TestSession();
            var channel = (TestChannel)session.GetChannel("/a");
            var asyncListener = new AsyncListener();
            var syncListener = new SyncListener(new List<string>());

            channel.Subscribe((IAsyncMessageListener)asyncListener);
            channel.Subscribe((IMessageListener)syncListener);

            Assert.Equal(1, channel.SubscribeCount);

            channel.Unsubscribe((IMessageListener)syncListener);

            Assert.Equal(0, channel.UnsubscribeCount);

            channel.Unsubscribe((IAsyncMessageListener)asyncListener);

            Assert.Equal(1, channel.UnsubscribeCount);
            Assert.Throws<ArgumentNullException>(() => channel.Subscribe((IAsyncMessageListener)null));
            Assert.Throws<ArgumentNullException>(() => channel.Unsubscribe((IAsyncMessageListener)null));
        }

        [Fact]
        public void UnsubscribeAll_AndReset_ClearAsyncListeners()
        {
            var session = new TestSession();
            var channel = (TestChannel)session.GetChannel("/a");
            channel.Subscribe((IAsyncMessageListener)new AsyncListener());
            channel.Subscribe((IAsyncMessageListener)new AsyncListener());

            channel.Unsubscribe();

            Assert.Equal(1, channel.UnsubscribeCount);
            Assert.Empty(channel.AsyncSubscriptionsSnapshotForTest());

            channel.Subscribe((IAsyncMessageListener)new AsyncListener());
            channel.ResetSubscriptions();

            Assert.Empty(channel.AsyncSubscriptionsSnapshotForTest());
            Assert.Equal(1, channel.UnsubscribeCount);
        }

        [Fact]
        public async Task SecondInvocation_DoesNotStartUntilFirstCompletes()
        {
            var session = new TestSession();
            var channel = (TestChannel)session.GetChannel("/a");
            var listener = new AsyncListener { Gate = new TaskCompletionSource<bool>() };
            channel.Subscribe((IAsyncMessageListener)listener);

            session.Receive(Message("one"));
            session.Receive(Message("two"));
            await Task.Delay(100);

            Assert.Equal(new[] { "one" }, listener.StartedSnapshot());

            listener.Gate.SetResult(true);
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(new[] { "one", "two" }, listener.StartedSnapshot());
        }

        [Fact]
        public async Task ListenerException_IsLogged_AndNextListenerRuns()
        {
            var logger = new CapturingLogger();
            var session = new TestSession(logger);
            var channel = (TestChannel)session.GetChannel("/a");
            var survivor = new AsyncListener();
            channel.Subscribe((IAsyncMessageListener)new AsyncListener { Throw = true });
            channel.Subscribe((IAsyncMessageListener)survivor);

            session.Receive(Message("x"));
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Single(survivor.StartedSnapshot());
            Assert.Single(logger.Errors);
            Assert.Contains("listener failed", logger.Errors[0]);
        }

        [Fact]
        public async Task CancelAsyncDispatch_SkipsQueuedAndCancelsInFlight()
        {
            var session = new TestSession();
            var channel = (TestChannel)session.GetChannel("/a");
            var listener = new AsyncListener { Gate = new TaskCompletionSource<bool>(), HonorToken = true };
            channel.Subscribe((IAsyncMessageListener)listener);

            session.Receive(Message("one"));
            session.Receive(Message("two"));
            await Task.Delay(100);

            session.Cancel();
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(new[] { "one" }, listener.StartedSnapshot());
            Assert.True(listener.TokenCancelled);

            session.Renew();
            listener.Gate = null;
            session.Receive(Message("three"));
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(new[] { "one", "three" }, listener.StartedSnapshot());
        }

        [Fact]
        public async Task AsyncDispatchIdle_IsCompletedWhenNothingPending_AndAfterDrain()
        {
            var session = new TestSession();
            var channel = (TestChannel)session.GetChannel("/a");
            var listener = new AsyncListener { Gate = new TaskCompletionSource<bool>() };
            channel.Subscribe((IAsyncMessageListener)listener);

            Assert.True(session.Idle().IsCompleted);

            session.Receive(Message("one"));
            await Task.Delay(50);

            Assert.False(session.Idle().IsCompleted);

            listener.Gate.SetResult(true);
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(session.Idle().IsCompleted);
        }

        [Fact]
        public async Task SyncListeners_RunInlineBeforeAsyncOnes()
        {
            var order = new List<string>();
            var session = new TestSession();
            var channel = (TestChannel)session.GetChannel("/a");
            var listener = new AsyncListener { Order = order };
            channel.Subscribe((IAsyncMessageListener)listener);
            channel.Subscribe((IMessageListener)new SyncListener(order));
            listener.Gate = new TaskCompletionSource<bool>();

            session.Receive(Message("one"));

            string[] snap;
            lock (order)
            {
                snap = order.ToArray();
            }

            Assert.Equal("sync", snap[0]);

            listener.Gate.SetResult(true);
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));

            lock (order)
            {
                Assert.Equal(new[] { "sync", "async-start", "async" }, order.ToArray());
            }
        }

        [Fact]
        public async Task NoData_AsyncListenersAreNotInvoked()
        {
            var session = new TestSession();
            var channel = (TestChannel)session.GetChannel("/a");
            var listener = new AsyncListener();
            channel.Subscribe((IAsyncMessageListener)listener);

            session.Receive(Message(null));
            await session.Idle().WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Empty(listener.StartedSnapshot());
        }

        private static DictionaryMessage Message(object data) => new DictionaryMessage { Channel = "/a", Data = data };

        private sealed class TestSession : AbstractClientSession
        {
            private readonly ILogger _logger;

            public TestSession(ILogger logger = null)
            {
                _logger = logger;
            }

            public override bool Connected => false;

            public override bool Handshook => false;

            public override string Id => null;

            public Task Idle() =>
                (Task)typeof(AbstractClientSession)
                    .GetProperty("AsyncDispatchIdle", BindingFlags.Instance | BindingFlags.NonPublic)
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

            protected override AbstractSessionChannel NewChannel(ChannelId channelId, long replayId) =>
                new TestChannel(channelId, replayId, _logger);

            protected override ChannelId NewChannelId(string channelId) => new ChannelId(channelId);

            protected override void SendBatch()
            {
            }
        }

        private sealed class TestChannel : AbstractSessionChannel
        {
            public TestChannel(ChannelId id, long replayId, ILogger logger)
                : base(id, replayId, logger)
            {
            }

            public int SubscribeCount { get; private set; }

            public int UnsubscribeCount { get; private set; }

            public override IClientSession Session => null;

            public IReadOnlyList<IAsyncMessageListener> AsyncSubscriptionsSnapshotForTest() =>
                (IReadOnlyList<IAsyncMessageListener>)typeof(AbstractSessionChannel)
                    .GetMethod("AsyncSubscriptionsSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(this, null);

            public override void Publish(object param1)
            {
            }

            public override void Publish(object param1, string param2)
            {
            }

            protected override void SendSubscribe() => SubscribeCount++;

            protected override void SendUnSubscribe() => UnsubscribeCount++;
        }

        private sealed class AsyncListener : IAsyncMessageListener
        {
            private int _tokenCancelled;

            public List<string> Started { get; } = new List<string>();

            public string[] StartedSnapshot()
            {
                lock (Started)
                {
                    return Started.ToArray();
                }
            }

            public TaskCompletionSource<bool> Gate { get; set; }

            public bool Throw { get; set; }

            public bool HonorToken { get; set; }

            public List<string> Order { get; set; }

            public bool TokenCancelled => Volatile.Read(ref _tokenCancelled) == 1;

            public async Task OnMessageAsync(IClientSessionChannel channel, IMessage message, CancellationToken cancellationToken)
            {
                lock (Started)
                {
                    Started.Add((string)message.Data);
                }

                AddOrder("async-start");

                if (Throw)
                {
                    throw new InvalidOperationException("listener failed");
                }

                var gate = Gate;
                if (gate != null)
                {
                    if (HonorToken)
                    {
                        using (cancellationToken.Register(() => Volatile.Write(ref _tokenCancelled, 1)))
                        {
                            await Task.WhenAny(gate.Task, Task.Delay(Timeout.Infinite, cancellationToken));
                        }
                    }
                    else
                    {
                        await gate.Task;
                    }
                }

                AddOrder("async");
            }

            private void AddOrder(string entry)
            {
                var order = Order;
                if (order != null)
                {
                    lock (order)
                    {
                        order.Add(entry);
                    }
                }
            }
        }

        private sealed class SyncListener : IMessageListener
        {
            private readonly List<string> _order;

            public SyncListener(List<string> order)
            {
                _order = order;
            }

            public void OnMessage(IClientSessionChannel channel, IMessage message)
            {
                lock (_order)
                {
                    _order.Add("sync");
                }
            }
        }

        private sealed class CapturingLogger : ILogger
        {
            public List<string> Errors { get; } = new List<string>();

            public IDisposable BeginScope<TState>(TState state) => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
            {
                if (logLevel == LogLevel.Error)
                {
                    Errors.Add(formatter(state, exception));
                }
            }
        }
    }
}
