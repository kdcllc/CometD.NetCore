using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CometD.NetCore.PubSub.Internal;
using CometD.NetCore.PubSub.Tests.Client;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CometD.NetCore.PubSub.Tests.Subscribe
{
    /// <summary>
    /// The flow control of the stream helper against an in-memory call, so that the order of writes and reads is exact.
    /// A request is the number of events asked for.
    /// </summary>
    public sealed class ResumableStreamTests
    {
        [Fact]
        public async Task A_Top_Up_Is_Written_Only_When_The_Consumer_Asks_For_More()
        {
            var call = new FakeCall((2, 1), (1, 0), (3, 3));
            var stream = Create(call, batchSize: 3);
            await using var responses = stream.ReadAllAsync(CancellationToken.None).GetAsyncEnumerator();

            Assert.True(await responses.MoveNextAsync());
            Assert.Equal(new[] { 3 }, call.Written);
            Assert.True(await responses.MoveNextAsync());

            // The second response used up the credit, but the consumer still holds it.
            Assert.Equal(new[] { 3 }, call.Written);
            Assert.True(await responses.MoveNextAsync());
            Assert.Equal(new[] { 3, 3 }, call.Written);
            Assert.False(await responses.MoveNextAsync());
        }

        [Fact]
        public async Task A_Zero_Pending_Count_Tops_Up_Before_The_Requested_Amount_Arrived()
        {
            var call = new FakeCall((1, 0));

            await DrainAsync(Create(call, batchSize: 5));

            Assert.Equal(new[] { 5, 5 }, call.Written);
        }

        [Fact]
        public async Task The_Requested_Amount_Of_Events_Tops_Up_Even_With_A_Pending_Count()
        {
            var call = new FakeCall((2, 9), (3, 9));

            await DrainAsync(Create(call, batchSize: 5));

            Assert.Equal(new[] { 5, 5 }, call.Written);
        }

        [Fact]
        public async Task No_Request_Asks_For_More_Than_100()
        {
            var call = new FakeCall((100, 0));

            await DrainAsync(Create(call, batchSize: 500));

            Assert.Equal(new[] { 100, 100 }, call.Written);
        }

        [Fact]
        public async Task A_Completion_Ends_The_Stream_When_Re_Opening_Is_Off()
        {
            var call = new FakeCall((1, 4));
            var stream = Create(call, batchSize: 5);

            await DrainAsync(stream);

            Assert.Equal(1, call.Opened);
            Assert.False(await stream.TryWriteAsync(1, CancellationToken.None));
        }

        private static ResumableStream<int, (int Events, int Pending)> Create(FakeCall call, int batchSize)
        {
            return new ResumableStream<int, (int Events, int Pending)>
            {
                Open = (_, _) => call.Start(),
                CreateFirstRequest = (count, _) => new ValueTask<int>(count),
                CreateTopUpRequest = count => count,
                EventCount = response => response.Events,
                PendingRequested = response => response.Pending,
                BatchSize = batchSize,
                ReopenOnCompletion = false,
                Credentials = new AuthCredentialCache(new FakeAuthProvider(), NullLogger.Instance),
                Delay = (_, _) => Task.CompletedTask,
                ThrowIfDisposed = () => { },
            };
        }

        private static async Task DrainAsync(ResumableStream<int, (int Events, int Pending)> stream)
        {
            await foreach (var response in stream.ReadAllAsync(CancellationToken.None))
            {
                Assert.True(response.Events > 0);
            }
        }

        private sealed class FakeCall : IClientStreamWriter<int>, IAsyncStreamReader<(int Events, int Pending)>
        {
            private readonly Queue<(int Events, int Pending)> _responses;

            public FakeCall(params (int Events, int Pending)[] responses)
            {
                _responses = new Queue<(int Events, int Pending)>(responses);
            }

            public List<int> Written { get; } = new List<int>();

            public int Opened { get; private set; }

            public (int Events, int Pending) Current { get; private set; }

            public WriteOptions WriteOptions { get; set; }

            public AsyncDuplexStreamingCall<int, (int Events, int Pending)> Start()
            {
                Opened++;

                // A stream that wrongly re-opens fails here instead of spinning.
                Assert.Equal(1, Opened);
                return new AsyncDuplexStreamingCall<int, (int Events, int Pending)>(
                    this,
                    this,
                    Task.FromResult(new Metadata()),
                    () => Status.DefaultSuccess,
                    () => new Metadata(),
                    () => { });
            }

            public Task WriteAsync(int message)
            {
                Written.Add(message);
                return Task.CompletedTask;
            }

            public Task CompleteAsync() => Task.CompletedTask;

            public Task<bool> MoveNext(CancellationToken cancellationToken)
            {
                var moved = _responses.TryDequeue(out var next);
                Current = next;
                return Task.FromResult(moved);
            }
        }
    }
}
