using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Bayeux.Client;
using CometD.NetCore.Client;
using CometD.NetCore.Client.Extension;
using CometD.NetCore.Client.Transport;
using CometD.NetCore.Tests.TestInfrastructure;

using Newtonsoft.Json.Linq;

using Xunit;

using State = CometD.NetCore.Client.BayeuxClient.State;

namespace CometD.NetCore.Tests.Client.BayeuxClientTests
{
    public class ChannelTests : ClientTestBase
    {
        private const string Topic = "/topic/a";

        [Theory]
        [InlineData(-1L)]
        [InlineData(42L)]
        public void Subscribe_SendsSubscriptionAndReplayId_AndDeliversEvents(long replayId)
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);
            var channel = replayId < 0 ? client.GetChannel(Topic) : client.GetChannel(Topic, replayId);
            var first = new Listener();
            var second = new Listener();

            channel.Subscribe(first);
            channel.Subscribe(second);

            WaitSends(transport, ChannelFields.META_SUBSCRIBE, 1);
            var sent = First(transport, ChannelFields.META_SUBSCRIBE);
            Assert.Equal(Topic, sent[MessageFields.SUBSCRIPTION_FIELD]);
            Assert.Equal(replayId, sent.ReplayId);
            Assert.Equal(1, Count(transport, ChannelFields.META_SUBSCRIBE));

            WaitSends(transport, ChannelFields.META_CONNECT, 1);
            Deliver(transport, BayeuxMessages.Event(Topic, "payload"));
            Assert.Equal("payload", first.Wait().Data);
            Assert.Equal("payload", second.Wait().Data);
        }

        [Fact]
        public void Unsubscribe_SendsOnlyWhenLastListenerLeaves_AndStopsDelivery()
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);
            var channel = client.GetChannel(Topic);
            var first = new Listener();
            var second = new Listener();
            channel.Subscribe(first);
            channel.Subscribe(second);

            channel.Unsubscribe(first);
            Assert.Equal(0, Count(transport, ChannelFields.META_UNSUBSCRIBE));
            channel.Unsubscribe();

            Assert.Equal(Topic, First(transport, ChannelFields.META_UNSUBSCRIBE)[MessageFields.SUBSCRIPTION_FIELD]);
            WaitSends(transport, ChannelFields.META_CONNECT, 1);
            Deliver(transport, BayeuxMessages.Event(Topic, "late"));
            Assert.Empty(first.Messages);
            Assert.Empty(second.Messages);
        }

        [Fact]
        public void Rehandshake_DropsSubscriptionsWithoutResubscribing()
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);
            var listener = new Listener();
            client.GetChannel(Topic).Subscribe(listener);
            transport.Responder = r => On(r, ChannelFields.META_CONNECT) && Count(transport, ChannelFields.META_HANDSHAKE) == 1
                ? TransportReply.With(BayeuxMessages.ConnectFailure("402", advice: BayeuxMessages.Advice("handshake")))
                : null;

            WaitSends(transport, ChannelFields.META_HANDSHAKE, 2);
            Reach(client, State.CONNECTED);
            Deliver(transport, BayeuxMessages.Event(Topic, "x"));

            // CHARACTERIZATION: suspected bug — subscriptions are silently lost on a server-forced rehandshake
            Assert.Empty(listener.Messages);
            Assert.Equal(1, Count(transport, ChannelFields.META_SUBSCRIBE));
        }

        [Fact]
        public void ReplayTokenChannel_SendsTheTokenOnSubscribeAndUnsubscribe()
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);
            var channel = client.GetChannel(Topic, new ReplayToken("opaque-abc"));

            channel.Subscribe(new Listener());
            channel.Unsubscribe();

            Assert.Equal("opaque-abc", First(transport, ChannelFields.META_SUBSCRIBE)[MessageFields.REPLAY_ID_FIELD]);
            Assert.Equal("opaque-abc", First(transport, ChannelFields.META_UNSUBSCRIBE)[MessageFields.REPLAY_ID_FIELD]);
        }

        [Fact]
        public void OpaqueReplayToken_GoesOnTheWireAsString()
        {
            using var server = new FakeBayeuxServer();
            server.Start();
            var client = Track(new TestClient(server.Url, new LongPollingTransport(null, new NameValueCollection())));
            client.AddExtension(new ReplayExtension());
            client.Handshake();
            Reach(client, State.CONNECTED);

            client.GetChannel(Topic, new ReplayToken("opaque-abc")).Subscribe(new Listener());

            var request = server.WaitForRequest(r => r.HasChannel(ChannelFields.META_SUBSCRIBE), TimeSpan.FromSeconds(5));
            var body = JArray.Parse(request.Body)[0];
            Assert.Equal(JTokenType.String, body["replayId"].Type);
            Assert.Equal("opaque-abc", (string)body["replayId"]);
            Assert.Equal(JTokenType.String, body["ext"]["replay"][Topic].Type);
            Assert.Equal("opaque-abc", (string)body["ext"]["replay"][Topic]);
        }

        [Fact]
        public void Publish_SendsDataAndId_AndDeliversReply()
        {
            var transport = new FakeClientTransport();
            transport.Responder = r => On(r, Topic)
                ? TransportReply.With(BayeuxMessages.PublishSuccess(Topic, id: r.Messages[0].Id))
                : null;
            var client = Connect(transport);
            var replies = Listen(client, Topic);

            client.GetChannel(Topic).Publish("one", "m-1");
            client.GetChannel(Topic).Publish("two");

            var sent = transport.Sends.Where(s => On(s, Topic)).Select(s => s.Messages[0]).ToList();
            Assert.Equal(new object[] { "one", "two" }, sent.Select(m => m.Data));
            Assert.Equal("m-1", sent[0].Id);
            Assert.False(string.IsNullOrEmpty(sent[1].Id));
            Assert.All(sent, m => Assert.Equal(client.Id, m.ClientId));
            Eventually.True(() => replies.Messages.Count == 2, "publish replies");
            Assert.Contains(replies.Messages, m => m.Id == "m-1" && m.Successful);
        }

        [Fact]
        public void Publish_BeforeHandshake_IsQueuedUntilConnecting()
        {
            var transport = new FakeClientTransport();
            var client = Create(transport);
            client.GetChannel(Topic).Publish("early");
            Assert.Empty(transport.Sends);

            client.Handshake();

            WaitSends(transport, Topic, 1);
            Assert.Equal("early", First(transport, Topic).Data);
        }

        [Fact]
        public void Publish_WhileUnconnected_FailsLocally()
        {
            var transport = new FakeClientTransport();
            transport.Responder = r => On(r, ChannelFields.META_CONNECT) ? TransportReply.Expire() : null;
            var client = Create(transport);
            client.SetOption(BayeuxClient.BACKOFF_INCREMENT_OPTION, 5000);
            client.Handshake();
            Reach(client, State.UNCONNECTED);
            var replies = Listen(client, Topic);

            client.GetChannel(Topic).Publish("lost");

            Assert.False(replies.Wait().Successful);
            Assert.Equal(0, Count(transport, Topic));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void PublishTransportFailure_NotifiesChannelListener(bool expire)
        {
            var transport = new FakeClientTransport();
            transport.Responder = r => !On(r, Topic)
                ? null
                : expire ? TransportReply.Expire() : TransportReply.ProtocolError("bad");
            var client = Connect(transport);
            var replies = Listen(client, Topic);

            client.GetChannel(Topic).Publish("x", "p1");

            var failed = replies.Wait();
            Assert.False(failed.Successful);
            Assert.Equal("p1", failed.Id);
            Assert.IsType(expire ? typeof(TimeoutException) : typeof(System.Net.ProtocolViolationException), failed["exception"]);
            Assert.True(client.Connected);
        }

        [Fact]
        public void Batch_HoldsMessagesAndSendsThemTogether()
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);

            client.Batch(() =>
            {
                client.StartBatch();
                client.GetChannel(Topic).Publish("a");
                client.GetChannel(Topic).Publish("b");
                Assert.False(client.EndBatch());
                Assert.Equal(0, Count(transport, Topic));
            });

            var batch = Assert.Single(transport.Sends, s => On(s, Topic));
            Assert.Equal(new object[] { "a", "b" }, batch.Messages.Select(m => m.Data));
        }

        [Fact]
        public void Extensions_SeeAllTraffic_UntilRemoved()
        {
            var transport = new FakeClientTransport();
            var client = Create(transport);
            var extension = new Extension();
            client.AddExtension(extension);
            client.Handshake();
            Reach(client, State.CONNECTED);

            client.GetChannel(Topic).Publish("x");
            Deliver(transport, BayeuxMessages.Event(Topic, "y"));

            Assert.Contains("SendMeta", extension.Calls);
            Assert.Contains("ReceiveMeta", extension.Calls);
            Assert.Contains("Send", extension.Calls);
            Assert.Contains("Receive", extension.Calls);

            client.RemoveExtension(extension);
            var before = extension.Calls.Count(c => c == "Send");
            client.GetChannel(Topic).Publish("z");
            Assert.Equal(before, extension.Calls.Count(c => c == "Send"));
        }

        [Fact]
        public void Extension_ReturningFalseOnReceive_DropsMessage()
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);
            var listener = Listen(client, Topic);
            client.AddExtension(new Extension { Allow = false });

            Deliver(transport, BayeuxMessages.Event(Topic, "y"));

            Assert.Empty(listener.Messages);
        }

        [Fact]
        public void Extension_ReturningFalseOnSend_DropsMessageButThrows()
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);
            client.AddExtension(new Extension { Allow = false, Only = "Send" });

            // CHARACTERIZATION: suspected bug — the list is modified while being enumerated
            Assert.Throws<InvalidOperationException>(() => client.GetChannel(Topic).Publish("x"));
            Assert.Equal(0, Count(transport, Topic));
        }

        [Fact]
        public void ChannelSession_IsNull()
        {
            var client = Create(new FakeClientTransport());

            // CHARACTERIZATION: suspected bug — Session casts the channel itself instead of returning the client
            Assert.Null(client.GetChannel(Topic).Session);
            Assert.Same(client.GetChannel(Topic), client.GetChannel(Topic, 9));
        }

        private sealed class Extension : IExtension
        {
            private readonly System.Collections.Concurrent.ConcurrentQueue<string> _calls = new System.Collections.Concurrent.ConcurrentQueue<string>();

            public bool Allow { get; set; } = true;

            public string Only { get; set; }

            public IEnumerable<string> Calls => _calls.ToArray();

            public bool Receive(IClientSession session, IMutableMessage message) => Record("Receive");

            public bool ReceiveMeta(IClientSession session, IMutableMessage message) => Record("ReceiveMeta");

            public bool Send(IClientSession session, IMutableMessage message) => Record("Send");

            public bool SendMeta(IClientSession session, IMutableMessage message) => Record("SendMeta");

            private bool Record(string name)
            {
                _calls.Enqueue(name);
                return Allow || (Only != null && Only != name);
            }
        }
    }
}
