using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Bayeux.Client;
using CometD.NetCore.Client;
using CometD.NetCore.Tests.TestInfrastructure;

using Xunit;

using State = CometD.NetCore.Client.BayeuxClient.State;

namespace CometD.NetCore.Tests.Client.BayeuxClientTests
{
    public class AuthRefreshTests : ClientTestBase
    {
        private const string Error = "401::Authentication invalid";

        [Fact]
        public void SecondAuthFailure_WhileRefreshing_DoesNotStartAnotherRefresh()
        {
            var transport = new FakeClientTransport();
            var provider = new PendingProvider();
            var client = Start(transport, provider, maxAttempts: 1);
            var connects = Listen(client, ChannelFields.META_CONNECT);
            var subscribes = Listen(client, ChannelFields.META_SUBSCRIBE);
            WaitSends(transport, ChannelFields.META_CONNECT, 1);

            Deliver(transport, BayeuxMessages.ConnectFailure(Error));
            Eventually.True(() => provider.Calls == 1, "refresh started");
            Deliver(transport, BayeuxMessages.SubscribeFailure("/topic/a", Error));
            Deliver(transport, BayeuxMessages.ConnectFailure(Error));

            // neither counted: with one attempt allowed a counted 401 would disconnect
            Assert.Equal(1, provider.Calls);
            Assert.NotEqual(State.DISCONNECTED, client.Current);
            Assert.Contains(subscribes.Messages, m => !m.Successful);
            Assert.Contains(connects.Messages, m => !m.Successful);
            provider.Complete("t2");
            WaitSends(transport, ChannelFields.META_HANDSHAKE, 2);
            Reach(client, State.CONNECTED);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ProviderFailure_CountsAsAttempt(bool throws)
        {
            var transport = new FakeClientTransport
            {
                Responder = r => On(r, ChannelFields.META_HANDSHAKE)
                    ? TransportReply.With(BayeuxMessages.HandshakeFailure(Error, advice: BayeuxMessages.Advice("none")))
                    : null,
            };
            var calls = 0;
            var provider = new Provider(() =>
            {
                Interlocked.Increment(ref calls);
                return throws ? throw new InvalidOperationException("boom") : Task.FromResult(string.Empty);
            });
            var client = Start(transport, provider, maxAttempts: 2, connect: false);

            Reach(client, State.DISCONNECTED);
            Assert.Equal(2, calls);
            Assert.Equal(3, Count(transport, ChannelFields.META_HANDSHAKE));
        }

        [Fact]
        public void SuccessfulConnect_ResetsTheAttemptCounter()
        {
            var transport = new FakeClientTransport();
            var calls = 0;
            var provider = new Provider(() => Task.FromResult("t" + Interlocked.Increment(ref calls)));
            var client = Start(transport, provider, maxAttempts: 1);
            WaitSends(transport, ChannelFields.META_CONNECT, 1);

            for (var round = 1; round <= 2; round++)
            {
                var rejected = 0;
                transport.Responder = r => On(r, ChannelFields.META_CONNECT) && Interlocked.Exchange(ref rejected, 1) == 0
                    ? TransportReply.With(BayeuxMessages.ConnectFailure(Error))
                    : null;
                WaitSends(transport, ChannelFields.META_HANDSHAKE, round + 1);
                var sends = Count(transport, ChannelFields.META_CONNECT);

                // two more connects: the first after the handshake has been answered
                WaitSends(transport, ChannelFields.META_CONNECT, sends + 2);
                Reach(client, State.CONNECTED);
            }

            Assert.Equal(2, calls);
        }

        [Fact]
        public void RefreshCompletingAfterDisconnect_IsDropped()
        {
            var transport = new FakeClientTransport
            {
                Responder = r => On(r, ChannelFields.META_HANDSHAKE)
                    ? TransportReply.With(BayeuxMessages.HandshakeFailure(Error))
                    : null,
            };
            var provider = new PendingProvider();
            var client = Start(transport, provider, maxAttempts: 3, connect: false);
            Eventually.True(() => provider.Calls == 1, "refresh started");

            client.Disconnect();
            Assert.True(provider.Token.IsCancellationRequested);
            provider.Complete("late");

            Eventually.True(() => !transport.IsSending, "idle");
            Thread.Sleep(200);
            Assert.Equal(State.DISCONNECTED, client.Current);
            Assert.Single(transport.Sends);
        }

        [Theory]
        [InlineData("402::Unknown client", true)]
        [InlineData(Error, false)]
        public void OtherErrors_OrNoProvider_AreUnchanged(string error, bool withProvider)
        {
            var transport = new FakeClientTransport();
            var provider = new PendingProvider();
            var client = Start(transport, withProvider ? provider : null, maxAttempts: 3);
            WaitSends(transport, ChannelFields.META_CONNECT, 1);

            Deliver(transport, BayeuxMessages.ConnectFailure(error, advice: BayeuxMessages.Advice("none")));

            Reach(client, State.DISCONNECTED);
            Assert.Equal(0, provider.Calls);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void SubscribeOnlyAuthFailure_DisconnectsAfterMaxAttempts(bool resubscribeOption)
        {
            var transport = new FakeClientTransport { Responder = SilentSubscribe };
            var calls = 0;
            var provider = new Provider(() => Task.FromResult("t" + Interlocked.Increment(ref calls)));
            var client = Start(transport, provider, maxAttempts: 2);
            var channel = client.GetChannel("/topic/a");
            var listener = new Listener();
            if (resubscribeOption)
            {
                client.ResubscribeOnRehandshake = true;
                channel.Subscribe(listener);
            }
            else
            {
                // the usual Salesforce pattern: subscribe again from a handshake listener
                channel.Subscribe(listener);
                client.GetChannel(ChannelFields.META_HANDSHAKE).AddListener(new Resubscriber(channel, listener));
            }

            for (var attempt = 1; attempt <= 3; attempt++)
            {
                RejectSubscribeAfterConnect(client, transport, attempt);
            }

            Reach(client, State.DISCONNECTED);
            Assert.Equal(2, calls);
            Assert.Equal(3, Count(transport, ChannelFields.META_SUBSCRIBE));

            // an explicit handshake starts over, once the old session has drained
            Eventually.True(() => !transport.IsSending, "idle");
            Thread.Sleep(200);
            client.Handshake();
            Reach(client, State.CONNECTED);
            if (resubscribeOption)
            {
                channel.Subscribe(listener);
            }

            RejectSubscribeAfterConnect(client, transport, 4);
            Eventually.True(() => calls == 3, "refresh after an explicit handshake");
        }

        [Fact]
        public void SuccessfulSubscribe_ResetsTheSubscribeAttemptCounter()
        {
            var transport = new FakeClientTransport { Responder = SilentSubscribe };
            var calls = 0;
            var provider = new Provider(() => Task.FromResult("t" + Interlocked.Increment(ref calls)));
            var client = Start(transport, provider, maxAttempts: 1);
            client.ResubscribeOnRehandshake = true;
            client.GetChannel("/topic/a").Subscribe(new Listener());

            RejectSubscribeAfterConnect(client, transport, 1);
            WaitSends(transport, ChannelFields.META_SUBSCRIBE, 2);
            var send = transport.Sends.Last(s => On(s, ChannelFields.META_SUBSCRIBE));
            send.Listener.OnMessages(new List<IMutableMessage> { BayeuxMessages.ToMessage(BayeuxMessages.SubscribeSuccess("/topic/a")) });
            RejectSubscribeAfterConnect(client, transport, 2);

            Eventually.True(() => calls == 2, "second refresh");
            Assert.NotEqual(State.DISCONNECTED, client.Current);
        }

        private static TransportReply SilentSubscribe(SendRecord record)
            => On(record, ChannelFields.META_SUBSCRIBE) ? TransportReply.None() : null;

        // Rejects the given subscribe only after a connect of its session has succeeded.
        private void RejectSubscribeAfterConnect(TestClient client, FakeClientTransport transport, int subscribe)
        {
            WaitSends(transport, ChannelFields.META_SUBSCRIBE, subscribe);
            var connects = Count(transport, ChannelFields.META_CONNECT);
            WaitSends(transport, ChannelFields.META_CONNECT, connects + 2);
            Reach(client, State.CONNECTED);
            var send = transport.Sends.Last(s => On(s, ChannelFields.META_SUBSCRIBE));
            send.Listener.OnMessages(new List<IMutableMessage>
            {
                BayeuxMessages.ToMessage(BayeuxMessages.SubscribeFailure("/topic/a", Error)),
            });
        }

        private TestClient Start(FakeClientTransport transport, IAccessTokenProvider provider, int maxAttempts, bool connect = true)
        {
            var client = Create(transport);
            client.AccessTokenProvider = provider;
            client.SetOption(BayeuxClient.BACKOFF_INCREMENT_OPTION, 10);
            client.SetOption(BayeuxClient.MAX_AUTH_REFRESH_ATTEMPTS_OPTION, maxAttempts);
            client.Handshake();
            if (connect)
            {
                Reach(client, State.CONNECTED);
            }

            return client;
        }

        private sealed class Resubscriber : IMessageListener
        {
            private readonly IClientSessionChannel _channel;
            private readonly IMessageListener _listener;

            public Resubscriber(IClientSessionChannel channel, IMessageListener listener)
            {
                _channel = channel;
                _listener = listener;
            }

            public void OnMessage(IClientSessionChannel channel, IMessage message)
            {
                if (message.Successful)
                {
                    _channel.Subscribe(_listener);
                }
            }
        }

        private sealed class Provider : IAccessTokenProvider
        {
            private readonly Func<Task<string>> _get;

            public Provider(Func<Task<string>> get) => _get = get;

            public Task<string> GetAccessTokenAsync(bool forceRefresh, CancellationToken cancellationToken) => _get();
        }

        private sealed class PendingProvider : IAccessTokenProvider
        {
            private readonly TaskCompletionSource<string> _source = new TaskCompletionSource<string>();
            private int _calls;

            public int Calls => Volatile.Read(ref _calls);

            public CancellationToken Token { get; private set; }

            public void Complete(string token) => _source.TrySetResult(token);

            public Task<string> GetAccessTokenAsync(bool forceRefresh, CancellationToken cancellationToken)
            {
                Token = cancellationToken;
                Interlocked.Increment(ref _calls);
                return _source.Task;
            }
        }
    }
}
