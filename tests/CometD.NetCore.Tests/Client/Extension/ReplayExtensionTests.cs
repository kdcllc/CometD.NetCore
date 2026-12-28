using System;
using System.Collections.Generic;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Client.Extension;
using CometD.NetCore.Tests.TestInfrastructure;

using Xunit;

namespace CometD.NetCore.Tests.Client.Extension
{
    public class ReplayExtensionTests
    {
        private const string Channel = "/topic/a";

        private readonly ReplayExtension _sut = new ReplayExtension();

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ReceiveMeta_HandshakeWithReplayFlag_ReturnsTrueAndLeavesExt(bool replay)
        {
            var message = Handshake(new Dictionary<string, object> { ["replay"] = replay });

            Assert.True(_sut.ReceiveMeta(null, message));
            Assert.Equal(replay, message.GetExt(false)["replay"]);
        }

        [Fact]
        public void ReceiveMeta_HandshakeWithoutExt_ReturnsTrueWithoutCreatingExt()
        {
            var message = BayeuxMessages.ToMessage(BayeuxMessages.HandshakeSuccess());

            Assert.True(_sut.ReceiveMeta(null, message));
            Assert.False(message.ContainsKey(MessageFields.EXT_FIELD));
        }

        [Fact]
        public void ReceiveMeta_HandshakeExtWithoutReplayKey_Throws()
        {
            var message = Handshake(new Dictionary<string, object> { ["ack"] = true });

            // CHARACTERIZATION: suspected bug — handshake ext lacking "replay" throws instead of meaning "unsupported".
            Assert.Throws<KeyNotFoundException>(() => _sut.ReceiveMeta(null, message));
        }

        [Fact]
        public void ReceiveMeta_NonHandshake_DoesNotReadExt()
        {
            var message = BayeuxMessages.ToMessage(BayeuxMessages.ConnectSuccess());
            message.GetExt(true)["other"] = 1;

            Assert.True(_sut.ReceiveMeta(null, message));
        }

        [Theory]
        [InlineData(-1L)]
        [InlineData(-2L)]
        [InlineData(1234567890123L)]
        public void SendMeta_Subscribe_AddsReplayMapForSubscription(long replayId)
        {
            _sut.ReceiveMeta(null, Handshake(new Dictionary<string, object> { ["replay"] = true }));
            var message = Request(ChannelFields.META_SUBSCRIBE, Channel, replayId);

            Assert.True(_sut.SendMeta(null, message));

            AssertReplay(message, replayId);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(null)]
        public void SendMeta_Subscribe_AddsReplayEvenWhenServerDoesNotSupportIt(bool? replay)
        {
            if (replay.HasValue)
            {
                _sut.ReceiveMeta(null, Handshake(new Dictionary<string, object> { ["replay"] = replay.Value }));
            }

            var message = Request(ChannelFields.META_SUBSCRIBE, Channel, -1L);

            _sut.SendMeta(null, message);

            // CHARACTERIZATION: suspected bug — server support flag is recorded but never consulted.
            AssertReplay(message, -1L);
        }

        [Fact]
        public void SendMeta_Unsubscribe_AddsReplayMapAndKeepsOtherExtKeys()
        {
            var message = Request(ChannelFields.META_UNSUBSCRIBE, Channel, 7L);
            message.GetExt(true)["keep"] = "yes";
            message.GetExt(true)["replay"] = "stale";

            _sut.SendMeta(null, message);

            AssertReplay(message, 7L);
            Assert.Equal("yes", message.GetExt(false)["keep"]);
        }

        [Theory]
        [InlineData("/meta/handshake")]
        [InlineData("/meta/connect")]
        [InlineData("/meta/disconnect")]
        public void SendMeta_OtherMetaChannel_LeavesMessageUntouched(string channel)
        {
            var message = BayeuxMessages.ToMessage(new Dictionary<string, object> { ["channel"] = channel });

            Assert.True(_sut.SendMeta(null, message));
            Assert.Equal(new[] { "channel" }, message.Keys);
        }

        [Fact]
        public void SendMeta_SubscribeWithoutReplayId_Throws()
        {
            var message = BayeuxMessages.ToMessage(new Dictionary<string, object>
            {
                ["channel"] = ChannelFields.META_SUBSCRIBE,
                ["subscription"] = Channel,
            });

            // CHARACTERIZATION: suspected bug — a subscribe without replayId fails on unboxing null.
            Assert.Throws<NullReferenceException>(() => _sut.SendMeta(null, message));
        }

        [Fact]
        public void SendMeta_SubscribeWithInt32ReplayId_Throws()
        {
            var message = Request(ChannelFields.META_SUBSCRIBE, Channel, -1L);
            message[MessageFields.REPLAY_ID_FIELD] = -1;

            // CHARACTERIZATION: suspected bug — only a boxed Int64 replayId is accepted.
            Assert.Throws<InvalidCastException>(() => _sut.SendMeta(null, message));
        }

        [Fact]
        public void SendMeta_SubscribeWithoutSubscription_Throws()
        {
            var message = Request(ChannelFields.META_SUBSCRIBE, Channel, -1L);
            message.Remove(MessageFields.SUBSCRIPTION_FIELD);

            Assert.Throws<ArgumentNullException>(() => _sut.SendMeta(null, message));
        }

        [Fact]
        public void SendAndReceive_ReturnTrueAndLeaveMessageUnchanged()
        {
            var message = BayeuxMessages.ToMessage(BayeuxMessages.Event(Channel, "x", 5));
            var before = message.Json;

            Assert.True(_sut.Send(null, message));
            Assert.True(_sut.Receive(null, message));
            Assert.Equal(before, message.Json);
        }

        private static IMutableMessage Handshake(Dictionary<string, object> ext)
        {
            var message = BayeuxMessages.HandshakeSuccess();
            message[MessageFields.EXT_FIELD] = ext;
            return BayeuxMessages.ToMessage(message);
        }

        private static IMutableMessage Request(string channel, string subscription, long replayId)
            => BayeuxMessages.ToMessage(new Dictionary<string, object>
            {
                ["channel"] = channel,
                ["subscription"] = subscription,
                [MessageFields.REPLAY_ID_FIELD] = replayId,
            });

        private static void AssertReplay(IMutableMessage message, long replayId)
        {
            var replay = Assert.IsType<Dictionary<string, object>>(message.GetExt(false)["replay"]);
            var entry = Assert.Single(replay);
            Assert.Equal(Channel, entry.Key);
            Assert.Equal(replayId, Assert.IsType<long>(entry.Value));
        }
    }
}
