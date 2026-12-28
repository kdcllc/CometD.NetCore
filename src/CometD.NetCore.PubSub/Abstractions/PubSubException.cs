using System;

namespace CometD.NetCore.PubSub
{
    /// <summary>
    /// A failed Pub/Sub API call.
    /// </summary>
    public class PubSubException : Exception
    {
        /// <summary>Initializes a new instance of the <see cref="PubSubException"/> class.</summary>
        /// <param name="message">The message.</param>
        /// <param name="statusCode">The gRPC status code.</param>
        /// <param name="detail">The optional server detail.</param>
        /// <param name="innerException">The optional cause.</param>
        public PubSubException(string message, int statusCode, string detail = null, Exception innerException = null)
            : base(message, innerException)
        {
            StatusCode = statusCode;
            Detail = detail;
        }

        /// <summary>Gets the gRPC status code.</summary>
        public int StatusCode { get; }

        /// <summary>Gets the server detail, or null.</summary>
        public string Detail { get; }
    }
}
