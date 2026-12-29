using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Bayeux.Client;
using CometD.NetCore.Tests.TestInfrastructure;

using Xunit;

using State = CometD.NetCore.Client.BayeuxClient.State;

namespace CometD.NetCore.Tests.Client.BayeuxClientTests
{
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class AsyncApiCollection
    {
        public const string Name = "AsyncApi";
    }

    [Collection(AsyncApiCollection.Name)]
    public class AsyncApiTests : ClientTestBase
    {
        private const string Topic = "/topic/a";

        [Fact]
        public async Task WaitForAsync_ReturnsAtOnce_WhenAlreadyInState()
        {
            var client = Connect(new FakeClientTransport());

            Assert.Equal(State.CONNECTED, await client.WaitForAsync(0, new[] { State.CONNECTED }));
            Assert.Equal(State.INVALID, await client.WaitForAsync(0, new[] { State.DISCONNECTED }));
        }

        [Fact]
        public async Task WaitForAsync_CompletesAfterTransition()
        {
            var transport = new FakeClientTransport { Responder = r => On(r, ChannelFields.META_HANDSHAKE) ? TransportReply.None() : null };
            var client = Create(transport);
            client.Handshake();

            var wait = client.WaitForAsync(5000, new[] { State.CONNECTING });
            Assert.False(wait.IsCompleted);
            ReplyHandshake(transport);

            Assert.Equal(State.CONNECTING, await wait);
        }

        [Fact]
        public async Task WaitForAsync_Timeout_ReturnsInvalid()
        {
            var transport = new FakeClientTransport { Responder = r => TransportReply.None() };
            var client = Create(transport);
            client.Handshake();

            Assert.Equal(State.INVALID, await client.WaitForAsync(100, new[] { State.CONNECTED }));
        }

        [Fact]
        public async Task WaitForAsync_Cancelled_ThrowsTaskCanceled()
        {
            var transport = new FakeClientTransport { Responder = r => TransportReply.None() };
            var client = Create(transport);
            client.Handshake();
            using (var cts = new CancellationTokenSource())
            {
                var wait = client.WaitForAsync(30000, new[] { State.CONNECTED }, cts.Token);
                Assert.False(wait.IsCompleted);
                cts.Cancel();

                await Assert.ThrowsAsync<TaskCanceledException>(() => wait);
            }
        }

        [Fact]
        public async Task WaitForAsync_NullStates_Throws()
        {
            var client = Create(new FakeClientTransport());

            await Assert.ThrowsAsync<ArgumentNullException>(() => client.WaitForAsync(10, null));
        }

        [Fact]
        public async Task WaitForAsync_AfterDispose_DoesNotWait()
        {
            var client = Create(new FakeClientTransport { Responder = r => TransportReply.None() });
            client.Handshake();
            var pending = client.WaitForAsync(30000, new[] { State.CONNECTED });
            client.Dispose();

            Assert.Equal(State.INVALID, await pending);
            Assert.Equal(State.INVALID, await client.WaitForAsync(30000, new[] { State.CONNECTED }));
        }

        [Fact]
        public async Task HandshakeAsync_ReachesConnecting()
        {
            var transport = new FakeClientTransport { ConnectDelay = TimeSpan.FromSeconds(2) };
            var client = Create(transport);

            Assert.Equal(State.CONNECTING, await client.HandshakeAsync(5000));
        }

        [Fact]
        public async Task HandshakeAsync_ReturnsIncompleteTask_ThenCompletesWhenReplyArrives()
        {
            var transport = new FakeClientTransport
            {
                ConnectDelay = TimeSpan.FromSeconds(2),
                Responder = r => On(r, ChannelFields.META_HANDSHAKE) ? TransportReply.None() : null,
            };
            var client = Create(transport);

            var watch = Stopwatch.StartNew();
            var task = client.HandshakeAsync(5000);
            watch.Stop();

            // a blocking implementation would not return before the reply
            Assert.True(watch.ElapsedMilliseconds < 100, $"returned after {watch.ElapsedMilliseconds}");
            Assert.False(task.IsCompleted);
            ReplyHandshake(transport);
            Assert.Equal(State.CONNECTING, await task);
        }

        [Fact]
        public async Task HandshakeAsync_WithSaturatedThreadPool_StillCompletes()
        {
            ThreadPool.GetMinThreads(out var minWorkers, out var minIo);
            var release = new ManualResetEventSlim(false);
            try
            {
                ThreadPool.SetMinThreads(Math.Min(2, minWorkers), minIo);
                ThreadPool.GetMinThreads(out var effective, out _);
                for (var i = 0; i < effective + 2; i++)
                {
                    ThreadPool.QueueUserWorkItem(_ => release.Wait());
                }

                var client = Create(new FakeClientTransport { ConnectDelay = TimeSpan.FromSeconds(2) });

                var state = await client.HandshakeAsync(25000);

                Assert.Equal(State.CONNECTING, state);
            }
            finally
            {
                release.Set();
                ThreadPool.SetMinThreads(minWorkers, minIo);
            }
        }

        [Fact]
        public async Task ListenerExceptions_AreLoggedWithClientLogger()
        {
            var logger = new CapturingLogger();
            var transport = new FakeClientTransport();
            var client = new CometD.NetCore.Client.BayeuxClient(Url, logger, transport);
            try
            {
                var metas = new[]
                {
                    ChannelFields.META_HANDSHAKE, ChannelFields.META_CONNECT, ChannelFields.META_SUBSCRIBE,
                    ChannelFields.META_UNSUBSCRIBE, ChannelFields.META_DISCONNECT,
                };
                foreach (var meta in metas)
                {
                    client.GetChannel(meta);
                }

                client.Handshake();
                Assert.Equal(State.CONNECTED, await client.WaitForAsync(5000, new[] { State.CONNECTED }));
                client.GetChannel(Topic).Subscribe(new ThrowingAsyncListener());
                client.GetChannel(Topic).Subscribe(new ThrowingSyncListener());
                WaitSends(transport, ChannelFields.META_SUBSCRIBE, 1);
                WaitSends(transport, ChannelFields.META_CONNECT, 1);

                Deliver(transport, BayeuxMessages.Event(Topic, "x"));

                Eventually.True(
                    () => logger.Errors.Count(e => e.Contains("boom-from-async")) == 1 && logger.Errors.Count(e => e.Contains("boom-from-sync")) == 1,
                    "both listener errors logged once");
            }
            finally
            {
                client.Abort();
                client.Dispose();
            }
        }

        private sealed class CapturingLogger : Microsoft.Extensions.Logging.ILogger
        {
            private readonly object _lock = new object();
            private readonly List<string> _errors = new List<string>();

            public List<string> Errors
            {
                get { lock (_lock) { return new List<string>(_errors); } }
            }

            public IDisposable BeginScope<TState>(TState state) => null;

            public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

            public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
            {
                if (logLevel >= Microsoft.Extensions.Logging.LogLevel.Error)
                {
                    lock (_lock)
                    {
                        _errors.Add(formatter(state, exception) + exception);
                    }
                }
            }
        }

        private sealed class ThrowingAsyncListener : IAsyncMessageListener
        {
            public Task OnMessageAsync(IClientSessionChannel channel, IMessage message, CancellationToken cancellationToken)
                => throw new InvalidOperationException("boom-from-async");
        }

        private sealed class ThrowingSyncListener : IMessageListener
        {
            public void OnMessage(IClientSessionChannel channel, IMessage message)
                => throw new InvalidOperationException("boom-from-sync");
        }

        [Fact]
        public async Task Subscribe_AsyncListener_ReceivesData()
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);
            var listener = new GateListener(null);
            client.GetChannel(Topic).Subscribe(listener);
            WaitSends(transport, ChannelFields.META_SUBSCRIBE, 1);
            WaitSends(transport, ChannelFields.META_CONNECT, 1);

            Deliver(transport, BayeuxMessages.Event(Topic, "hello"));

            await listener.Started.Task.WithTimeout();
            Assert.Equal("hello", listener.Data);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task AsyncListener_HoldsNextConnect_UntilReleased(bool connectFirst)
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var listener = new GateListener(gate);
            client.GetChannel(Topic).Subscribe(listener);
            WaitSends(transport, ChannelFields.META_SUBSCRIBE, 1);
            ArmBatch(transport, connectFirst, Topic);

            await listener.Started.Task.WithTimeout();
            var connects = Count(transport, ChannelFields.META_CONNECT);
            await Task.Delay(300);
            Assert.Equal(connects, Count(transport, ChannelFields.META_CONNECT));

            gate.SetResult(true);
            WaitSends(transport, ChannelFields.META_CONNECT, connects + 1);
        }

        [Fact]
        public async Task Disconnect_CancelsInFlightListenerToken()
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);
            var listener = new GateListener(new TaskCompletionSource<bool>());
            client.GetChannel(Topic).Subscribe(listener);
            WaitSends(transport, ChannelFields.META_SUBSCRIBE, 1);
            WaitSends(transport, ChannelFields.META_CONNECT, 1);
            Deliver(transport, BayeuxMessages.Event(Topic, "x"));
            await listener.Started.Task.WithTimeout();

            client.Disconnect();

            Eventually.True(() => listener.Token.IsCancellationRequested, "token cancelled");
        }

        [Fact]
        public async Task DisconnectAndRehandshake_WhileConnectGated_SendsExactlyOneConnect()
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            // ignores the token, so the gate opens only after the new session is handshaken
            var listener = new GateListener(gate, honorToken: false);
            client.GetChannel(Topic).Subscribe(listener);
            WaitSends(transport, ChannelFields.META_SUBSCRIBE, 1);
            ArmBatch(transport, false, Topic);
            await listener.Started.Task.WithTimeout();
            var connects = Count(transport, ChannelFields.META_CONNECT);
            Volatile.Write(ref _holdConnects, 1);

            client.Disconnect();
            Reach(client, State.DISCONNECTED);
            client.Handshake();
            Reach(client, State.CONNECTING);
            await Task.Delay(200);
            Assert.True(
                Count(transport, ChannelFields.META_CONNECT) == connects,
                $"no connect while gated (expected {connects}): {SendTrace(transport)}");

            gate.SetResult(true);
            WaitSends(transport, ChannelFields.META_CONNECT, connects + 1);
            await Task.Delay(300);

            Assert.True(
                Count(transport, ChannelFields.META_CONNECT) == connects + 1,
                $"exactly one connect after the gate opens (expected {connects + 1}): {SendTrace(transport)}");
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task AsyncSubscription_FollowsResubscribeOnRehandshake(bool resubscribe)
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);
            client.ResubscribeOnRehandshake = resubscribe;
            var listener = new GateListener(null);
            client.GetChannel(Topic).Subscribe(listener);
            WaitSends(transport, ChannelFields.META_SUBSCRIBE, 1);
            var rejected = 0;
            transport.Responder = r => On(r, ChannelFields.META_CONNECT) && Interlocked.Exchange(ref rejected, 1) == 0
                ? TransportReply.With(BayeuxMessages.ConnectFailure("402", advice: BayeuxMessages.Advice("handshake")))
                : null;

            WaitSends(transport, ChannelFields.META_HANDSHAKE, 2);
            Reach(client, State.CONNECTED);
            WaitSends(transport, ChannelFields.META_CONNECT, 1);
            await Task.Delay(200);
            Deliver(transport, BayeuxMessages.Event(Topic, "after"));

            if (resubscribe)
            {
                Eventually.True(() => Count(transport, ChannelFields.META_SUBSCRIBE) == 2, "resubscribed");
                await listener.Started.Task.WithTimeout();
                Assert.Equal("after", listener.Data);
            }
            else
            {
                await Task.Delay(200);
                Assert.Equal(1, Count(transport, ChannelFields.META_SUBSCRIBE));
                Assert.False(listener.Started.Task.IsCompleted);
            }
        }

        private int _holdConnects;

        // Every send in order as channel@clientId, so a flaky failure shows which session sent the extra connect.
        private static string SendTrace(FakeClientTransport transport)
            => string.Join(", ", transport.Sends.SelectMany(s => s.Messages).Select(m => m.Channel + "@" + (m.ClientId ?? "-")));

        private static void ReplyHandshake(FakeClientTransport transport)
        {
            Eventually.True(() => transport.Sends.Any(s => On(s, ChannelFields.META_HANDSHAKE)), "handshake sent");
            var handshake = transport.Sends.Last(s => On(s, ChannelFields.META_HANDSHAKE)).Listener;
            handshake.OnMessages(new List<IMutableMessage> { BayeuxMessages.ToMessage(BayeuxMessages.HandshakeSuccess()) });
        }

        // The next connect is answered with a connect reply and one event in the same response.
        private void ArmBatch(FakeClientTransport transport, bool connectFirst, string channel)
        {
            var armed = 0;
            transport.Responder = r =>
            {
                if (!On(r, ChannelFields.META_CONNECT))
                {
                    return null;
                }

                if (Volatile.Read(ref _holdConnects) == 1)
                {
                    return TransportReply.None();
                }

                if (Interlocked.Exchange(ref armed, 1) != 0)
                {
                    return null;
                }

                var connect = BayeuxMessages.ConnectSuccess();
                var data = BayeuxMessages.Event(channel, "batch");
                return connectFirst ? TransportReply.With(connect, data) : TransportReply.With(data, connect);
            };
        }

        private sealed class GateListener : IAsyncMessageListener
        {
            private readonly TaskCompletionSource<bool> _gate;
            private readonly bool _honorToken;

            public GateListener(TaskCompletionSource<bool> gate, bool honorToken = true)
            {
                _gate = gate;
                _honorToken = honorToken;
            }

            public TaskCompletionSource<bool> Started { get; } = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public CancellationToken Token { get; private set; }

            public object Data { get; private set; }

            public async Task OnMessageAsync(IClientSessionChannel channel, IMessage message, CancellationToken cancellationToken)
            {
                Token = cancellationToken;
                Data = message.Data;
                Started.TrySetResult(true);
                if (_gate != null)
                {
                    if (_honorToken)
                    {
                        await Task.WhenAny(_gate.Task, Task.Delay(Timeout.Infinite, cancellationToken)).ConfigureAwait(false);
                    }
                    else
                    {
                        await _gate.Task.ConfigureAwait(false);
                    }
                }
            }
        }
    }

    internal static class TaskTestExtensions
    {
        public static async Task WithTimeout(this Task task, int ms = 5000)
        {
            if (await Task.WhenAny(task, Task.Delay(ms)).ConfigureAwait(false) != task)
            {
                throw new TimeoutException("task did not complete");
            }

            await task.ConfigureAwait(false);
        }
    }
}
