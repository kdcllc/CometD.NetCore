using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;
using Proto = Eventbus.V1;

namespace CometD.NetCore.PubSub.Internal
{
    /// <summary>
    /// The state of one managed subscription enumeration. The stream is read on demand, by the enumerator or by a
    /// commit that awaits its response, so a commit completes while the consumer is still handling an event.
    /// It starts no background task.
    /// </summary>
    [Experimental("COMETDPUBSUB001")]
    internal sealed class ManagedSession : IAsyncDisposable
    {
        private readonly object _gate = new object();
        private readonly Queue<(Proto.ConsumerEvent Event, int Call)> _events = new Queue<(Proto.ConsumerEvent, int)>();
        private readonly Dictionary<string, TaskCompletionSource> _commits = new Dictionary<string, TaskCompletionSource>();
        private readonly CancellationTokenSource _stop;

        // Not disposed: it never allocates a wait handle.
        private readonly SemaphoreSlim _writes = new SemaphoreSlim(1, 1);
        private ResumableStream<Proto.ManagedFetchRequest, Proto.ManagedFetchResponse> _stream;
        private IAsyncEnumerator<Proto.ManagedFetchResponse> _responses;
        private Task _reading = Task.CompletedTask;
        private ExceptionDispatchInfo _failure;
        private int _call;
        private int _heldCredit;
        private bool _ended;

        public ManagedSession(CancellationToken cancellationToken)
        {
            _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        }

        public void Start(ResumableStream<Proto.ManagedFetchRequest, Proto.ManagedFetchResponse> stream)
        {
            _stream = stream;
            _responses = stream.ReadAllAsync(_stop.Token).GetAsyncEnumerator(_stop.Token);
        }

        /// <summary>Marks the current call as over: its pending and later commits fail.</summary>
        public void EndCall()
        {
            List<TaskCompletionSource> abandoned;
            lock (_gate)
            {
                _call++;
                _heldCredit = 0;
                abandoned = new List<TaskCompletionSource>(_commits.Values);
                _commits.Clear();
            }

            foreach (var commit in abandoned)
            {
                commit.TrySetException(StreamEnded());
            }
        }

        /// <summary>
        /// Gets the top-up request to write now, or null while delivered events are not yet taken, so that commits
        /// reading ahead cannot grow the buffer. <see cref="NextAsync"/> sends a held top-up once it is empty.
        /// </summary>
        public Proto.ManagedFetchRequest TopUp(int count)
        {
            lock (_gate)
            {
                if (_events.Count > 0)
                {
                    _heldCredit = count;
                    return null;
                }
            }

            return new Proto.ManagedFetchRequest { NumRequested = count };
        }

        /// <summary>
        /// Gets the next event and the call that delivered it, or null when the server completed the stream.
        /// Throws the failure of the stream once the events read before it are taken.
        /// </summary>
        public async Task<(Proto.ConsumerEvent Event, int Call)?> NextAsync()
        {
            while (true)
            {
                int held;
                int heldCall;
                lock (_gate)
                {
                    if (_events.TryDequeue(out var next))
                    {
                        return next;
                    }

                    if (_ended)
                    {
                        _failure?.Throw();
                        return null;
                    }

                    held = _heldCredit;
                    heldCall = _call;
                    _heldCredit = 0;
                }

                if (held > 0)
                {
                    var topUp = new Proto.ManagedFetchRequest { NumRequested = held };
                    await TryWriteToCallAsync(topUp, heldCall, _stop.Token).ConfigureAwait(false);
                }

                await ReadAsync(untilQueued: true).ConfigureAwait(false);
            }
        }

        /// <summary>Sends a commit of a replay ID and waits for its response.</summary>
        /// <exception cref="InvalidOperationException">The stream that delivered the event has ended.</exception>
        /// <exception cref="PubSubException">The server rejected the commit.</exception>
        public async Task CommitAsync(ReadOnlyMemory<byte> replayId, int call, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = Guid.NewGuid().ToString();
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
            {
                if (_ended || call != _call)
                {
                    throw StreamEnded();
                }

                _commits.Add(id, completion);
            }

            try
            {
                var request = new Proto.ManagedFetchRequest
                {
                    CommitReplayIdRequest = new Proto.CommitReplayRequest
                    {
                        CommitRequestId = id,
                        ReplayId = Google.Protobuf.ByteString.CopyFrom(replayId.Span),
                    },
                };

                // A failed write means the call is over; the reading side reports why.
                if (!await TryWriteToCallAsync(request, call, cancellationToken).ConfigureAwait(false))
                {
                    completion.TrySetException(StreamEnded());
                }

                while (!completion.Task.IsCompleted)
                {
                    await Task.WhenAny(ReadAsync(), completion.Task).WaitAsync(cancellationToken).ConfigureAwait(false);
                }

                await completion.Task.ConfigureAwait(false);
            }
            finally
            {
                lock (_gate)
                {
                    _commits.Remove(id);
                }
            }
        }

        public async ValueTask DisposeAsync()
        {
            Task reading;
            lock (_gate)
            {
                _ended = true;
                reading = _reading;
            }

            await _stop.CancelAsync().ConfigureAwait(false);
            await reading.ConfigureAwait(false);
            EndCall();
            if (_responses != null)
            {
                await _responses.DisposeAsync().ConfigureAwait(false);
            }

            _stop.Dispose();
        }

        private static InvalidOperationException StreamEnded() =>
            new InvalidOperationException("The stream that delivered this event has ended; its replay ID cannot be committed.");

        // Skips the write when the call it was meant for is over. Writes queue here rather than in the stream, so the
        // check runs just before the write. EndCall precedes every new call and takes the same lock.
        private async Task<bool> TryWriteToCallAsync(Proto.ManagedFetchRequest request, int call, CancellationToken cancellationToken)
        {
            await _writes.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                Task<bool> write;
                lock (_gate)
                {
                    write = call == _call ? _stream.TryWriteAsync(request, cancellationToken) : Task.FromResult(false);
                }

                return await write.ConfigureAwait(false);
            }
            finally
            {
                _writes.Release();
            }
        }

        // Returns the read in flight, or starts one; only one runs at a time. With untilQueued, returns at once
        // when events or held credit are waiting: a read started by a commit may have queued events since the caller
        // looked, and the read after it waits on the server for credit that only the enumerator sends.
        private Task ReadAsync(bool untilQueued = false)
        {
            TaskCompletionSource done;
            lock (_gate)
            {
                if (untilQueued && (_events.Count > 0 || _heldCredit > 0))
                {
                    return Task.CompletedTask;
                }

                if (_ended || !_reading.IsCompleted)
                {
                    return _reading;
                }

                done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _reading = done.Task;
            }

            _ = ReadOneAsync(done);
            return done.Task;
        }

        // Never faults: a failure is kept for the enumerator.
        private async Task ReadOneAsync(TaskCompletionSource done)
        {
            try
            {
                if (await _responses.MoveNextAsync().ConfigureAwait(false))
                {
                    Accept(_responses.Current);
                }
                else
                {
                    End(null);
                }
            }
            catch (Exception ex)
            {
                End(ExceptionDispatchInfo.Capture(ex));
            }
            finally
            {
                done.SetResult();
            }
        }

        private void Accept(Proto.ManagedFetchResponse response)
        {
            var ack = response.CommitResponse;
            TaskCompletionSource commit = null;
            lock (_gate)
            {
                foreach (var consumerEvent in response.Events)
                {
                    _events.Enqueue((consumerEvent, _call));
                }

                if (ack != null)
                {
                    _commits.Remove(ack.CommitRequestId, out commit);
                }
            }

            if (ack?.Error != null)
            {
                commit?.TrySetException(new PubSubException(
                    "The replay ID commit failed.",
                    (int)StatusCode.Unknown,
                    ack.Error.Msg));
            }
            else
            {
                commit?.TrySetResult();
            }
        }

        private void End(ExceptionDispatchInfo failure)
        {
            lock (_gate)
            {
                _failure = failure;
                _ended = true;
            }

            EndCall();
        }
    }
}
