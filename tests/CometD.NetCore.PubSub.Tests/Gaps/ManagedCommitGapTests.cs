using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CometD.NetCore.PubSub.Internal;
using CometD.NetCore.PubSub.Tests.Client;
using CometD.NetCore.PubSub.Tests.Fakes;
using Google.Protobuf;
using Grpc.Core;
using Xunit;
using Proto = Eventbus.V1;

namespace CometD.NetCore.PubSub.Tests.Gaps
{
    public sealed class ManagedCommitGapTests : IAsyncLifetime
    {
        private const string SchemaId = "schema-1";
        private const string Schema = @"{""type"":""record"",""name"":""Test__e"",""fields"":[{""name"":""n"",""type"":""int""}]}";

        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(4);

        private readonly CancellationTokenSource _timeout = new CancellationTokenSource(Limit);
        private readonly AvroCodec _codec = new AvroCodec();
        private FakePubSubServer _server;

        private CancellationToken Token => _timeout.Token;

        public async Task InitializeAsync()
        {
            _server = await FakePubSubServer.StartAsync();
            _server.Schemas[SchemaId] = Schema;
        }

        public async Task DisposeAsync()
        {
            await _server.DisposeAsync();
            _timeout.Dispose();
        }

        [Fact]
        public async Task Two_Simultaneous_Commits_Both_Complete()
        {
            var script = _server.Managed("sub");
            script.Event(Payload(1), new byte[] { 1 }, SchemaId);
            script.Event(Payload(2), new byte[] { 2 }, SchemaId);
            await using var client = CreateClient();
            await using var events = client.ManagedSubscribeAsync("sub", Token).GetAsyncEnumerator(Token);
            Assert.True(await events.MoveNextAsync());
            var first = events.Current;
            Assert.True(await events.MoveNextAsync());
            var second = events.Current;

            await Task.WhenAll(first.CommitAsync(Token), second.CommitAsync(Token)).WaitAsync(Limit);

            var commits = _server.ManagedFetchRequests
                .Select(r => r.CommitReplayIdRequest)
                .Where(c => c != null)
                .ToList();
            Assert.Equal(2, commits.Select(c => c.CommitRequestId).Distinct().Count());
            Assert.Equal(new byte[] { 1, 2 }, commits.Select(c => c.ReplayId[0]).OrderBy(b => b));
        }

        [Fact]
        public async Task A_Canceled_Commit_Throws_And_The_Stream_Continues()
        {
            var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _server.ManagedSubscribeHandler = async (requests, responses, context) =>
            {
                Assert.True(await requests.MoveNext(context.CancellationToken));
                await responses.WriteAsync(Response(1));
                Assert.True(await requests.MoveNext(context.CancellationToken));
                received.SetResult(requests.Current.CommitReplayIdRequest.CommitRequestId);
                await resume.Task.WaitAsync(context.CancellationToken);

                // The late response of the canceled commit, then the next event.
                await responses.WriteAsync(new Proto.ManagedFetchResponse
                {
                    CommitResponse = new Proto.CommitReplayResponse { CommitRequestId = await received.Task },
                    PendingNumRequested = 99,
                });
                await responses.WriteAsync(Response(2));
            };
            await using var client = CreateClient();
            await using var events = client.ManagedSubscribeAsync("sub", Token).GetAsyncEnumerator(Token);
            Assert.True(await events.MoveNextAsync());
            using var cancel = new CancellationTokenSource();
            var commit = events.Current.CommitAsync(cancel.Token);
            await received.Task.WaitAsync(Limit);

            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => commit.WaitAsync(Limit));
            resume.SetResult();

            Assert.True(await events.MoveNextAsync());
            Assert.Equal(2, events.Current.Fields["n"]);
            Assert.Equal(1, _server.CallCount(FakeRpc.ManagedSubscribe));
        }

        [Fact]
        public async Task A_Commit_With_A_Canceled_Token_Sends_Nothing()
        {
            _server.Managed("sub").Event(Payload(1), new byte[] { 1 }, SchemaId);
            await using var client = CreateClient();
            await using var events = client.ManagedSubscribeAsync("sub", Token).GetAsyncEnumerator(Token);
            Assert.True(await events.MoveNextAsync());

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => events.Current.CommitAsync(new CancellationToken(true)));

            Assert.DoesNotContain(_server.ManagedFetchRequests, r => r.CommitReplayIdRequest != null);
        }

        [Fact]
        public async Task A_Commit_Pending_During_Dispose_Fails_Without_Hanging()
        {
            var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _server.ManagedSubscribeHandler = async (requests, responses, context) =>
            {
                Assert.True(await requests.MoveNext(context.CancellationToken));
                await responses.WriteAsync(Response(1));
                Assert.True(await requests.MoveNext(context.CancellationToken));
                received.SetResult();

                // Never answers; ends when the client cancels the call.
                try
                {
                    await requests.MoveNext(context.CancellationToken);
                }
                catch (Exception ex) when (ex is OperationCanceledException || ex is System.IO.IOException)
                {
                }
            };
            await using var client = CreateClient();
            var events = client.ManagedSubscribeAsync("sub", Token).GetAsyncEnumerator(Token);
            Assert.True(await events.MoveNextAsync());
            var commit = events.Current.CommitAsync(CancellationToken.None);
            await received.Task.WaitAsync(Limit);
            Assert.False(commit.IsCompleted);

            await events.DisposeAsync().AsTask().WaitAsync(Limit);

            await Assert.ThrowsAsync<InvalidOperationException>(() => commit.WaitAsync(Limit));
        }

        [Fact]
        public async Task A_Commit_That_Cannot_Be_Written_Throws()
        {
            await using var session = new ManagedSession(Token);

            // The stream is never read, so it has no call to write to.
            session.Start(new ResumableStream<Proto.ManagedFetchRequest, Proto.ManagedFetchResponse>());

            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => session.CommitAsync(new byte[] { 1 }, 0, Token).WaitAsync(Limit));

            Assert.Contains("has ended", error.Message);
        }

        private Proto.ManagedFetchResponse Response(int n)
        {
            var response = new Proto.ManagedFetchResponse { PendingNumRequested = 99 };
            response.Events.Add(new Proto.ConsumerEvent
            {
                ReplayId = ByteString.CopyFrom((byte)n),
                Event = new Proto.ProducerEvent
                {
                    Id = $"event-{n}",
                    SchemaId = SchemaId,
                    Payload = ByteString.CopyFrom(Payload(n)),
                },
            });
            return response;
        }

        private byte[] Payload(int n) =>
            _codec.Encode(SchemaId, Schema, new Dictionary<string, object> { ["n"] = n });

        private PubSubClient CreateClient() =>
            new PubSubClient(
                new PubSubClientOptions { Endpoint = _server.Endpoint, HttpHandler = _server.HttpHandler },
                new FakeAuthProvider())
            {
                BackoffDelay = (_, _) => Task.CompletedTask,
            };
    }
}
