using System.Collections.Generic;
using System.Linq;
using System.Threading;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Common;
using CometD.NetCore.Tests.TestInfrastructure;

using Newtonsoft.Json.Linq;

using Xunit;

using State = CometD.NetCore.Client.BayeuxClient.State;

namespace CometD.NetCore.Tests.Client.BayeuxClientTests
{
    public class ResubscribeTests : ClientTestBase
    {
        private const string Topic = "/topic/a";

        [Fact]
        public void Rehandshake_ResubscribesOnlySubscribedChannels_Once()
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);
            client.ResubscribeOnRehandshake = true;
            var listener = new Listener();
            client.GetChannel(Topic).Subscribe(listener);
            var left = client.GetChannel("/topic/left");
            left.Subscribe(new Listener());
            left.Unsubscribe();
            var late = client.GetChannel("/topic/late");
            var rejected = 0;
            transport.Responder = r =>
            {
                // the rehandshake stays unanswered until the test replies to it
                if (On(r, ChannelFields.META_HANDSHAKE))
                {
                    return TransportReply.None();
                }

                return On(r, ChannelFields.META_CONNECT) && Interlocked.Exchange(ref rejected, 1) == 0
                    ? TransportReply.With(BayeuxMessages.ConnectFailure("402", advice: BayeuxMessages.Advice("handshake")))
                    : null;
            };

            // subscribing while rehandshaking is queued, and must not be sent a second time
            WaitSends(transport, ChannelFields.META_HANDSHAKE, 2);
            late.Subscribe(new Listener());
            var handshake = transport.Sends.Last(s => On(s, ChannelFields.META_HANDSHAKE)).Listener;
            handshake.OnMessages(new List<IMutableMessage> { BayeuxMessages.ToMessage(BayeuxMessages.HandshakeSuccess()) });

            Reach(client, State.CONNECTED);
            var subscriptions = transport.Sends.SelectMany(s => s.Messages)
                .Where(m => m.Channel == ChannelFields.META_SUBSCRIBE)
                .Select(m => (string)m[MessageFields.SUBSCRIPTION_FIELD])
                .ToList();
            Assert.Equal(2, subscriptions.Count(s => s == Topic));
            Assert.Equal(1, subscriptions.Count(s => s == "/topic/left"));
            Assert.Equal(1, subscriptions.Count(s => s == "/topic/late"));
            Deliver(transport, BayeuxMessages.Event(Topic, "after"));
            Assert.Equal("after", listener.Wait().Data);
        }

        [Fact]
        public void RequestedHandshake_DoesNotResubscribe()
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);
            client.ResubscribeOnRehandshake = true;
            client.GetChannel(Topic).Subscribe(new Listener());
            client.Abort();

            // let the old session drain: a late connect reply would start a second connect loop
            Eventually.True(() => !transport.IsSending, "idle");
            Thread.Sleep(200);
            client.Handshake();
            Reach(client, State.CONNECTED);
            var rejected = 0;
            transport.Responder = r => On(r, ChannelFields.META_CONNECT) && Interlocked.Exchange(ref rejected, 1) == 0
                ? TransportReply.With(BayeuxMessages.ConnectFailure("402", advice: BayeuxMessages.Advice("handshake")))
                : null;

            WaitSends(transport, ChannelFields.META_HANDSHAKE, 3);
            Reach(client, State.CONNECTED);
            Assert.Equal(1, Count(transport, ChannelFields.META_SUBSCRIBE));
        }

        [Fact]
        public void EventReplayId_UpdatesChannelToken_WithoutTheOptIn()
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);
            var listener = new Listener();
            var channel = client.GetChannel(Topic);
            channel.Subscribe(listener);
            WaitSends(transport, ChannelFields.META_CONNECT, 1);

            Deliver(transport, BayeuxMessages.Event(Topic, new Dictionary<string, object> { ["event"] = new { replayId = 12 } }));

            Assert.Equal(new ReplayToken(12), ((AbstractSessionChannel)channel).ReplayToken);
            Assert.IsType<JObject>(listener.Wait().Data);
        }

        [Theory]
        [InlineData("true")]
        [InlineData("{}")]
        [InlineData("[1]")]
        [InlineData("null")]
        public void UnusableReplayId_IsIgnored_AndTheEventDelivered(string json)
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);
            var listener = new Listener();
            var channel = client.GetChannel(Topic);
            channel.Subscribe(listener);
            WaitSends(transport, ChannelFields.META_CONNECT, 1);

            Deliver(transport, BayeuxMessages.Event(Topic, JObject.Parse("{\"event\":{\"replayId\":" + json + "}}")));

            listener.Wait();
            Assert.Equal(ReplayToken.NewEvents, ((AbstractSessionChannel)channel).ReplayToken);
        }
    }
}
