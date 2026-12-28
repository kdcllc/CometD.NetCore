using System.Collections.Generic;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Common;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace CometD.NetCore.Tests.TestInfrastructure
{
    /// <summary>Builders for common Bayeux server messages. Null arguments are omitted from the result.</summary>
    public static class BayeuxMessages
    {
        /// <summary>Client id used by the fakes unless configured otherwise.</summary>
        public const string DefaultClientId = "test-client-id";

        private static readonly JsonSerializer Plain = JsonSerializer.Create(new JsonSerializerSettings());

        /// <summary>Builds an advice object.</summary>
        public static Dictionary<string, object> Advice(string reconnect, int? interval = null, int? timeout = null)
        {
            var advice = new Dictionary<string, object>();
            Set(advice, MessageFields.RECONNECT_FIELD, reconnect);
            Set(advice, MessageFields.INTERVAL_FIELD, interval);
            Set(advice, MessageFields.TIMEOUT_FIELD, timeout);
            return advice;
        }

        /// <summary>Successful /meta/handshake reply.</summary>
        public static Dictionary<string, object> HandshakeSuccess(string clientId = DefaultClientId, string id = null, IDictionary<string, object> advice = null)
        {
            var message = Reply(ChannelFields.META_HANDSHAKE, true, clientId, id, advice);
            message[MessageFields.VERSION_FIELD] = "1.0";
            message[MessageFields.SUPPORTED_CONNECTION_TYPES_FIELD] = new JArray("long-polling");
            return message;
        }

        /// <summary>Failed /meta/handshake reply.</summary>
        public static Dictionary<string, object> HandshakeFailure(string error, string id = null, IDictionary<string, object> advice = null)
            => Failure(ChannelFields.META_HANDSHAKE, error, null, id, advice);

        /// <summary>Successful /meta/connect reply.</summary>
        public static Dictionary<string, object> ConnectSuccess(string clientId = DefaultClientId, string id = null, IDictionary<string, object> advice = null)
            => Reply(ChannelFields.META_CONNECT, true, clientId, id, advice);

        /// <summary>Failed /meta/connect reply.</summary>
        public static Dictionary<string, object> ConnectFailure(string error, string clientId = DefaultClientId, string id = null, IDictionary<string, object> advice = null)
            => Failure(ChannelFields.META_CONNECT, error, clientId, id, advice);

        /// <summary>Successful /meta/subscribe reply.</summary>
        public static Dictionary<string, object> SubscribeSuccess(string subscription, string clientId = DefaultClientId, string id = null)
            => WithSubscription(Reply(ChannelFields.META_SUBSCRIBE, true, clientId, id, null), subscription);

        /// <summary>Failed /meta/subscribe reply.</summary>
        public static Dictionary<string, object> SubscribeFailure(string subscription, string error, string clientId = DefaultClientId, string id = null)
            => WithSubscription(Failure(ChannelFields.META_SUBSCRIBE, error, clientId, id, null), subscription);

        /// <summary>Successful /meta/unsubscribe reply.</summary>
        public static Dictionary<string, object> UnsubscribeSuccess(string subscription, string clientId = DefaultClientId, string id = null)
            => WithSubscription(Reply(ChannelFields.META_UNSUBSCRIBE, true, clientId, id, null), subscription);

        /// <summary>Failed /meta/unsubscribe reply.</summary>
        public static Dictionary<string, object> UnsubscribeFailure(string subscription, string error, string clientId = DefaultClientId, string id = null)
            => WithSubscription(Failure(ChannelFields.META_UNSUBSCRIBE, error, clientId, id, null), subscription);

        /// <summary>Successful /meta/disconnect reply.</summary>
        public static Dictionary<string, object> DisconnectSuccess(string clientId = DefaultClientId, string id = null)
            => Reply(ChannelFields.META_DISCONNECT, true, clientId, id, null);

        /// <summary>Failed /meta/disconnect reply.</summary>
        public static Dictionary<string, object> DisconnectFailure(string error, string clientId = DefaultClientId, string id = null)
            => Failure(ChannelFields.META_DISCONNECT, error, clientId, id, null);

        /// <summary>Successful publish acknowledgement.</summary>
        public static Dictionary<string, object> PublishSuccess(string channel, string clientId = DefaultClientId, string id = null)
            => Reply(channel, true, clientId, id, null);

        /// <summary>Server-delivered data event.</summary>
        public static Dictionary<string, object> Event(string channel, object data, long? replayId = null)
        {
            var message = new Dictionary<string, object> { [MessageFields.CHANNEL_FIELD] = channel };
            Set(message, MessageFields.DATA_FIELD, data);
            Set(message, MessageFields.REPLAY_ID_FIELD, replayId);
            return message;
        }

        /// <summary>Converts a built message to the product's message type, shaped as parsed from the wire (JArray, JObject, long).</summary>
        public static IMutableMessage ToMessage(IDictionary<string, object> message)
            => DictionaryMessage.ParseMessages(PlainSerialize(new[] { message }))[0];

        /// <summary>The default successful reply to a request message, echoing id, channel, clientId and subscription.</summary>
        public static Dictionary<string, object> SuccessReplyTo(IDictionary<string, object> request, string clientId = DefaultClientId, int connectTimeout = 30000)
        {
            var channel = Get(request, MessageFields.CHANNEL_FIELD);
            var id = Get(request, MessageFields.ID_FIELD);
            var sender = Get(request, MessageFields.CLIENT_ID_FIELD) ?? clientId;
            var subscription = Get(request, MessageFields.SUBSCRIPTION_FIELD);

            switch (channel)
            {
                case ChannelFields.META_HANDSHAKE:
                    return HandshakeSuccess(clientId, id);
                case ChannelFields.META_CONNECT:
                    return ConnectSuccess(sender, id, Advice(MessageFields.RECONNECT_RETRY_VALUE, 0, connectTimeout));
                case ChannelFields.META_SUBSCRIBE:
                    return SubscribeSuccess(subscription, sender, id);
                case ChannelFields.META_UNSUBSCRIBE:
                    return UnsubscribeSuccess(subscription, sender, id);
                default:
                    return Reply(channel, true, sender, id, null);
            }
        }

        private static string Get(IDictionary<string, object> message, string key)
            => message.TryGetValue(key, out var value) ? value?.ToString() : null;

        private static Dictionary<string, object> Reply(string channel, bool successful, string clientId, string id, IDictionary<string, object> advice)
        {
            var message = new Dictionary<string, object>
            {
                [MessageFields.CHANNEL_FIELD] = channel,
                [MessageFields.SUCCESSFUL_FIELD] = successful,
            };
            Set(message, MessageFields.CLIENT_ID_FIELD, clientId);
            Set(message, MessageFields.ID_FIELD, id);
            Set(message, MessageFields.ADVICE_FIELD, advice);
            return message;
        }

        private static Dictionary<string, object> Failure(string channel, string error, string clientId, string id, IDictionary<string, object> advice)
        {
            var message = Reply(channel, false, clientId, id, advice);
            Set(message, MessageFields.ERROR_FIELD, error);
            return message;
        }

        private static Dictionary<string, object> WithSubscription(Dictionary<string, object> message, string subscription)
        {
            Set(message, MessageFields.SUBSCRIPTION_FIELD, subscription);
            return message;
        }

        private static void Set(Dictionary<string, object> message, string key, object value)
        {
            if (value != null)
            {
                message[key] = value;
            }
        }

        private static string PlainSerialize(object value)
        {
            var sw = new System.IO.StringWriter();
            Plain.Serialize(sw, value);
            return sw.ToString();
        }
    }
}
