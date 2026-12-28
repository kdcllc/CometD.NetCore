using System;
using System.Net.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CometD.NetCore.PubSub
{
    /// <summary>
    /// Options for the Pub/Sub API client.
    /// </summary>
    public class PubSubClientOptions
    {
        private const int MaxBatchSize = 100;

        private int _batchSize = MaxBatchSize;

        /// <summary>Gets or sets the Pub/Sub API endpoint.</summary>
        public Uri Endpoint { get; set; } = new Uri("https://api.pubsub.salesforce.com:7443");

        /// <summary>Gets or sets the number of events requested at a time, clamped to 1..100.</summary>
        public int BatchSize
        {
            get => _batchSize;
            set => _batchSize = Math.Clamp(value, 1, MaxBatchSize);
        }

        /// <summary>Gets or sets how many times a rejected token is refreshed.</summary>
        public int MaxAuthRefreshAttempts { get; set; } = 3;

        /// <summary>Gets or sets what to do when the server rejects a replay ID.</summary>
        public InvalidReplayIdPolicy InvalidReplayIdPolicy { get; set; } = InvalidReplayIdPolicy.FallbackToLatest;

        /// <summary>Gets or sets the replay ID store.</summary>
        public IReplayIdStore ReplayIdStore { get; set; } = new InMemoryReplayIdStore();

        /// <summary>Gets or sets an optional HTTP handler, for tests and proxies.</summary>
        public HttpMessageHandler HttpHandler { get; set; }

        /// <summary>Gets or sets the logger.</summary>
        public ILogger Logger { get; set; } = NullLogger.Instance;
    }
}
