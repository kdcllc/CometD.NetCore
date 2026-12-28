using System;
using System.Linq;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Client.Transport;
using CometD.NetCore.Tests.TestInfrastructure;

using Newtonsoft.Json.Linq;

using Xunit;

using State = CometD.NetCore.Client.BayeuxClient.State;

namespace CometD.NetCore.Tests.Client.BayeuxClientTests
{
    [Collection(GlobalJsonSettingsCollection.Name)]
    public class GlobalJsonSettingsEndToEndTests : ClientTestBase
    {
        [Fact]
        public void HostileGlobalDefaults_HandshakeSubscribeReceive_WireIsCleanAndEventDelivered()
        {
            using var hostile = new HostileJsonDefaults();
            using var server = new FakeBayeuxServer();
            server.Start();
            var client = Track(new TestClient(server.Url, new LongPollingTransport(null, new System.Collections.Specialized.NameValueCollection())));
            client.Handshake();
            Reach(client, State.CONNECTED);
            var listener = new Listener();
            client.GetChannel("/topic/hostile").Subscribe(listener);
            server.WaitForRequest(r => r.HasChannel(ChannelFields.META_SUBSCRIBE), TimeSpan.FromSeconds(5));

            server.EnqueueEvent("/topic/hostile", new { name = "n1", count = 3 });

            var data = (JObject)listener.Wait().Data;
            Assert.Equal("n1", (string)data["name"]);
            Assert.Equal(3, (int)data["count"]);

            var bodies = server.Requests.Select(r => r.Body).ToList();
            Assert.NotEmpty(bodies);
            Assert.All(bodies, b =>
            {
                Assert.DoesNotContain("$type", b);
                Assert.DoesNotContain("$values", b);
            });

            var handshake = server.Requests.First(r => r.HasChannel(ChannelFields.META_HANDSHAKE));
            var token = JArray.Parse(handshake.Body)[0]["supportedConnectionTypes"];
            Assert.Equal(JTokenType.Array, token.Type);
            Assert.Contains("long-polling", token.Select(t => (string)t));
        }
    }
}
