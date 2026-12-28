using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Client.Transport;

namespace CometD.NetCore.Tests.TestInfrastructure
{
    /// <summary>Thread-safe <see cref="ITransportListener"/> that records every callback.</summary>
    public sealed class RecordingListener : ITransportListener
    {
        private readonly ConcurrentQueue<string> _callbacks = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<IMutableMessage> _received = new ConcurrentQueue<IMutableMessage>();
        private readonly ConcurrentQueue<Exception> _errors = new ConcurrentQueue<Exception>();

        /// <summary>Callback method names in invocation order.</summary>
        public IReadOnlyList<string> Callbacks => _callbacks.ToArray();

        /// <summary>All messages passed to OnMessages.</summary>
        public IReadOnlyList<IMutableMessage> Received => _received.ToArray();

        /// <summary>Exceptions passed to OnException / OnConnectException.</summary>
        public IReadOnlyList<Exception> Errors => _errors.ToArray();

        /// <summary>Records the callback.</summary>
        public void OnSending(IList<IMessage> messages) => _callbacks.Enqueue(nameof(OnSending));

        /// <summary>Records the messages.</summary>
        public void OnMessages(IList<IMutableMessage> messages)
        {
            foreach (var message in messages.ToList())
            {
                _received.Enqueue(message);
            }

            _callbacks.Enqueue(nameof(OnMessages));
        }

        /// <summary>Records the exception.</summary>
        public void OnConnectException(Exception ex, IList<IMessage> messages)
        {
            _errors.Enqueue(ex);
            _callbacks.Enqueue(nameof(OnConnectException));
        }

        /// <summary>Records the exception.</summary>
        public void OnException(Exception ex, IList<IMessage> messages)
        {
            _errors.Enqueue(ex);
            _callbacks.Enqueue(nameof(OnException));
        }

        /// <summary>Records the callback.</summary>
        public void OnExpire(IList<IMessage> messages) => _callbacks.Enqueue(nameof(OnExpire));

        /// <summary>Records the callback.</summary>
        public void OnProtocolError(string info, IList<IMessage> messages) => _callbacks.Enqueue(nameof(OnProtocolError));
    }
}
