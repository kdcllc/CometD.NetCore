using System;
using System.Threading;
using System.Threading.Tasks;
using CometD.NetCore.PubSub.Internal;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Proto = Eventbus.V1;

namespace CometD.NetCore.PubSub
{
    /// <summary>
    /// A client for the Salesforce Pub/Sub API. It uses one gRPC channel per instance.
    /// </summary>
    public sealed partial class PubSubClient
    {
        private readonly int _maxAuthRefreshAttempts;
        private int _disposed;

        /// <summary>Initializes a new instance of the <see cref="PubSubClient"/> class.</summary>
        /// <param name="options">The client options.</param>
        /// <param name="auth">The authentication provider.</param>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        /// <exception cref="ArgumentException">The options have no endpoint.</exception>
        /// <exception cref="ArgumentOutOfRangeException">The refresh attempt limit is negative.</exception>
        public PubSubClient(PubSubClientOptions options, IPubSubAuthProvider auth)
        {
            ArgumentNullException.ThrowIfNull(options);
            ArgumentNullException.ThrowIfNull(auth);
            if (options.Endpoint == null)
            {
                throw new ArgumentException("An endpoint is required.", nameof(options));
            }

            if (options.MaxAuthRefreshAttempts < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(options), "MaxAuthRefreshAttempts cannot be negative.");
            }

            Options = options;
            _maxAuthRefreshAttempts = options.MaxAuthRefreshAttempts;
            Credentials = new AuthCredentialCache(auth, options.Logger ?? NullLogger.Instance);
            Schemas = new SchemaCache();
            Channel = GrpcChannel.ForAddress(options.Endpoint, new GrpcChannelOptions { HttpHandler = options.HttpHandler });
            Rpc = new Proto.PubSub.PubSubClient(Channel);
        }

        internal PubSubClientOptions Options { get; }

        internal GrpcChannel Channel { get; }

        internal Proto.PubSub.PubSubClient Rpc { get; }

        internal AuthCredentialCache Credentials { get; }

        internal SchemaCache Schemas { get; }

        /// <summary>Gets the information about a topic.</summary>
        /// <param name="topic">The topic name, for example <c>/event/My_Event__e</c>.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The topic information.</returns>
        /// <exception cref="PubSubException">The call failed.</exception>
        public async Task<TopicInfo> GetTopicAsync(string topic, CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(topic);

            var request = new Proto.TopicRequest { TopicName = topic };
            var info = await CallAsync(
                async (headers, token) =>
                {
                    using var call = Rpc.GetTopicAsync(request, headers, cancellationToken: token);
                    return await call.ResponseAsync.ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);

            return new TopicInfo(info.TopicName, info.SchemaId, info.CanPublish, info.CanSubscribe);
        }

        /// <summary>Gets the Avro schema JSON for a schema ID. The result is cached.</summary>
        /// <param name="schemaId">The schema ID.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The schema JSON.</returns>
        /// <exception cref="PubSubException">The call failed.</exception>
        public async Task<string> GetSchemaJsonAsync(string schemaId, CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(schemaId);
            ThrowIfDisposed();
            cancellationToken.ThrowIfCancellationRequested();

            if (Schemas.TryGet(schemaId, out var cached))
            {
                return cached;
            }

            var request = new Proto.SchemaRequest { SchemaId = schemaId };
            var schema = await CallAsync(
                async (headers, token) =>
                {
                    using var call = Rpc.GetSchemaAsync(request, headers, cancellationToken: token);
                    return await call.ResponseAsync.ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);

            return Schemas.Add(schemaId, schema.SchemaJson);
        }

        /// <summary>Disposes the gRPC channel. Later calls throw <see cref="ObjectDisposedException"/>.</summary>
        /// <returns>A completed task.</returns>
        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Channel.Dispose();
            }

            return ValueTask.CompletedTask;
        }

        internal static PubSubException ToPubSubException(RpcException exception)
        {
            var status = exception.Status;
            return new PubSubException(
                $"The Pub/Sub API call failed with status {status.StatusCode}.",
                (int)status.StatusCode,
                status.Detail,
                exception);
        }

        internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        /// <summary>
        /// Runs a call with the auth metadata, refreshing rejected credentials a bounded number of times
        /// and mapping gRPC errors.
        /// </summary>
        /// <typeparam name="T">The response type.</typeparam>
        internal async Task<T> CallAsync<T>(
            Func<Metadata, CancellationToken, Task<T>> call,
            CancellationToken cancellationToken)
        {
            ThrowIfDisposed();
            var credentials = await Credentials.GetAsync(cancellationToken).ConfigureAwait(false);

            for (var refreshes = 0; ; refreshes++)
            {
                ThrowIfDisposed();
                try
                {
                    return await call(credentials.CreateMetadata(), cancellationToken).ConfigureAwait(false);
                }
                catch (RpcException ex) when (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException("The Pub/Sub API call was canceled.", ex, cancellationToken);
                }
                catch (RpcException ex) when (ex.StatusCode != StatusCode.Unauthenticated || refreshes >= _maxAuthRefreshAttempts)
                {
                    throw ToPubSubException(ex);
                }
                catch (RpcException)
                {
                    credentials = await Credentials.RefreshAsync(credentials, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }
}
