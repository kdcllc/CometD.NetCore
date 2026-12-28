using System;

namespace CometD.NetCore.PubSub
{
    /// <summary>
    /// The outcome of publishing one event.
    /// </summary>
    public class PublishResult
    {
        /// <summary>Initializes a new instance of the <see cref="PublishResult"/> class.</summary>
        /// <param name="replayId">The replay ID of the published event.</param>
        /// <param name="correlationKey">The correlation key of the event.</param>
        /// <param name="error">The error, or null on success.</param>
        public PublishResult(ReadOnlyMemory<byte> replayId, string correlationKey, string error)
        {
            ReplayId = replayId;
            CorrelationKey = correlationKey;
            Error = error;
        }

        /// <summary>Gets the replay ID of the published event.</summary>
        public ReadOnlyMemory<byte> ReplayId { get; }

        /// <summary>Gets the correlation key of the event.</summary>
        public string CorrelationKey { get; }

        /// <summary>Gets the error, or null on success.</summary>
        public string Error { get; }

        /// <summary>Gets a value indicating whether the event was published.</summary>
        public bool IsSuccess => Error == null;
    }
}
