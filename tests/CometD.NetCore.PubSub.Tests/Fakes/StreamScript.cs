using System.Collections.Generic;
using System.Threading.Tasks;
using Grpc.Core;
using Proto = Eventbus.V1;

namespace CometD.NetCore.PubSub.Tests.Fakes
{
    /// <summary>
    /// The ordered steps one topic (or managed subscription) still has to play on a stream.
    /// A step is removed once sent, so a re-opened stream continues with the next one.
    /// Events wait for credit; keepalives, completion and errors do not.
    /// </summary>
    internal sealed class StreamScript
    {
        private readonly object _gate = new object();
        private readonly Queue<Step> _steps = new Queue<Step>();
        private TaskCompletionSource _changed = NewSignal();

        /// <summary>Gets a task that completes at the next change. Read it before looking for work.</summary>
        public Task Changed
        {
            get
            {
                lock (_gate)
                {
                    return _changed.Task;
                }
            }
        }

        public void Event(byte[] payload, byte[] replayId, string schemaId, string eventId = null)
        {
            Add(new Step
            {
                Event = new Proto.ConsumerEvent
                {
                    ReplayId = Google.Protobuf.ByteString.CopyFrom(replayId),
                    Event = new Proto.ProducerEvent
                    {
                        Id = eventId ?? System.Guid.NewGuid().ToString(),
                        SchemaId = schemaId,
                        Payload = Google.Protobuf.ByteString.CopyFrom(payload),
                    },
                },
            });
        }

        public void KeepAlive(byte[] latestReplayId) => Add(new Step { KeepAlive = latestReplayId });

        /// <summary>Closes the stream normally once the earlier steps were sent.</summary>
        public void Complete() => Add(new Step { IsCompletion = true });

        /// <summary>Fails the stream once the earlier steps were sent.</summary>
        public void Fail(StatusCode code, string detail) => Add(new Step { Error = new Status(code, detail) });

        public void Signal()
        {
            TaskCompletionSource previous;
            lock (_gate)
            {
                previous = _changed;
                _changed = NewSignal();
            }

            previous.TrySetResult();
        }

        /// <summary>Takes the next step; consecutive events come as one batch of at most <paramref name="credit"/>.</summary>
        public Step Take(int credit)
        {
            lock (_gate)
            {
                if (!_steps.TryPeek(out var next))
                {
                    return null;
                }

                if (next.Event == null)
                {
                    return _steps.Dequeue();
                }

                var batch = new Step { Batch = new List<Proto.ConsumerEvent>() };
                while (batch.Batch.Count < credit && _steps.TryPeek(out next) && next.Event != null)
                {
                    batch.Batch.Add(_steps.Dequeue().Event);
                }

                return batch.Batch.Count == 0 ? null : batch;
            }
        }

        private static TaskCompletionSource NewSignal()
        {
            return new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private void Add(Step step)
        {
            lock (_gate)
            {
                _steps.Enqueue(step);
            }

            Signal();
        }

        internal sealed class Step
        {
            public Proto.ConsumerEvent Event { get; set; }

            public List<Proto.ConsumerEvent> Batch { get; set; }

            public byte[] KeepAlive { get; set; }

            public bool IsCompletion { get; set; }

            public Status? Error { get; set; }
        }
    }
}
