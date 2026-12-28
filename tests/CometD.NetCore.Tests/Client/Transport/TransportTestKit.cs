using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Net;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Client.Transport;
using CometD.NetCore.Common;
using CometD.NetCore.Tests.TestInfrastructure;

namespace CometD.NetCore.Tests.Client.Transport
{
    internal static class TransportTestKit
    {
        public static LongPollingTransport Create(
            string url,
            IDictionary<string, object> options = null,
            NameValueCollection headers = null)
        {
            var transport = new LongPollingTransport(options, headers ?? new NameValueCollection()) { Url = url };
            transport.SetCookieCollection(new CookieCollection());
            transport.Init();
            return transport;
        }

        public static IMutableMessage Message(string channel, string id = "1")
            => new DictionaryMessage { Channel = channel, Id = id };

        public static CapturingListener Send(LongPollingTransport transport, params IMutableMessage[] messages)
        {
            var listener = new CapturingListener();
            transport.Send(listener, messages.ToList(), ClientTransport.DEFAULT_TIMEOUT);
            return listener;
        }

        internal sealed class CapturingListener : ITransportListener
        {
            private readonly ConcurrentQueue<Outcome> _outcomes = new ConcurrentQueue<Outcome>();
            private int _sending;

            public int SendingCount => _sending;

            public IReadOnlyList<Outcome> Outcomes => _outcomes.ToArray();

            public Outcome Wait()
            {
                Eventually.True(() => !_outcomes.IsEmpty, "no listener callback", TimeSpan.FromSeconds(5));
                return _outcomes.First();
            }

            public void OnSending(IList<IMessage> messages) => System.Threading.Interlocked.Increment(ref _sending);

            public void OnMessages(IList<IMutableMessage> messages)
                => Add(nameof(OnMessages), messages.Cast<IMessage>(), null);

            public void OnConnectException(Exception ex, IList<IMessage> messages)
                => Add(nameof(OnConnectException), messages, ex);

            public void OnException(Exception ex, IList<IMessage> messages)
                => Add(nameof(OnException), messages, ex);

            public void OnExpire(IList<IMessage> messages) => Add(nameof(OnExpire), messages, null);

            public void OnProtocolError(string info, IList<IMessage> messages)
                => Add(nameof(OnProtocolError), messages, null);

            private void Add(string callback, IEnumerable<IMessage> messages, Exception error)
                => _outcomes.Enqueue(new Outcome(callback, messages.ToList(), error));
        }

        internal sealed class Outcome
        {
            public Outcome(string callback, IList<IMessage> messages, Exception error)
            {
                Callback = callback;
                Messages = messages;
                Error = error;
            }

            public string Callback { get; }

            public IList<IMessage> Messages { get; }

            public Exception Error { get; }
        }
    }
}
