using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Google.Protobuf;
using Grpc.Core;
using Proto = Eventbus.V1;

namespace CometD.NetCore.PubSub.Tests.Fakes
{
    internal sealed class FakePubSubService : Proto.PubSub.PubSubBase
    {
        private readonly FakePubSubServer _server;

        public FakePubSubService(FakePubSubServer server)
        {
            _server = server;
        }

        public override Task<Proto.TopicInfo> GetTopic(Proto.TopicRequest request, ServerCallContext context)
        {
            ThrowIfFailed(_server.Begin(FakeRpc.GetTopic, context));
            if (_server.GetTopicHandler != null)
            {
                return _server.GetTopicHandler(request, context);
            }

            return _server.Topics.TryGetValue(request.TopicName, out var topic)
                ? Task.FromResult(topic)
                : throw new RpcException(new Status(StatusCode.NotFound, "unknown topic"));
        }

        public override Task<Proto.SchemaInfo> GetSchema(Proto.SchemaRequest request, ServerCallContext context)
        {
            ThrowIfFailed(_server.Begin(FakeRpc.GetSchema, context));
            if (_server.GetSchemaHandler != null)
            {
                return _server.GetSchemaHandler(request, context);
            }

            return _server.Schemas.TryGetValue(request.SchemaId, out var json)
                ? Task.FromResult(new Proto.SchemaInfo { SchemaId = request.SchemaId, SchemaJson = json })
                : throw new RpcException(new Status(StatusCode.NotFound, "unknown schema"));
        }

        public override Task<Proto.PublishResponse> Publish(Proto.PublishRequest request, ServerCallContext context)
        {
            var failure = _server.Begin(FakeRpc.Publish, context);
            _server.Record(request);
            ThrowIfFailed(failure);
            if (_server.PublishHandler != null)
            {
                return _server.PublishHandler(request, context);
            }

            if (_server.PublishResponses.TryDequeue(out var scripted))
            {
                return Task.FromResult(scripted);
            }

            var response = new Proto.PublishResponse();
            response.Results.AddRange(request.Events.Select(e => new Proto.PublishResult
            {
                CorrelationKey = e.Id,
                ReplayId = ByteString.CopyFrom(BitConverter.GetBytes(_server.NextReplayId())),
            }));
            return Task.FromResult(response);
        }

        public override async Task Subscribe(
            IAsyncStreamReader<Proto.FetchRequest> requestStream,
            IServerStreamWriter<Proto.FetchResponse> responseStream,
            ServerCallContext context)
        {
            var failure = _server.Begin(FakeRpc.Subscribe, context);
            var reader = new RecordingReader<Proto.FetchRequest>(requestStream, _server);
            if (failure == null && _server.SubscribeHandler != null)
            {
                await _server.SubscribeHandler(reader, responseStream, context);
                return;
            }

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken, _server.Shutdown);
            if (!await reader.MoveNext(stop.Token))
            {
                return;
            }

            ThrowIfFailed(failure);
            var script = _server.Topic(reader.Current.TopicName);
            var credit = reader.Current.NumRequested;
            await using var pump = new RequestPump<Proto.FetchRequest>(reader, script, r => Interlocked.Add(ref credit, r.NumRequested), stop.Token);
            var done = pump.Completion;

            while (true)
            {
                var changed = script.Changed;
                var clientDone = done.IsCompleted;
                var step = script.Take(Volatile.Read(ref credit));
                if (step == null)
                {
                    if (clientDone)
                    {
                        return;
                    }

                    await Task.WhenAny(changed, done).WaitAsync(stop.Token);
                    continue;
                }

                if (step.IsCompletion)
                {
                    return;
                }

                ThrowIfFailed(step.Error);
                var response = new Proto.FetchResponse();
                if (step.Batch != null)
                {
                    response.Events.AddRange(step.Batch);
                    response.LatestReplayId = step.Batch[^1].ReplayId;
                    response.PendingNumRequested = Interlocked.Add(ref credit, -step.Batch.Count);
                }
                else
                {
                    response.LatestReplayId = ByteString.CopyFrom(step.KeepAlive);
                    response.PendingNumRequested = Volatile.Read(ref credit);
                }

                await responseStream.WriteAsync(response, stop.Token);
            }
        }

        public override async Task ManagedSubscribe(
            IAsyncStreamReader<Proto.ManagedFetchRequest> requestStream,
            IServerStreamWriter<Proto.ManagedFetchResponse> responseStream,
            ServerCallContext context)
        {
            var failure = _server.Begin(FakeRpc.ManagedSubscribe, context);
            var reader = new RecordingReader<Proto.ManagedFetchRequest>(requestStream, _server);
            if (failure == null && _server.ManagedSubscribeHandler != null)
            {
                await _server.ManagedSubscribeHandler(reader, responseStream, context);
                return;
            }

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken, _server.Shutdown);
            if (!await reader.MoveNext(stop.Token))
            {
                return;
            }

            ThrowIfFailed(failure);
            var first = reader.Current;
            var script = _server.Managed(first.SubscriptionId.Length > 0 ? first.SubscriptionId : first.DeveloperName);
            var commits = new ConcurrentQueue<Proto.CommitReplayRequest>();
            var credit = 0;

            void Accept(Proto.ManagedFetchRequest request)
            {
                Interlocked.Add(ref credit, request.NumRequested);
                if (request.CommitReplayIdRequest != null)
                {
                    commits.Enqueue(request.CommitReplayIdRequest);
                }
            }

            Accept(first);
            await using var pump = new RequestPump<Proto.ManagedFetchRequest>(reader, script, Accept, stop.Token);
            var done = pump.Completion;

            while (true)
            {
                var changed = script.Changed;
                var clientDone = done.IsCompleted;
                while (commits.TryDequeue(out var commit))
                {
                    var ack = new Proto.CommitReplayResponse
                    {
                        CommitRequestId = commit.CommitRequestId,
                        ReplayId = commit.ReplayId,
                        ProcessTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    };
                    if (_server.CommitError != null)
                    {
                        ack.Error = new Proto.Error { Code = Proto.ErrorCode.Commit, Msg = _server.CommitError };
                    }

                    await responseStream.WriteAsync(
                        new Proto.ManagedFetchResponse { CommitResponse = ack, PendingNumRequested = Volatile.Read(ref credit) },
                        stop.Token);
                }

                var step = script.Take(Volatile.Read(ref credit));
                if (step == null)
                {
                    if (clientDone)
                    {
                        return;
                    }

                    await Task.WhenAny(changed, done).WaitAsync(stop.Token);
                    continue;
                }

                if (step.IsCompletion)
                {
                    return;
                }

                ThrowIfFailed(step.Error);
                var response = new Proto.ManagedFetchResponse();
                if (step.Batch != null)
                {
                    response.Events.AddRange(step.Batch);
                    response.LatestReplayId = step.Batch[^1].ReplayId;
                    response.PendingNumRequested = Interlocked.Add(ref credit, -step.Batch.Count);
                }
                else
                {
                    response.LatestReplayId = ByteString.CopyFrom(step.KeepAlive);
                    response.PendingNumRequested = Volatile.Read(ref credit);
                }

                await responseStream.WriteAsync(response, stop.Token);
            }
        }

        private static void ThrowIfFailed(Status? status)
        {
            if (status != null)
            {
                throw new RpcException(status.Value);
            }
        }

        private sealed class RecordingReader<T> : IAsyncStreamReader<T>
        {
            private readonly IAsyncStreamReader<T> _inner;
            private readonly FakePubSubServer _server;

            public RecordingReader(IAsyncStreamReader<T> inner, FakePubSubServer server)
            {
                _inner = inner;
                _server = server;
            }

            public T Current => _inner.Current;

            public async Task<bool> MoveNext(CancellationToken cancellationToken)
            {
                var moved = await _inner.MoveNext(cancellationToken);
                if (moved)
                {
                    _server.Record(_inner.Current);
                }

                return moved;
            }
        }

        /// <summary>
        /// Reads the later requests of a stream. Disposing it stops the pending read, which TestServer
        /// requires before the call can end with a status.
        /// </summary>
        private sealed class RequestPump<T> : IAsyncDisposable
        {
            private readonly CancellationTokenSource _stop;

            public RequestPump(IAsyncStreamReader<T> reader, StreamScript script, Action<T> accept, CancellationToken cancellationToken)
            {
                _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                Completion = RunAsync(reader, script, accept, _stop.Token);
            }

            public Task Completion { get; }

            public async ValueTask DisposeAsync()
            {
                await _stop.CancelAsync();
                await Completion;
                _stop.Dispose();
            }

            private static async Task RunAsync(
                IAsyncStreamReader<T> reader,
                StreamScript script,
                Action<T> accept,
                CancellationToken cancellationToken)
            {
                try
                {
                    while (await reader.MoveNext(cancellationToken))
                    {
                        accept(reader.Current);
                        script.Signal();
                    }
                }
                catch (Exception) when (cancellationToken.IsCancellationRequested)
                {
                    // The call ended while waiting for the next request.
                }
            }
        }
    }
}
