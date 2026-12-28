using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Net;

using CometD.NetCore.Bayeux;

namespace CometD.NetCore.Tests.TestInfrastructure
{
    /// <summary>One HTTP request received by <see cref="FakeBayeuxServer"/>.</summary>
    public sealed class RecordedRequest
    {
        /// <summary>Absolute URL path, e.g. /cometd/handshake.</summary>
        public string Path { get; init; }

        /// <summary>HTTP method.</summary>
        public string Method { get; init; }

        /// <summary>Request headers.</summary>
        public NameValueCollection Headers { get; init; }

        /// <summary>Request cookies.</summary>
        public IReadOnlyList<Cookie> Cookies { get; init; }

        /// <summary>Raw body decoded as UTF-8.</summary>
        public string Body { get; init; }

        /// <summary>Parsed messages (nested values are Newtonsoft JTokens); empty when the body is not a JSON array.</summary>
        public IReadOnlyList<IDictionary<string, object>> Messages { get; init; }

        /// <summary>True when any message in the request is on <paramref name="channel"/>.</summary>
        public bool HasChannel(string channel)
            => Messages.Any(m => m.TryGetValue(MessageFields.CHANNEL_FIELD, out var value) && (value as string) == channel);
    }
}
