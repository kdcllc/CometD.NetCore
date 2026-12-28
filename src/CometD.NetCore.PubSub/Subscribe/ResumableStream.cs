using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;

namespace CometD.NetCore.PubSub.Internal
{
    /// <summary>
    /// A bidirectional, credit-based stream that is re-opened after the server closes it. It does the flow
    /// control, the bounded auth refresh and the backoff; the caller supplies the message types through delegates.
    /// One instance serves one enumeration. It starts no background task.
    /// </summary>
    /// <typeparam name="TRequest">The request message type.</typeparam>
    /// <typeparam name="TResponse">The response message type.</typeparam>
    internal sealed class ResumableStream<TRequest, TResponse>
    {
        private const int MaxRequested = 100;

        private static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(30);

        // Request streams allow one write at a time. Not disposed: it never allocates a wait handle.
        private readonly SemaphoreSlim _writeGate = new SemaphoreSlim(1, 1);
        private AsyncDuplexStreamingCall<TRequest, TResponse> _call;

        /// <summary>Gets the function that starts a call.</summary>
        public Func<Metadata, CancellationToken, AsyncDuplexStreamingCall<TRequest, TResponse>> Open { get; init; }

        /// <summary>Gets the factory of the first request of each call, given the number of events to request.</summary>
        public Func<int, CancellationToken, ValueTask<TRequest>> CreateFirstRequest { get; init; }

        /// <summary>
        /// Gets the factory of a top-up request, given the number of events to request. Null writes nothing: the
        /// caller holds the credit and sends it itself.
        /// </summary>
        public Func<int, TRequest> CreateTopUpRequest { get; init; }

        /// <summary>Gets the number of events in a response.</summary>
        public Func<TResponse, int> EventCount { get; init; }

        /// <summary>
        /// Gets the number of requested events the server still owes, as the response reports it. Return a positive
        /// number for a response that says nothing about credit, or it causes a top-up.
        /// </summary>
        public Func<TResponse, int> PendingRequested { get; init; }

        /// <summary>Gets an optional handler of a failed call; true re-opens at once. It must not allow a loop.</summary>
        public Func<RpcException, bool> TryRecover { get; init; }

        /// <summary>Gets the number of events requested at a time.</summary>
        public int BatchSize { get; init; }

        /// <summary>Gets a value indicating whether a normal completion re-opens the stream or ends it.</summary>
        public bool ReopenOnCompletion { get; init; }

        /// <summary>Gets the credential cache.</summary>
        public AuthCredentialCache Credentials { get; init; }

        /// <summary>Gets how many consecutive rejections are answered with a refresh.</summary>
        public int MaxAuthRefreshAttempts { get; init; }

        /// <summary>Gets the backoff wait.</summary>
        public Func<TimeSpan, CancellationToken, Task> Delay { get; init; }

        /// <summary>Gets the check that throws when the client is disposed.</summary>
        public Action ThrowIfDisposed { get; init; }

        /// <summary>
        /// Writes a request to the open call. False when no call is open or the write failed; the failure of the
        /// call itself surfaces on the reading side.
        /// </summary>
        public async Task<bool> TryWriteAsync(TRequest request, CancellationToken cancellationToken)
        {
            await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var call = Volatile.Read(ref _call);
                if (call == null)
                {
                    return false;
                }

                await call.RequestStream.WriteAsync(request).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex) when (ex is RpcException || ex is InvalidOperationException || ex is IOException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return false;
            }
            finally
            {
                _writeGate.Release();
            }
        }

        /// <summary>
        /// Reads the responses of as many calls as it takes. A top-up is sent only when the consumer asks for the
        /// response after the one that used up the credit, so a slow consumer holds the server back.
        /// </summary>
        /// <exception cref="PubSubException">The call failed and cannot be resumed.</exception>
        public async IAsyncEnumerable<TResponse> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var batchSize = Math.Clamp(BatchSize, 1, MaxRequested);
            var delay = InitialDelay;
            var refreshes = 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfDisposed();
                var credentials = await Credentials.GetAsync(cancellationToken).ConfigureAwait(false);
                var first = await CreateFirstRequest(batchSize, cancellationToken).ConfigureAwait(false);
                RpcException failure = null;

                using (var call = Open(credentials.CreateMetadata(), cancellationToken))
                {
                    Volatile.Write(ref _call, call);
                    try
                    {
                        var outstanding = batchSize;
                        await TryWriteAsync(first, cancellationToken).ConfigureAwait(false);

                        while (true)
                        {
                            bool moved;
                            try
                            {
                                moved = await call.ResponseStream.MoveNext(cancellationToken).ConfigureAwait(false);
                            }
                            catch (Exception ex) when (cancellationToken.IsCancellationRequested)
                            {
                                throw new OperationCanceledException("The subscription was canceled.", ex, cancellationToken);
                            }
                            catch (RpcException ex)
                            {
                                failure = ex;
                                break;
                            }

                            if (!moved)
                            {
                                break;
                            }

                            var response = call.ResponseStream.Current;
                            var events = EventCount(response);
                            refreshes = 0;
                            if (events > 0)
                            {
                                delay = InitialDelay;
                            }

                            yield return response;

                            outstanding -= events;
                            if (outstanding <= 0 || PendingRequested(response) <= 0)
                            {
                                outstanding = batchSize;
                                if (CreateTopUpRequest(batchSize) is { } topUp)
                                {
                                    await TryWriteAsync(topUp, cancellationToken).ConfigureAwait(false);
                                }
                            }
                        }
                    }
                    finally
                    {
                        Volatile.Write(ref _call, null);
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                ThrowIfDisposed();

                if (failure == null)
                {
                    if (!ReopenOnCompletion)
                    {
                        yield break;
                    }
                }
                else if (failure.StatusCode == StatusCode.Unauthenticated && refreshes < MaxAuthRefreshAttempts)
                {
                    refreshes++;
                    await Credentials.RefreshAsync(credentials, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                else if (TryRecover?.Invoke(failure) == true)
                {
                    continue;
                }
                else if (failure.StatusCode != StatusCode.Unavailable
                    && failure.StatusCode != StatusCode.Internal
                    && failure.StatusCode != StatusCode.DeadlineExceeded)
                {
                    throw PubSubClient.ToPubSubException(failure);
                }

                await Delay(delay, cancellationToken).ConfigureAwait(false);
                delay = delay + delay < MaxDelay ? delay + delay : MaxDelay;
            }
        }
    }
}
