using CometD.NetCore.Bayeux;

using Xunit;

namespace CometD.NetCore.Tests.Bayeux
{
    public class MessageFieldsTests
    {
        [Theory]
        [InlineData(MessageFields.ADVICE_FIELD, "advice")]
        [InlineData(MessageFields.CHANNEL_FIELD, "channel")]
        [InlineData(MessageFields.CLIENT_ID_FIELD, "clientId")]
        [InlineData(MessageFields.CONNECTION_TYPE_FIELD, "connectionType")]
        [InlineData(MessageFields.DATA_FIELD, "data")]
        [InlineData(MessageFields.EVENT_FIELD, "event")]
        [InlineData(MessageFields.REPLAY_ID_FIELD, "replayId")]
        [InlineData(MessageFields.ERROR_FIELD, "error")]
        [InlineData(MessageFields.EXT_FIELD, "ext")]
        [InlineData(MessageFields.ID_FIELD, "id")]
        [InlineData(MessageFields.INTERVAL_FIELD, "interval")]
        [InlineData(MessageFields.MIN_VERSION_FIELD, "minimumVersion")]
        [InlineData(MessageFields.RECONNECT_FIELD, "reconnect")]
        [InlineData(MessageFields.RECONNECT_HANDSHAKE_VALUE, "handshake")]
        [InlineData(MessageFields.RECONNECT_NONE_VALUE, "none")]
        [InlineData(MessageFields.RECONNECT_RETRY_VALUE, "retry")]
        [InlineData(MessageFields.SUBSCRIPTION_FIELD, "subscription")]
        [InlineData(MessageFields.SUCCESSFUL_FIELD, "successful")]
        [InlineData(MessageFields.SUPPORTED_CONNECTION_TYPES_FIELD, "supportedConnectionTypes")]
        [InlineData(MessageFields.TIMEOUT_FIELD, "timeout")]
        [InlineData(MessageFields.TIMESTAMP_FIELD, "timestamp")]
        [InlineData(MessageFields.TRANSPORT_FIELD, "transport")]
        [InlineData(MessageFields.VERSION_FIELD, "version")]
        public void Constant_HasWireValue(string actual, string expected)
        {
            Assert.Equal(expected, actual);
        }
    }
}
