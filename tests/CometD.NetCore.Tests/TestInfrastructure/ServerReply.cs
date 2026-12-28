using System;
using System.Collections.Generic;

namespace CometD.NetCore.Tests.TestInfrastructure
{
    /// <summary>A scripted HTTP response of <see cref="FakeBayeuxServer"/>.</summary>
    public sealed class ServerReply
    {
        /// <summary>Messages serialized as the JSON array body (ignored when <see cref="RawBody"/> is set).</summary>
        public IList<IDictionary<string, object>> Messages { get; init; } = new List<IDictionary<string, object>>();

        /// <summary>HTTP status code.</summary>
        public int StatusCode { get; init; } = 200;

        /// <summary>Body sent verbatim, possibly invalid JSON.</summary>
        public string RawBody { get; init; }

        /// <summary>Delay before responding; null uses the server default (the connect hold for /meta/connect).</summary>
        public TimeSpan? Delay { get; init; }

        /// <summary>Values of Set-Cookie response headers.</summary>
        public IList<string> SetCookies { get; init; } = new List<string>();

        /// <summary>A 200 reply carrying the given messages.</summary>
        public static ServerReply With(params IDictionary<string, object>[] messages)
            => new ServerReply { Messages = new List<IDictionary<string, object>>(messages) };
    }
}
