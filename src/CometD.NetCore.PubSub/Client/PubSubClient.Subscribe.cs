using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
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
    /// The Subscribe part of the client.
    /// </content>
    public sealed partial class PubSubClient
    {
        private readonly AvroCodec _subscribeCodec = new AvroCodec();

        /// <summary>Gets or sets the wait between re-opens of a stream; tests replace it.</summary>
        internal Func<TimeSpan, CancellationToken, Task> BackoffDelay { get; set; } = Task.Delay;

        /// <summary>
        /// Subscribes to a topic. Each event's replay ID is stored in <see cref="PubSubClientOptions.ReplayIdStore"/>
        /// before the event is returned, so delivery is at-most-once: if the consumer crashes after the store, the
        /// event is not delivered again. When the server closes the stream, it is re-opened. A re-open uses the
        /// replay ID stored for the topic once this subscription has stored one, and subscriptions to the same
        /// topic share one store entry; until then, the preset and replay ID of the call are used.
        /// </summary>
        /// <param name="topic">The topic name, for example <c>/event/My_Event__e</c>.</param>
        /// <param name="preset">Where to start in the stream.</param>
        /// <param name="replayId">The replay ID, used with <see cref="ReplayPreset.Custom"/>.</param>
        /// <param name="cancellationToken">The cancellation token; cancel it to end the stream.</param>
        /// <returns>The stream of events. It ends only by cancellation or an error.</returns>
        /// <exception cref="ArgumentException">The topic is empty, or a custom preset has no replay ID.</exception>
        /// <exception cref="PubSubException">The stream failed and cannot be resumed, a schema lookup failed, or an event cannot be decoded.</exception>
        /// <exception cref="OperationCanceledException">The token was canceled.</exception>
        public IAsyncEnumerable<PubSubEvent> SubscribeAsync(
            string topic,
            ReplayPreset preset,
            ReadOnlyMemory<byte>? replayId,
            CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(topic);
            if (preset == ReplayPreset.Custom && (replayId == null || replayId.Value.IsEmpty))
            {
                throw new ArgumentException("A replay ID is required with the Custom preset.", nameof(replayId));
            }

            ThrowIfDisposed();
            return SubscribeCoreAsync(topic, preset, replayId, cancellationToken);
        }

        private static bool IsInvalidReplayId(RpcException exception) =>
            exception.StatusCode == StatusCode.InvalidArgument
            && exception.Status.Detail?.Contains("replay", StringComparison.OrdinalIgnoreCase) == true;

        private async IAsyncEnumerable<PubSubEvent> SubscribeCoreAsync(
            string topic,
            ReplayPreset preset,
            ReadOnlyMemory<byte>? replayId,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var store = Options.ReplayIdStore;
            var policy = Options.InvalidReplayIdPolicy;
            var currentPreset = preset;
            var currentReplayId = replayId?.ToArray();
            var fellBack = false;

            // True only once this subscription has stored an ID, and false again after a fallback: before that,
            // the store holds an ID from an earlier run or the rejected one.
            var useStored = false;

            var stream = new ResumableStream<Proto.FetchRequest, Proto.FetchResponse>
            {
                Open = (headers, token) => Rpc.Subscribe(headers, cancellationToken: token),
                CreateFirstRequest = async (count, token) =>
                {
                    var from = currentPreset;
                    ReadOnlyMemory<byte> id = currentReplayId;
                    if (useStored)
                    {
                        var stored = await store.GetAsync(topic, token).ConfigureAwait(false);
                        if (stored is { IsEmpty: false })
                        {
                            from = ReplayPreset.Custom;
                            id = stored.Value;
                        }
                    }

                    var request = new Proto.FetchRequest
                    {
                        TopicName = topic,
                        ReplayPreset = (Proto.ReplayPreset)(int)from,
                        NumRequested = count,
                    };
                    if (from == ReplayPreset.Custom)
                    {
                        request.ReplayId = ByteString.CopyFrom(id.Span);
                    }

                    return request;
                },
                CreateTopUpRequest = count => new Proto.FetchRequest { TopicName = topic, NumRequested = count },
                EventCount = response => response.Events.Count,
                PendingRequested = response => response.PendingNumRequested,
                TryRecover = failure =>
                {
                    if (fellBack || policy == InvalidReplayIdPolicy.Throw || !IsInvalidReplayId(failure))
                    {
                        return false;
                    }

                    fellBack = true;
                    useStored = false;
                    currentPreset = policy == InvalidReplayIdPolicy.FallbackToEarliest
                        ? ReplayPreset.Earliest
                        : ReplayPreset.Latest;
                    currentReplayId = null;
                    Options.Logger?.LogWarning("The replay ID of {Topic} was rejected; resubscribing at {Preset}.", topic, currentPreset);
                    return true;
                },
                BatchSize = Options.BatchSize,
                ReopenOnCompletion = true,
                Credentials = Credentials,
                MaxAuthRefreshAttempts = _maxAuthRefreshAttempts,
                Delay = BackoffDelay,
                ThrowIfDisposed = ThrowIfDisposed,
            };

            await foreach (var response in stream.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                if (response.Events.Count == 0)
                {
                    if (!response.LatestReplayId.IsEmpty)
                    {
                        await store.SetAsync(topic, response.LatestReplayId.Memory, cancellationToken).ConfigureAwait(false);
                        useStored = true;
                    }

                    continue;
                }

                foreach (var consumerEvent in response.Events)
                {
                    if (string.IsNullOrWhiteSpace(consumerEvent.Event.SchemaId))
                    {
                        throw DecodeFailure(topic, consumerEvent, new ArgumentException("The event has no schema ID."));
                    }

                    var schemaJson = await GetSchemaJsonAsync(consumerEvent.Event.SchemaId, cancellationToken)
                        .ConfigureAwait(false);

                    var decoded = DecodeEvent(topic, consumerEvent, schemaJson);
                    await store.SetAsync(topic, decoded.ReplayId, cancellationToken).ConfigureAwait(false);
                    useStored = true;
                    yield return decoded;
                }
            }
        }

        // The message never carries the payload.
        private static PubSubException DecodeFailure(string topic, Proto.ConsumerEvent consumerEvent, Exception inner) =>
            new PubSubException(
                $"Event {consumerEvent.Event.Id} of topic {topic} could not be decoded.",
                (int)StatusCode.Internal,
                innerException: inner);

        private PubSubEvent DecodeEvent(string topic, Proto.ConsumerEvent consumerEvent, string schemaJson)
        {
            try
            {
                return _subscribeCodec.CreateEvent(topic, consumerEvent, schemaJson);
            }
            catch (Exception ex) when (ex is FormatException || ex is OverflowException || ex is AvroException
                || ex is ArgumentException || ex is InvalidCastException)
            {
                throw DecodeFailure(topic, consumerEvent, ex);
            }
        }
    }
}
