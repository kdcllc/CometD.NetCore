using System.Collections.Concurrent;
using System.Linq;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Bayeux.Client;
using CometD.NetCore.Tests.TestInfrastructure;

using Xunit;

using State = CometD.NetCore.Client.BayeuxClient.State;

namespace CometD.NetCore.Tests.Client.BayeuxClientTests
{
    public class ExtensionReentrancyTests : ClientTestBase
    {
        [Fact]
        public void ReceiveMeta_DisconnectOnFailedReply_DoesNotThrowAndDisconnects()
        {
            var transport = new FakeClientTransport();
            var client = Create(transport);
            client.AddExtension(new DisconnectOnFailureExtension());
            client.Handshake();
            Reach(client, State.CONNECTED);

            var ex = Record.Exception(() => Deliver(transport, BayeuxMessages.SubscribeFailure("/foo", "500::boom")));

            Assert.Null(ex);
            Reach(client, State.DISCONNECTED);
            WaitSends(transport, ChannelFields.META_DISCONNECT, 1);
            Assert.Empty(transport.CallbackErrors);
        }

        [Fact]
        public void SendMeta_AddingExtensionDuringEnumeration_AddedExtensionSeesOnlyLaterMessages()
        {
            var transport = new FakeClientTransport();
            var client = Create(transport);
            var added = new CountingExtension();
            client.AddExtension(new AddOnceExtension(added));

            var ex = Record.Exception(() => client.Handshake());
            Assert.Null(ex);
            Reach(client, State.CONNECTED);

            Assert.DoesNotContain(added.SentChannels, c => c == ChannelFields.META_HANDSHAKE);
            WaitSends(transport, ChannelFields.META_CONNECT, 1);
            Assert.Contains(added.SentChannels, c => c == ChannelFields.META_CONNECT);
            Assert.Empty(client.Failures);
        }

        private sealed class DisconnectOnFailureExtension : IExtension
        {
            public bool Receive(IClientSession session, IMutableMessage message) => true;

            public bool ReceiveMeta(IClientSession session, IMutableMessage message)
            {
                if (!message.Successful && message.Channel == ChannelFields.META_SUBSCRIBE)
                {
                    session.Disconnect();
                }

                return true;
            }

            public bool Send(IClientSession session, IMutableMessage message) => true;

            public bool SendMeta(IClientSession session, IMutableMessage message) => true;
        }

        private sealed class CountingExtension : IExtension
        {
            private readonly ConcurrentQueue<string> _sent = new ConcurrentQueue<string>();

            public string[] SentChannels => _sent.ToArray();

            public bool Receive(IClientSession session, IMutableMessage message) => true;

            public bool ReceiveMeta(IClientSession session, IMutableMessage message) => true;

            public bool Send(IClientSession session, IMutableMessage message) => true;

            public bool SendMeta(IClientSession session, IMutableMessage message)
            {
                _sent.Enqueue(message.Channel);
                return true;
            }
        }

        private sealed class AddOnceExtension : IExtension
        {
            private readonly IExtension _toAdd;
            private int _done;

            public AddOnceExtension(IExtension toAdd) => _toAdd = toAdd;

            public bool Receive(IClientSession session, IMutableMessage message) => true;

            public bool ReceiveMeta(IClientSession session, IMutableMessage message) => true;

            public bool Send(IClientSession session, IMutableMessage message) => true;

            public bool SendMeta(IClientSession session, IMutableMessage message)
            {
                if (System.Threading.Interlocked.Exchange(ref _done, 1) == 0)
                {
                    session.AddExtension(_toAdd);
                }

                return true;
            }
        }
    }
}
