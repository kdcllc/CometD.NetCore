using System;
using System.Collections.Generic;
using System.Linq;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Client;
using CometD.NetCore.Client.Transport;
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
        public void UserCookieWithoutDomain_BreaksHandshake()
        {
            using var server = new FakeBayeuxServer();
            server.Start();
            var client = Track(new TestClient(server.Url, new LongPollingTransport(null, new System.Collections.Specialized.NameValueCollection())));
            client.SetCookie("a", "1");

            // CHARACTERIZATION: suspected bug — cookies set by name have no domain and the transport rejects them
            Assert.Throws<ArgumentException>(() => client.Handshake());
            Assert.Empty(server.Requests);
        }

        private TestClient Start(FakeBayeuxServer server)
        {
            var transport = new LongPollingTransport(null, new System.Collections.Specialized.NameValueCollection());
            var client = Track(new TestClient(server.Url, transport));
            client.Handshake();
            Reach(client, State.CONNECTED);
            return client;
        }
    }
}
