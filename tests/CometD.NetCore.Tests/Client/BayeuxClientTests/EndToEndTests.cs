using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Bayeux.Client;
using CometD.NetCore.Client;
using CometD.NetCore.Client.Transport;
using CometD.NetCore.Common;
using CometD.NetCore.Tests.TestInfrastructure;

using Newtonsoft.Json.Linq;

using Xunit;

using State = CometD.NetCore.Client.BayeuxClient.State;

namespace CometD.NetCore.Tests.Client.BayeuxClientTests
{
    public class EndToEndTests : ClientTestBase
    {
        [Fact]
        public void HandshakeSubscribeReceiveDisconnect()
        {
            using var server = new FakeBayeuxServer();
            server.Start();
            var client = Start(server);
            var listener = new Listener();
            client.GetChannel("/topic/e2e").Subscribe(listener);
            server.WaitForRequest(r => r.HasChannel(ChannelFields.META_SUBSCRIBE), TimeSpan.FromSeconds(5));

            server.EnqueueEvent("/topic/e2e", new { name = "n1" });

            Assert.Equal("n1", (string)((JObject)listener.Wait().Data)["name"]);
            client.Disconnect();
            Reach(client, State.DISCONNECTED);
            server.WaitForRequest(r => r.HasChannel(ChannelFields.META_DISCONNECT), TimeSpan.FromSeconds(5));
        }

        [Fact]
        public void ServerCookie_IsStoredAndSentBack()
        {
            using var server = new FakeBayeuxServer();
            server.On(ChannelFields.META_HANDSHAKE, r => new ServerReply
            {
                Messages = new List<IDictionary<string, object>> { BayeuxMessages.HandshakeSuccess(id: (string)r.Messages[0]["id"]) },
                SetCookies = new List<string> { "sid=abc; Path=/" },
            });
            server.Start();

            var client = Start(server);

            var connect = server.WaitForRequest(r => r.HasChannel(ChannelFields.META_CONNECT), TimeSpan.FromSeconds(5));
            Assert.Equal("abc", client.GetCookie("sid"));
            Assert.Contains(connect.Cookies, c => c.Name == "sid" && c.Value == "abc");
        }

        [Fact]
        public void ServerForcedRehandshake_ObtainsNewClientId()
        {
            var handshakes = 0;
            var rejected = 0;
            using var server = new FakeBayeuxServer();
            server.On(ChannelFields.META_HANDSHAKE, r =>
                ServerReply.With(BayeuxMessages.HandshakeSuccess("client-" + ++handshakes, (string)r.Messages[0]["id"])));
            server.On(ChannelFields.META_CONNECT, r => handshakes == 1 && rejected++ == 0
                ? ServerReply.With(BayeuxMessages.ConnectFailure("402", advice: BayeuxMessages.Advice("handshake")))
                : null);
            server.Start();

            var client = Start(server);

            Eventually.True(() => client.Id == "client-2" && client.Connected, "rehandshake");
            Assert.Equal(2, server.Requests.Count(r => r.HasChannel(ChannelFields.META_HANDSHAKE)));
        }

        [Fact]
        public void UserCookieWithoutDomain_IsSentOnHandshake()
        {
            using var server = new FakeBayeuxServer();
            server.Start();
            var client = Track(new TestClient(server.Url, new LongPollingTransport(null, new System.Collections.Specialized.NameValueCollection())));
            client.SetCookie("a", "1");

            // FIXED (B68): a cookie set by name has no domain and is sent for the request URI
            client.Handshake();

            Reach(client, State.CONNECTED);
            var handshake = server.WaitForRequest(r => r.HasChannel(ChannelFields.META_HANDSHAKE), TimeSpan.FromSeconds(5));
            Assert.Contains(handshake.Cookies, c => c.Name == "a" && c.Value == "1");
        }

        [Fact]
        public void ConnectAuthFailure_RefreshesTokenAndReconnects()
        {
            var rejected = 0;
            using var server = new FakeBayeuxServer();
            server.On(ChannelFields.META_CONNECT, r => Interlocked.Exchange(ref rejected, 1) == 0
                ? ServerReply.With(BayeuxMessages.ConnectFailure("401::Authentication invalid", advice: BayeuxMessages.Advice("none")))
                : null);
            server.Start();
            var provider = new TokenProvider("new-token");
            var client = Track(new TestClient(server.Url, new LongPollingTransport(null, new System.Collections.Specialized.NameValueCollection())));
            client.AccessTokenProvider = provider;
            client.SetOption(BayeuxClient.BACKOFF_INCREMENT_OPTION, 10);

            client.Handshake();

            Eventually.True(() => server.Requests.Count(r => r.HasChannel(ChannelFields.META_HANDSHAKE)) == 2 && client.Connected, "reconnect");
            var handshakes = server.Requests.Where(r => r.HasChannel(ChannelFields.META_HANDSHAKE)).ToList();
            Assert.Null(handshakes[0].Headers["Authorization"]);
            Assert.Equal("Bearer new-token", handshakes[1].Headers["Authorization"]);
            Assert.Equal(new[] { true }, provider.ForceRefresh);
        }

        [Fact]
        public void FailingTokenProvider_DisconnectsAfterMaxAttempts()
        {
            using var server = new FakeBayeuxServer();
            server.On(ChannelFields.META_HANDSHAKE, r => ServerReply.With(BayeuxMessages.HandshakeFailure(
                "401::Authentication invalid", (string)r.Messages[0]["id"], BayeuxMessages.Advice("none"))));
            server.Start();
            var provider = new TokenProvider(null);
            var client = Track(new TestClient(server.Url, new LongPollingTransport(null, new System.Collections.Specialized.NameValueCollection())));
            client.AccessTokenProvider = provider;
            client.SetOption(BayeuxClient.BACKOFF_INCREMENT_OPTION, 10);
            client.SetOption(BayeuxClient.MAX_AUTH_REFRESH_ATTEMPTS_OPTION, 2);
            var replies = Listen(client, ChannelFields.META_HANDSHAKE);

            client.Handshake();

            Reach(client, State.DISCONNECTED);
            Eventually.True(() => replies.Messages.Count == 3, "every 401 reply reaches listeners");
            Assert.Equal(2, provider.ForceRefresh.Count);
            Assert.Equal(3, server.Requests.Count(r => r.HasChannel(ChannelFields.META_HANDSHAKE)));
        }

        [Fact]
        public void NoTokenProvider_AuthFailure_FollowsAdvice()
        {
            using var server = new FakeBayeuxServer();
            server.On(ChannelFields.META_CONNECT, r => ServerReply.With(
                BayeuxMessages.ConnectFailure("401::Authentication invalid", advice: BayeuxMessages.Advice("none"))));
            server.Start();
            var client = Track(new TestClient(server.Url, new LongPollingTransport(null, new System.Collections.Specialized.NameValueCollection())));

            client.Handshake();

            Reach(client, State.DISCONNECTED);
            Assert.Single(server.Requests, r => r.HasChannel(ChannelFields.META_HANDSHAKE));
        }

        [Fact]
        public void ResubscribeOnRehandshake_UsesLastReplayId_AndKeepsListener()
        {
            const string topic = "/topic/e2e";
            var rehandshake = 0;
            using var server = new FakeBayeuxServer();
            server.On(ChannelFields.META_CONNECT, r => Interlocked.CompareExchange(ref rehandshake, 2, 1) == 1
                ? ServerReply.With(BayeuxMessages.ConnectFailure("402", advice: BayeuxMessages.Advice("handshake")))
                : null);
            server.Start();
            var client = Track(new TestClient(server.Url, new LongPollingTransport(null, new System.Collections.Specialized.NameValueCollection())));
            client.ResubscribeOnRehandshake = true;
            client.SetOption(BayeuxClient.BACKOFF_INCREMENT_OPTION, 10);
            client.Handshake();
            Reach(client, State.CONNECTED);
            var listener = new Listener();
            var channel = client.GetChannel(topic);
            channel.Subscribe(listener);
            server.WaitForRequest(r => r.HasChannel(ChannelFields.META_SUBSCRIBE), TimeSpan.FromSeconds(5));
            server.EnqueueEvent(topic, new Dictionary<string, object> { ["event"] = new { replayId = 7 } });
            listener.Wait();

            Interlocked.Exchange(ref rehandshake, 1);

            Eventually.True(() => server.Requests.Count(r => r.HasChannel(ChannelFields.META_SUBSCRIBE)) == 2, "resubscribe");
            var subscribe = server.Requests.Last(r => r.HasChannel(ChannelFields.META_SUBSCRIBE));
            Assert.Equal(7L, Convert.ToInt64(subscribe.Messages[0][MessageFields.REPLAY_ID_FIELD]));
            server.EnqueueEvent(topic, new Dictionary<string, object> { ["event"] = new { replayId = 8 } });
            Eventually.True(() => listener.Messages.Count == 2, "event after rehandshake");
            Eventually.True(() => ((AbstractSessionChannel)channel).ReplayToken == new ReplayToken(8), "token follows the event");
        }

        private TestClient Start(FakeBayeuxServer server)
        {
            var transport = new LongPollingTransport(null, new System.Collections.Specialized.NameValueCollection());
            var client = Track(new TestClient(server.Url, transport));
            client.Handshake();
            Reach(client, State.CONNECTED);
            return client;
        }

        private sealed class TokenProvider : IAccessTokenProvider
        {
            private readonly string _token;
            private readonly System.Collections.Concurrent.ConcurrentQueue<bool> _calls = new System.Collections.Concurrent.ConcurrentQueue<bool>();

            public TokenProvider(string token) => _token = token;

            public IReadOnlyList<bool> ForceRefresh => _calls.ToArray();

            public Task<string> GetAccessTokenAsync(bool forceRefresh, CancellationToken cancellationToken)
            {
                _calls.Enqueue(forceRefresh);
                return Task.FromResult(_token);
            }
        }
    }
}
