using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avro;
using CometD.NetCore.PubSub.Internal;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.Extensions.Logging;
using Proto = Eventbus.V1;

namespace CometD.NetCore.PubSub
{
    /// <content>
    /// The Publish part of the client.
    /// </content>
    public sealed partial class PubSubClient
    {
        private readonly AvroCodec _publishCodec = new AvroCodec();

        /// <summary>
        /// Publishes events to a topic. Each event is Avro-encoded with the current topic schema and gets a new
        /// GUID as its event ID. All events are encoded and checked before the first request is sent.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Keys that are not fields of the topic schema are silently dropped, so check the spelling of field names.
        /// A field with a timestamp logical type takes a <see cref="DateTime"/>.
        /// </para>
        /// <para>
        /// When the schema has these fields and an event omits them, <c>CreatedDate</c> is set to the current UTC
        /// time (epoch milliseconds for a <c>long</c> field) and <c>CreatedById</c> is set to an empty string:
        /// the credentials carry no user ID, and Salesforce sets the real value on the server.
        /// </para>
        /// <para>
        /// An encoded event may be at most 1 MB. Events are split, in order, into requests of at most 3 MB each.
        /// More than 200 events in one call logs a warning. The split requests are not atomic: when the events are
        /// split across several requests and a later request fails, the earlier requests may already have been
        /// published, and their results are not returned. Retrying the whole batch can then publish duplicates.
        /// </para>
        /// </remarks>
        /// <param name="topic">The topic name.</param>
        /// <param name="events">The events, as field name to value maps.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>One result per event, in input order. Check <see cref="PublishResult.IsSuccess"/> on each.</returns>
        /// <exception cref="ArgumentException">The topic is empty, or an event is null, does not fit the schema, or is over 1 MB.</exception>
        /// <exception cref="PubSubException">
        /// The topic does not allow publishing, or a call failed. When the events are split across several requests and
        /// a later request fails, the earlier requests may already have been published, so retrying the whole batch
        /// can publish duplicates.
        /// </exception>
        /// <exception cref="OperationCanceledException">The token was canceled.</exception>
        public async Task<IReadOnlyList<PublishResult>> PublishAsync(
            string topic,
            IEnumerable<IReadOnlyDictionary<string, object>> events,
            CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(topic);
            ArgumentNullException.ThrowIfNull(events);
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            var input = new List<IReadOnlyDictionary<string, object>>(events);
            if (input.Count == 0)
            {
                return Array.Empty<PublishResult>();
            }

            if (input.Contains(null))
            {
                throw new ArgumentException("An event cannot be null.", nameof(events));
            }

            if (input.Count > PublishBatcher.RecommendedMaxEvents)
            {
                Options.Logger?.LogWarning(
                    "Publishing {Count} events to {Topic}; at most {Recommended} per call are recommended.",
                    input.Count,
                    topic,
                    PublishBatcher.RecommendedMaxEvents);
            }

            var info = await GetTopicAsync(topic, cancellationToken).ConfigureAwait(false);
            if (!info.CanPublish)
            {
                throw new PubSubException($"Publishing to topic '{topic}' is not allowed.", (int)StatusCode.PermissionDenied);
            }

            var producerEvents = await EncodeAsync(info.SchemaId, input, cancellationToken).ConfigureAwait(false);

            var results = new List<PublishResult>(input.Count);
            foreach (var request in PublishBatcher.Split(topic, producerEvents))
            {
                var response = await CallAsync(
                    async (headers, token) =>
                    {
                        using var call = Rpc.PublishAsync(request, headers, cancellationToken: token);
                        return await call.ResponseAsync.ConfigureAwait(false);
                    },
                    cancellationToken).ConfigureAwait(false);

                // Results are matched to events by position, so a different count cannot be mapped.
                if (response.Results.Count != request.Events.Count)
                {
                    throw new PubSubException(
                        $"The server returned {response.Results.Count} results for {request.Events.Count} events.",
                        (int)StatusCode.Internal);
                }

                foreach (var result in response.Results)
                {
                    results.Add(ToPublishResult(result));
                }
            }

            return results;
        }

        private static PublishResult ToPublishResult(Proto.PublishResult result)
        {
            string error = null;
            if (result.Error != null)
            {
                error = result.Error.Msg.Length > 0 ? result.Error.Msg : result.Error.Code.ToString();
            }

            return new PublishResult(result.ReplayId.Memory, result.CorrelationKey, error);
        }

        private async Task<IReadOnlyList<Proto.ProducerEvent>> EncodeAsync(
            string schemaId,
            IReadOnlyList<IReadOnlyDictionary<string, object>> input,
            CancellationToken cancellationToken)
        {
            var schemaJson = await GetSchemaJsonAsync(schemaId, cancellationToken).ConfigureAwait(false);
            var schema = _publishCodec.GetSchema(schemaId, schemaJson) as RecordSchema
                ?? throw new ArgumentException($"Schema '{schemaId}' is not a record schema.");
            var now = DateTimeOffset.UtcNow;

            var encoded = new List<Proto.ProducerEvent>(input.Count);
            foreach (var fields in input)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var payload = _publishCodec.Encode(schemaId, schemaJson, PlatformEventDefaults.Apply(schema, fields, now));
                if (payload.Length > PublishBatcher.MaxEventBytes)
                {
                    throw new ArgumentException(
                        $"Event {encoded.Count} is {payload.Length} bytes encoded; the limit is {PublishBatcher.MaxEventBytes}.",
                        "events");
                }

                encoded.Add(new Proto.ProducerEvent
                {
                    Id = Guid.NewGuid().ToString(),
                    SchemaId = schemaId,
                    Payload = UnsafeByteOperations.UnsafeWrap(payload),
                });
            }

            return encoded;
        }
    }
}
