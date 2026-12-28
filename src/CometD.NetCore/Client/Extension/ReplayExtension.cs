using System.Collections.Generic;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Bayeux.Client;

using Newtonsoft.Json.Linq;

namespace CometD.NetCore.Client.Extension
{
    public class ReplayExtension : IExtension
    {
        private const string EXTENSION_NAME = "replay";

        // Recorded from the handshake but deliberately not consulted: the replay ext is always
        // added to subscribe/unsubscribe, even without server support, for compatibility.
        private volatile bool _serverSupportsReplay = false;

        public bool Receive(IClientSession session, IMutableMessage message)
        {
            // can retrieve actual replay ids for messages here if needed.
            // var ext = (Dictionary<string, object>)message.GetExt(false);
            // var e = ext[Message_Fields.EVENT_FIELD];
            return true;
        }

        public bool ReceiveMeta(IClientSession session, IMutableMessage message)
        {
            if (ChannelFields.META_HANDSHAKE.Equals(message.Channel))
            {
                var ext = (Dictionary<string, object>)message.GetExt(false);
                object flag = null;
                ext?.TryGetValue(EXTENSION_NAME, out flag);
                _serverSupportsReplay = true.Equals(flag is JValue json ? json.Value : flag);
            }

            return true;
        }

        public bool Send(IClientSession session, IMutableMessage message)
        {
            return true;
        }

        public bool SendMeta(IClientSession session, IMutableMessage message)
        {
            if (ChannelFields.META_SUBSCRIBE.Equals(message.Channel) ||
                ChannelFields.META_UNSUBSCRIBE.Equals(message.Channel))
            {
                // IMutableMessage has no token member, so read the field as DictionaryMessage.ReplayToken does.
                var token = message.TryGetValue(MessageFields.REPLAY_ID_FIELD, out var replayId)
                    ? ReplayToken.FromWire(replayId)
                    : ReplayToken.NewEvents;

                var value = new Dictionary<string, object>
                {
                    { message.Subscription, token.ToWireValue() }
                };

                message.GetExt(true)[EXTENSION_NAME] = value;
            }

            return true;
        }
    }
}
