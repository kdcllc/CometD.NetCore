using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;

namespace CometD.NetCore.PubSub
{
    /// <summary>
    /// A client for the Salesforce Pub/Sub API.
    /// </summary>
    public interface IPubSubClient : IAsyncDisposable
    {
        /// <summary>Gets the information about a topic.</summary>
        /// <param name="topic">The topic name, for example <c>/event/My_Event__e</c>.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The topic information.</returns>
        Task<TopicInfo> GetTopicAsync(string topic, CancellationToken cancellationToken);

        /// <summary>Gets the Avro schema JSON for a schema ID.</summary>
        /// <param name="schemaId">The schema ID.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The schema JSON.</returns>
        Task<string> GetSchemaJsonAsync(string schemaId, CancellationToken cancellationToken);

        /// <summary>Subscribes to a topic.</summary>
        /// <param name="topic">The topic name.</param>
        /// <param name="preset">Where to start in the stream.</param>
        /// <param name="replayId">The replay ID, used with <see cref="ReplayPreset.Custom"/>.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The stream of events.</returns>
        IAsyncEnumerable<PubSubEvent> SubscribeAsync(
            string topic,
            ReplayPreset preset,
            ReadOnlyMemory<byte>? replayId,
            CancellationToken cancellationToken);

        /// <summary>Publishes events to a topic.</summary>
        /// <param name="topic">The topic name.</param>
        /// <param name="events">The events, as field name to value maps.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>One result per event.</returns>
        Task<IReadOnlyList<PublishResult>> PublishAsync(
            string topic,
            IEnumerable<IReadOnlyDictionary<string, object>> events,
            CancellationToken cancellationToken);

        /// <summary>
        /// Beta: subscribes using a managed event subscription. Salesforce offers ManagedSubscribe as an open beta.
        /// </summary>
        /// <param name="subscriptionIdOrName">The managed subscription ID or developer name.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The stream of events.</returns>
        [Experimental("COMETDPUBSUB001")]
        IAsyncEnumerable<ManagedPubSubEvent> ManagedSubscribeAsync(
            string subscriptionIdOrName,
            CancellationToken cancellationToken);
    }
}
