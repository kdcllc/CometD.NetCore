using System.Collections.Generic;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Client.Transport;

namespace CometD.NetCore.Tests.TestInfrastructure
{
    /// <summary>One <see cref="FakeClientTransport.Send"/> call.</summary>
    public sealed class SendRecord
    {
        /// <summary>Captures the arguments of a send.</summary>
        public SendRecord(ITransportListener listener, IReadOnlyList<IMutableMessage> messages, int timeout)
        {
            Listener = listener;
            Messages = messages;
            Timeout = timeout;
        }

        /// <summary>Listener passed to the send.</summary>
        public ITransportListener Listener { get; }

        /// <summary>Messages sent.</summary>
        public IReadOnlyList<IMutableMessage> Messages { get; }

        /// <summary>Request timeout passed to the send.</summary>
        public int Timeout { get; }
    }
}
