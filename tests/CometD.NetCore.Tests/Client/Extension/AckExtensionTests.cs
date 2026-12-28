using System.Collections.Generic;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Client.Extension;
using CometD.NetCore.Tests.TestInfrastructure;

using Xunit;

namespace CometD.NetCore.Tests.Client.Extension
{
    public class AckExtensionTests
    {
        private readonly AckExtension _sut = new AckExtension();

        [Fact]
        public void Constants_ExtFieldAndUnsetChannelFields()
        {
            Assert.Equal("ack", AckExtension.EXT_FIELD);
            Assert.Null(_sut.Channel_Fields);
        }

        [Fact]
        public void SendMeta_Handshake_RequestsAck()
        {
            var message = Request(ChannelFields.META_HANDSHAKE);

            Assert.True(_sut.SendMeta(null, message));
            Assert.Equal(true, message.GetExt(false)["ack"]);
        }

        [Fact]
        public void SendMeta_ConnectAfterSupportedHandshake_SendsMinusOne()
        {
            Negotiate(true);

            Assert.Equal(-1, SentAck());
        }

        [Theory]
        [InlineData(false)]
        [InlineData("true")]
        [InlineData(null)]
        public void SendMeta_ConnectWhenServerDoesNotSupportAck_AddsNoExt(object ack)
        {
            Negotiate(ack);
            Assert.True(_sut.ReceiveMeta(null, Connect(true, 5L)));

            AssertNoAckSent();
        }

        [Fact]
        public void SendMeta_ConnectWhenHandshakeHadNoExt_AddsNoExt()
        {
            _sut.ReceiveMeta(null, BayeuxMessages.ToMessage(BayeuxMessages.HandshakeSuccess()));

            AssertNoAckSent();
        }

        [Fact]
        public void ReceiveMeta_HandshakeExtWithoutAckKey_MeansUnsupported()
        {
            var message = BayeuxMessages.HandshakeSuccess();
            message["ext"] = new Dictionary<string, object> { ["replay"] = true };

            // FIXED (B50): a handshake ext lacking "ack" means "unsupported" instead of throwing.
            Negotiate(true);
            Assert.True(_sut.ReceiveMeta(null, BayeuxMessages.ToMessage(message)));
            AssertNoAckSent();
        }

        [Theory]
        [InlineData(5L, 5)]
        [InlineData("7", 7)]
        public void ReceiveMeta_SuccessfulConnect_TracksAckId(object ack, int expected)
        {
            Negotiate(true);

            Assert.True(_sut.ReceiveMeta(null, Connect(true, ack)));

            Assert.Equal(expected, SentAck());
        }

        [Theory]
        [InlineData("abc")]
        [InlineData(null)]
        [InlineData(3000000000L)]
        public void ReceiveMeta_UnusableAckValue_KeepsPreviousId(object ack)
        {
            Negotiate(true);
            _sut.ReceiveMeta(null, Connect(true, 4L));

            _sut.ReceiveMeta(null, Connect(true, ack));

            Assert.Equal(4, SentAck());
        }

        [Fact]
        public void ReceiveMeta_ConnectWithoutExtOrAckKey_KeepsPreviousId()
        {
            Negotiate(true);
            _sut.ReceiveMeta(null, Connect(true, 4L));
            var noExt = BayeuxMessages.ToMessage(BayeuxMessages.ConnectSuccess());
            var noKey = BayeuxMessages.ToMessage(BayeuxMessages.ConnectSuccess());
            noKey.GetExt(true)["other"] = 1;

            _sut.ReceiveMeta(null, noExt);
            _sut.ReceiveMeta(null, noKey);

            Assert.Equal(4, SentAck());
        }

        [Fact]
        public void ReceiveMeta_FailedConnectOrOtherChannel_IgnoresAckId()
        {
            Negotiate(true);
            var subscribe = BayeuxMessages.ToMessage(BayeuxMessages.SubscribeSuccess("/a"));
            subscribe.GetExt(true)["ack"] = 9L;

            _sut.ReceiveMeta(null, Connect(false, 8L));
            _sut.ReceiveMeta(null, subscribe);

            Assert.Equal(-1, SentAck());
        }

        [Fact]
        public void SendMeta_NewHandshake_ResetsAckIdButKeepsSupport()
        {
            Negotiate(true);
            _sut.ReceiveMeta(null, Connect(true, 12L));

            _sut.SendMeta(null, Request(ChannelFields.META_HANDSHAKE));

            Assert.Equal(-1, SentAck());
        }

        [Fact]
        public void SendReceiveAndOtherMeta_ReturnTrueWithoutChangingMessage()
        {
            Negotiate(true);
            var data = BayeuxMessages.ToMessage(BayeuxMessages.Event("/a", "x"));
            var subscribe = Request(ChannelFields.META_SUBSCRIBE);

            Assert.True(_sut.Send(null, data));
            Assert.True(_sut.Receive(null, data));
            Assert.True(_sut.SendMeta(null, subscribe));

            Assert.False(data.ContainsKey("ext"));
            Assert.False(subscribe.ContainsKey("ext"));
        }

        private static IMutableMessage Request(string channel)
            => BayeuxMessages.ToMessage(new Dictionary<string, object> { ["channel"] = channel });

        private static IMutableMessage Connect(bool successful, object ack)
        {
            var message = successful
                ? BayeuxMessages.ConnectSuccess()
                : BayeuxMessages.ConnectFailure("402::nope");
            message["ext"] = new Dictionary<string, object> { ["ack"] = ack };
            return BayeuxMessages.ToMessage(message);
        }

        private void Negotiate(object ack)
        {
            var message = BayeuxMessages.HandshakeSuccess();
            message["ext"] = new Dictionary<string, object> { ["ack"] = ack };
            Assert.True(_sut.ReceiveMeta(null, BayeuxMessages.ToMessage(message)));
        }

        private object SentAck()
        {
            var message = Request(ChannelFields.META_CONNECT);
            Assert.True(_sut.SendMeta(null, message));
            return message.GetExt(false)["ack"];
        }

        private void AssertNoAckSent()
        {
            var message = Request(ChannelFields.META_CONNECT);
            Assert.True(_sut.SendMeta(null, message));
            Assert.False(message.ContainsKey("ext"));
        }
    }
}
