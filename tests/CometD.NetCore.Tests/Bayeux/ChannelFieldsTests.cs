using CometD.NetCore.Bayeux;

using Xunit;

namespace CometD.NetCore.Tests.Bayeux
{
    public class ChannelFieldsTests
    {
        [Theory]
        [InlineData(ChannelFields.META, "/meta")]
        [InlineData(ChannelFields.META_CONNECT, "/meta/connect")]
        [InlineData(ChannelFields.META_DISCONNECT, "/meta/disconnect")]
        [InlineData(ChannelFields.META_HANDSHAKE, "/meta/handshake")]
        [InlineData(ChannelFields.META_SUBSCRIBE, "/meta/subscribe")]
        [InlineData(ChannelFields.META_UNSUBSCRIBE, "/meta/unsubscribe")]
        public void Constant_HasWireValue(string actual, string expected)
        {
            Assert.Equal(expected, actual);
        }
    }
}
