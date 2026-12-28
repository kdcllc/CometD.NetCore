using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Client;
using CometD.NetCore.Client.Transport;
using CometD.NetCore.Tests.TestInfrastructure;

using Xunit;

using State = CometD.NetCore.Client.BayeuxClient.State;

namespace CometD.NetCore.Tests.Client.BayeuxClientTests
{
    public class LifecycleTests : ClientTestBase
    {
        [Fact]
        public void Constructor_RejectsMissingTransports()
        {
            Assert.Throws<ArgumentNullException>(() => new BayeuxClient(Url, (Microsoft.Extensions.Logging.ILogger)null, null));
            Assert.Throws<ArgumentException>(() => new BayeuxClient(Url));
            Assert.Throws<ArgumentException>(() => new BayeuxClient(Url, new FakeClientTransport(), null));
        }

        [Fact]
        public void OptionsAndTransports_AreExposed()
        {
            var transport = new FakeClientTransport();
            var client = Create(transport);

            client.SetOption("a.b", 1);
            client.SetOption("a.b", 2);

            Assert.Equal(2, client.GetOption("a.b"));
            Assert.Null(client.GetOption("missing"));
            Assert.Equal(new[] { "a.b" }, client.OptionNames);
            Assert.Equal(2, client.Options["a.b"]);
            Assert.Same(transport, client.GetTransport("long-polling"));
            Assert.Null(client.GetTransport("websocket"));
            Assert.Equal(new[] { "long-polling" }, client.KnownTransportNames);
            Assert.Equal(new[] { "long-polling" }, client.AllowedTransports);
        }

        [Fact]
        public void Cookies_CanBeSetAndRead()
        {
            var client = Create(new FakeClientTransport());

            client.SetCookie("a", "1");
            client.SetCookie("b", "2", 60000);
            client.SetCookie(new Cookie("c", "3"));

            Assert.Equal("1", client.GetCookie("a"));
            Assert.Equal("2", client.GetCookie("b"));
            Assert.Equal("3", client.GetCookie("c"));
            Assert.Null(client.GetCookie("missing"));
        }

        [Fact]
        public void Attributes_CanBeSetAndRemoved()
        {
            var client = Create(new FakeClientTransport());

            client.SetAttribute("k", "v");

            Assert.Equal(new[] { "k" }, client.AttributeNames);
            Assert.Equal("v", client.GetAttribute("k"));
            Assert.Equal("v", client.RemoveAttribute("k"));
            Assert.Null(client.GetAttribute("k"));
            Assert.Null(client.RemoveAttribute("k"));
        }

        [Fact]
        public void Receive_WithoutChannel_Throws()
        {
            var client = Create(new FakeClientTransport());

            Assert.Throws<ArgumentException>(() => client.Receive(new CometD.NetCore.Common.DictionaryMessage()));
        }

        [Fact]
        public void WaitForEmptySendQueue_ReflectsQueuedMessages()
        {
            var transport = new FakeClientTransport { Responder = r => TransportReply.None() };
            var client = Create(transport);
            Assert.True(client.WaitForEmptySendQueue(0));
            client.Handshake();
            client.GetChannel("/topic/a").Publish("queued");

            Assert.False(client.WaitForEmptySendQueue(150));

            client.Abort();
            Assert.True(client.WaitForEmptySendQueue(1000));
        }

        [Fact]
        public void Disconnect_SendsDisconnectAndStopsConnecting()
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);
            var meta = Listen(client, ChannelFields.META_DISCONNECT);

            client.Disconnect();

            Assert.True(client.Disconnected);
            Assert.True(meta.Wait().Successful);
            Reach(client, State.DISCONNECTED);
            Assert.Equal(1, Count(transport, ChannelFields.META_DISCONNECT));
            AssertQuiet(transport);
        }

        [Fact]
        public void Disconnect_TransportFailure_StillDisconnects()
        {
            var transport = new FakeClientTransport();
            transport.Responder = r => On(r, ChannelFields.META_DISCONNECT) ? TransportReply.Expire() : null;
            var client = Connect(transport);

            client.Disconnect();

            Reach(client, State.DISCONNECTED);
            Assert.IsType<TimeoutException>(Assert.Single(client.Failures));
        }

        [Fact]
        public void Disconnect_WhileHandshaking_SendsNothing_AndFailsQueue()
        {
            var transport = new FakeClientTransport { Responder = r => TransportReply.None() };
            var client = Create(transport);
            client.Handshake();
            var replies = Listen(client, "/topic/a");
            client.GetChannel("/topic/a").Publish("queued");

            client.Disconnect();

            Assert.Equal(State.DISCONNECTED, client.Current);
            Assert.False(replies.Wait().Successful);
            Assert.Single(transport.Sends);
        }

        [Fact]
        public void Abort_DisconnectsWithoutServerReply()
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);

            client.Abort();

            Assert.Equal(State.DISCONNECTED, client.Current);
            Assert.Equal(1, transport.AbortCount);
            Assert.Equal(0, Count(transport, ChannelFields.META_DISCONNECT));
            AssertQuiet(transport);
        }

        // FIXED (B59) Dispose stops the client
        [Fact]
        public void Dispose_StopsTheClient_AndIsIdempotent()
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);

            client.Dispose();
            client.Dispose();

            Assert.Equal(State.DISCONNECTED, client.Current);
            Assert.Equal(1, transport.AbortCount);
            AssertQuiet(transport);
            client.Abort();
            Assert.Empty(transport.CallbackErrors);
        }

        [Fact]
        public void Dispose_LeavesTheTransportUsableByAnotherClient()
        {
            using var server = new FakeBayeuxServer();
            server.Start();
            var transport = new LongPollingTransport(null, new NameValueCollection());
            var first = Track(new TestClient(server.Url, transport));
            first.Handshake();
            Reach(first, State.CONNECTED);

            first.Dispose();

            var second = Track(new TestClient(server.Url, transport));
            second.Handshake();
            Reach(second, State.CONNECTED);
        }

        private static void AssertQuiet(FakeClientTransport transport)
        {
            // negative assertion window: let an in-flight callback finish, then require silence
            Task.Delay(100).Wait();
            var count = transport.Sends.Count;
            Task.Delay(200).Wait();
            Assert.Equal(count, transport.Sends.Count);
        }
    }
}
