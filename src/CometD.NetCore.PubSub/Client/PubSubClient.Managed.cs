using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using CometD.NetCore.PubSub.Internal;
using Proto = Eventbus.V1;

namespace CometD.NetCore.PubSub
{
    /// <content>
    /// The ManagedSubscribe (beta) part of the client.
    /// </content>
    public sealed partial class PubSubClient : IPubSubClient
    {
        /// <summary>
        /// Beta: subscribes using a managed event subscription, whose replay ID the server keeps. Salesforce offers
        /// ManagedSubscribe as an open beta. Call <see cref="ManagedPubSubEvent.CommitAsync"/> to commit an event;
        /// nothing is stored in <see cref="PubSubClientOptions.ReplayIdStore"/>. The stream is re-opened after a
        /// transient failure, and ends when the server completes it. A commit of an event delivered by a stream
        /// that has ended throws <see cref="InvalidOperationException"/>. The server does not name the topic, so
        /// <see cref="PubSubEvent.Topic"/> holds <paramref name="subscriptionIdOrName"/>.
        /// </summary>
        /// <param name="subscriptionIdOrName">The managed subscription ID or developer name.</param>
        /// <param name="cancellationToken">The cancellation token; cancel it to end the stream.</param>
        /// <returns>The stream of events.</returns>
        /// <exception cref="ArgumentException">The subscription is empty.</exception>
        /// <exception cref="PubSubException">The stream failed and cannot be resumed, a schema lookup failed, or an event cannot be decoded.</exception>
        /// <exception cref="OperationCanceledException">The token was canceled.</exception>
        [Experimental("COMETDPUBSUB001")]
        public IAsyncEnumerable<ManagedPubSubEvent> ManagedSubscribeAsync(
            string subscriptionIdOrName,
            CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(subscriptionIdOrName);
            ThrowIfDisposed();
            return ManagedSubscribeCoreAsync(subscriptionIdOrName, cancellationToken);
        }

        // A Salesforce record ID: 15 or 18 ASCII letters and digits, starting with a digit, which a developer name cannot.
        private static bool IsSalesforceId(string value) =>
            (value.Length == 15 || value.Length == 18) && char.IsAsciiDigit(value[0]) && value.All(char.IsAsciiLetterOrDigit);

        [Experimental("COMETDPUBSUB001")]
        private async IAsyncEnumerable<ManagedPubSubEvent> ManagedSubscribeCoreAsync(
            string subscription,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await using var session = new ManagedSession(cancellationToken);
            session.Start(new ResumableStream<Proto.ManagedFetchRequest, Proto.ManagedFetchResponse>
            {
                Open = (headers, token) => Rpc.ManagedSubscribe(headers, cancellationToken: token),
                CreateFirstRequest = (count, token) =>
                {
                    session.EndCall();
                    var request = new Proto.ManagedFetchRequest { NumRequested = count };
                    if (IsSalesforceId(subscription))
                    {
                        request.SubscriptionId = subscription;
                    }
                    else
                    {
                        request.DeveloperName = subscription;
                    }

                    return ValueTask.FromResult(request);
                },
                CreateTopUpRequest = session.TopUp,
                EventCount = response => response.Events.Count,

                // A commit response says nothing about credit, so it must not cause a top-up.
                PendingRequested = response => response.CommitResponse != null && response.Events.Count == 0
                    ? 1
                    : response.PendingNumRequested,
                BatchSize = Options.BatchSize,
                ReopenOnCompletion = false,
                Credentials = Credentials,
                MaxAuthRefreshAttempts = _maxAuthRefreshAttempts,
                Delay = (delay, token) =>
                {
                    session.EndCall();
                    return BackoffDelay(delay, token);
                },
                ThrowIfDisposed = ThrowIfDisposed,
            });

            while (await session.NextAsync().ConfigureAwait(false) is { } next)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var consumerEvent = next.Event;
                if (string.IsNullOrWhiteSpace(consumerEvent.Event.SchemaId))
                {
                    throw DecodeFailure(subscription, consumerEvent, new ArgumentException("The event has no schema ID."));
                }

                var schemaJson = await GetSchemaJsonAsync(consumerEvent.Event.SchemaId, cancellationToken)
                    .ConfigureAwait(false);
                var decoded = DecodeEvent(subscription, consumerEvent, schemaJson);
                var call = next.Call;

                yield return new ManagedPubSubEvent(
                    decoded.Topic,
                    decoded.EventId,
                    decoded.ReplayId,
                    decoded.SchemaId,
                    decoded.Payload,
                    decoded.Fields,
                    decoded.ChangedFields,
                    decoded.NulledFields,
                    decoded.DiffFields,
                    token => session.CommitAsync(decoded.ReplayId, call, token));
            }
        }
    }
}
