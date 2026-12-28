using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Bayeux.Client;
using CometD.NetCore.Client;
using CometD.NetCore.Client.Transport;
using CometD.NetCore.Tests.TestInfrastructure;

using Xunit;

using State = CometD.NetCore.Client.BayeuxClient.State;

namespace CometD.NetCore.Tests.Client.BayeuxClientTests
{
    public abstract class ClientTestBase : IDisposable
    {
        protected const string Url = "http://127.0.0.1:1/cometd/";

        private readonly List<BayeuxClient> _clients = new List<BayeuxClient>();

        public void Dispose()
        {
            foreach (var client in _clients)
            {
                try
                {
                    client.Abort();
                }
                catch (InvalidOperationException)
                {
                    // CHARACTERIZATION: suspected bug — state changes on a disposed client throw ObjectDisposedException,
                    // and LongPollingTransport.Abort can throw "Collection was modified" with requests in flight
                }

                client.Dispose();
            }

            GC.SuppressFinalize(this);
        }

        protected static int Count(FakeClientTransport transport, string channel)
            => transport.Sends.Count(s => s.Messages.Any(m => m.Channel == channel));

        protected static IMutableMessage First(FakeClientTransport transport, string channel)
            => transport.Sends.SelectMany(s => s.Messages).First(m => m.Channel == channel);

        protected static void WaitSends(FakeClientTransport transport, string channel, int count)
            => Eventually.True(() => Count(transport, channel) >= count, $"{count} sends on {channel}");

        protected static bool On(SendRecord record, string channel) => record.Messages[0].Channel == channel;

        protected static void Deliver(FakeClientTransport transport, IDictionary<string, object> message)
        {
            var listener = transport.Sends.Last(s => On(s, ChannelFields.META_CONNECT)).Listener;
            listener.OnMessages(new List<IMutableMessage> { BayeuxMessages.ToMessage(message) });
        }

        protected static Listener Listen(BayeuxClient client, string channel)
        {
            var listener = new Listener();
            client.GetChannel(channel).AddListener(listener);
            return listener;
        }

        protected TestClient Create(FakeClientTransport transport) => Track(new TestClient(Url, transport));

        protected TestClient Track(TestClient client)
        {
            _clients.Add(client);
            return client;
        }

        protected TestClient Connect(FakeClientTransport transport)
        {
            var client = Create(transport);
            client.Handshake();
            Reach(client, State.CONNECTED);
            return client;
        }

        protected void Reach(TestClient client, State state)
            => Eventually.True(() => client.Current == state, $"state {state}, was {client.Current}");

        public sealed class TestClient : BayeuxClient
        {
            public TestClient(string url, ClientTransport transport)
                : base(url, transport)
            {
                // the channel map is not thread-safe: create meta channels before transport threads touch it
                foreach (var channel in new[]
                {
                    ChannelFields.META_HANDSHAKE, ChannelFields.META_CONNECT, ChannelFields.META_SUBSCRIBE,
                    ChannelFields.META_UNSUBSCRIBE, ChannelFields.META_DISCONNECT,
                })
                {
                    GetChannel(channel);
                }
            }

            public ConcurrentQueue<Exception> Failures { get; } = new ConcurrentQueue<Exception>();

            public State Current => CurrentState;

            public override void OnFailure(Exception e, IList<IMessage> messages)
            {
                Failures.Enqueue(e);
                base.OnFailure(e, messages);
            }
        }

        public sealed class Listener : IMessageListener
        {
            private readonly ConcurrentQueue<IMessage> _messages = new ConcurrentQueue<IMessage>();

            public IReadOnlyList<IMessage> Messages => _messages.ToArray();

            public void OnMessage(IClientSessionChannel channel, IMessage message) => _messages.Enqueue(message);

            public IMessage Wait()
            {
                Eventually.True(() => !_messages.IsEmpty, "listener was not notified");
                return Messages[0];
            }
        }
    }
}
