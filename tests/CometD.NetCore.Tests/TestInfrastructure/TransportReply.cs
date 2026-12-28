using System;
using System.Collections.Generic;

namespace CometD.NetCore.Tests.TestInfrastructure
{
    /// <summary>Which listener callback <see cref="FakeClientTransport"/> invokes.</summary>
    public enum TransportReplyKind
    {
        Messages,
        Exception,
        ConnectException,
        Expire,
        ProtocolError,
        None,
    }

    /// <summary>A scripted reply of <see cref="FakeClientTransport"/>.</summary>
    public sealed class TransportReply
    {
        private TransportReply(TransportReplyKind kind)
        {
            Kind = kind;
        }

        /// <summary>Callback kind.</summary>
        public TransportReplyKind Kind { get; }

        /// <summary>Messages for OnMessages.</summary>
        public IList<IDictionary<string, object>> Messages { get; private init; }

        /// <summary>Exception for OnException / OnConnectException.</summary>
        public Exception Error { get; private init; }

        /// <summary>Info for OnProtocolError.</summary>
        public string Info { get; private init; }

        /// <summary>Reply through OnMessages.</summary>
        public static TransportReply With(params IDictionary<string, object>[] messages)
            => new TransportReply(TransportReplyKind.Messages) { Messages = messages };

        /// <summary>Reply through OnException.</summary>
        public static TransportReply Exception(Exception error)
            => new TransportReply(TransportReplyKind.Exception) { Error = error };

        /// <summary>Reply through OnConnectException (OnSending is not called).</summary>
        public static TransportReply ConnectException(Exception error)
            => new TransportReply(TransportReplyKind.ConnectException) { Error = error };

        /// <summary>Reply through OnExpire.</summary>
        public static TransportReply Expire() => new TransportReply(TransportReplyKind.Expire);

        /// <summary>Reply through OnProtocolError.</summary>
        public static TransportReply ProtocolError(string info)
            => new TransportReply(TransportReplyKind.ProtocolError) { Info = info };

        /// <summary>Call OnSending only and never answer.</summary>
        public static TransportReply None() => new TransportReply(TransportReplyKind.None);
    }
}
