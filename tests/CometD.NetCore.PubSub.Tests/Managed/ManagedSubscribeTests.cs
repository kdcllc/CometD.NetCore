using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CometD.NetCore.PubSub.Internal;
using CometD.NetCore.PubSub.Tests.Client;
using CometD.NetCore.PubSub.Tests.Fakes;
using Grpc.Core;
using Xunit;

namespace CometD.NetCore.PubSub.Tests.Managed
{
    public sealed class ManagedSubscribeTests : IAsyncLifetime
    {
        private const string Name = "My_Subscription";
        private const string SchemaId = "schema-1";
        private const string Schema = @"{""type"":""record"",""name"":""Test__e"",""fields"":[{""name"":""n"",""type"":""int""}]}";

        private readonly CancellationTokenSource _timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        private readonly AvroCodec _codec = new AvroCodec();
        private FakePubSubServer _server;

        private CancellationToken Token => _timeout.Token;

        private StreamScript Script => _server.Managed(Name);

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
        public void The_Client_Implements_The_Interface()
        {
            Assert.True(typeof(IPubSubClient).IsAssignableFrom(typeof(PubSubClient)));
        }

        [Theory]
        [InlineData("18xak000000XZyH", true)]
        [InlineData("18xak000000XZyHAAW", true)]
        [InlineData("MyManagedSubscr", false)]
        [InlineData("18xak000000XZy", false)]
        [InlineData("18xak000000XZyHA", false)]
        [InlineData("18xak_00000XZyH", false)]
        [InlineData(Name, false)]
        public async Task A_Salesforce_Id_Is_Sent_As_Id_And_Anything_Else_As_Developer_Name(string subscription, bool isId)
        {
            Add(_server.Managed(subscription), 1);
            await using var client = CreateClient();
            await using var events = Subscribe(client, subscription);

            Assert.Equal(1, (await NextAsync(events)).Fields["n"]);

            var request = Assert.Single(_server.ManagedFetchRequests);
            Assert.Equal(isId ? subscription : string.Empty, request.SubscriptionId);
            Assert.Equal(isId ? string.Empty : subscription, request.DeveloperName);
            Assert.Equal(100, request.NumRequested);
        }

        [Fact]
        public async Task Flow_Control_Requests_A_Batch_At_A_Time()
        {
            for (var i = 1; i <= 250; i++)
            {
                Add(Script, i);
            }

            await using var client = CreateClient();
            await using var events = Subscribe(client);

            for (var i = 1; i <= 250; i++)
            {
                Assert.Equal(i, (await NextAsync(events)).Fields["n"]);
            }

            Script.Fail(StatusCode.PermissionDenied, "end");
            await Assert.ThrowsAsync<PubSubException>(() => events.MoveNextAsync().AsTask());

            Assert.Equal(new[] { 100, 100, 100 }, _server.ManagedFetchRequests.Select(r => r.NumRequested));
        }

        [Fact]
        public async Task A_Commit_Completes_While_The_Consumer_Handles_The_Event()
        {
            Add(Script, 1);
            Add(Script, 2);
            await using var client = CreateClient();
            client.Options.BatchSize = 5;
            await using var events = Subscribe(client);

            var first = await NextAsync(events);
            await first.CommitAsync(Token);

            var requests = _server.ManagedFetchRequests;
            Assert.Equal(2, requests.Count);
            var commit = requests[1].CommitReplayIdRequest;
            Assert.True(Guid.TryParse(commit.CommitRequestId, out _));
            Assert.Equal(first.ReplayId.ToArray(), commit.ReplayId.ToByteArray());
            Assert.Equal(0, requests[1].NumRequested);

            var second = await NextAsync(events);
            await second.CommitAsync(Token);

            // The commit responses caused no top-up.
            requests = _server.ManagedFetchRequests;
            Assert.Equal(new[] { 5, 0, 0 }, requests.Select(r => r.NumRequested));
            Assert.NotEqual(commit.CommitRequestId, requests[2].CommitReplayIdRequest.CommitRequestId);
        }

        [Fact]
        public async Task A_Commit_Completes_While_The_Enumerator_Is_Reading()
        {
            Add(Script, 1);
            await using var client = CreateClient();
            await using var events = Subscribe(client);
            var first = await NextAsync(events);

            var next = events.MoveNextAsync().AsTask();
            await first.CommitAsync(Token);

            Assert.False(next.IsCompleted);
            Add(Script, 2);
            Assert.True(await next);
            Assert.Equal(2, events.Current.Fields["n"]);
        }

        [Fact]
        public async Task Commits_Over_A_Backlog_Hold_The_Top_Up_Until_The_Buffer_Is_Drained()
        {
            const int total = 1100;
            for (var i = 1; i <= total; i++)
            {
                Add(Script, i);
            }

            await using var client = CreateClient();
            await using var events = Subscribe(client);

            for (var i = 1; i <= 50; i++)
            {
                var next = await NextAsync(events);
                Assert.Equal(i, next.Fields["n"]);
                await next.CommitAsync(Token);
            }

            var requested = _server.ManagedFetchRequests.Sum(r => r.NumRequested);
            Assert.InRange(requested, 100, 200);

            for (var i = 51; i <= total; i++)
            {
                Assert.Equal(i, (await NextAsync(events)).Fields["n"]);
            }
        }

        [Fact]
        public async Task A_Rejected_Commit_Faults_With_The_Server_Error()
        {
            _server.CommitError = "not committed";
            Add(Script, 1);
            await using var client = CreateClient();
            await using var events = Subscribe(client);
            var first = await NextAsync(events);

            var failure = await Assert.ThrowsAsync<PubSubException>(() => first.CommitAsync(Token));

            Assert.Equal("not committed", failure.Detail);
        }

        [Fact]
        public async Task A_Normal_Completion_Ends_Without_A_Re_Open_And_Later_Commits_Throw()
        {
            Add(Script, 1);
            Script.Complete();
            Add(Script, 2);
            await using var client = CreateClient();
            await using var events = Subscribe(client);
            var first = await NextAsync(events);

            Assert.False(await events.MoveNextAsync());

            Assert.Equal(1, _server.CallCount(FakeRpc.ManagedSubscribe));
            await Assert.ThrowsAsync<InvalidOperationException>(() => first.CommitAsync(Token));
        }

        [Fact]
        public async Task A_Commit_After_The_Enumeration_Was_Disposed_Throws()
        {
            Add(Script, 1);
            await using var client = CreateClient();
            ManagedPubSubEvent first;
            await using (var events = Subscribe(client))
            {
                first = await NextAsync(events);
            }

            await Assert.ThrowsAsync<InvalidOperationException>(() => first.CommitAsync(Token));
        }

        [Fact]
        public async Task A_Commit_Of_An_Event_From_A_Re_Opened_Stream_Throws()
        {
            Add(Script, 1);
            Script.Fail(StatusCode.Unavailable, "restart");
            Add(Script, 2);
            await using var client = CreateClient();
            await using var events = Subscribe(client);

            var first = await NextAsync(events);
            var second = await NextAsync(events);

            Assert.Equal(2, _server.CallCount(FakeRpc.ManagedSubscribe));
            await Assert.ThrowsAsync<InvalidOperationException>(() => first.CommitAsync(Token));
            await second.CommitAsync(Token);
        }

        [Fact]
        public async Task A_Pending_Commit_Fails_When_The_Server_Completes_Without_A_Response()
        {
            _server.ManagedSubscribeHandler = async (requests, responses, context) =>
            {
                Assert.True(await requests.MoveNext(context.CancellationToken));
                var response = new Eventbus.V1.ManagedFetchResponse { PendingNumRequested = 99 };
                response.Events.Add(new Eventbus.V1.ConsumerEvent
                {
                    ReplayId = Google.Protobuf.ByteString.CopyFrom(1, 2),
                    Event = new Eventbus.V1.ProducerEvent
                    {
                        Id = "event-a",
                        SchemaId = SchemaId,
                        Payload = Google.Protobuf.ByteString.CopyFrom(Payload(1)),
                    },
                });
                await responses.WriteAsync(response);
                Assert.True(await requests.MoveNext(context.CancellationToken));
            };
            await using var client = CreateClient();
            await using var events = Subscribe(client);
            var first = await NextAsync(events);

            await Assert.ThrowsAsync<InvalidOperationException>(() => first.CommitAsync(Token));

            Assert.False(await events.MoveNextAsync());
        }

        [Fact]
        public async Task An_Event_That_Cannot_Be_Decoded_Ends_The_Stream_Without_A_Re_Open()
        {
            Script.Event(new byte[] { 0xff }, new byte[] { 1 }, SchemaId, "poison");
            await using var client = CreateClient();
            await using var events = Subscribe(client);

            var failure = await Assert.ThrowsAsync<PubSubException>(() => events.MoveNextAsync().AsTask());

            Assert.Equal((int)StatusCode.Internal, failure.StatusCode);
            Assert.Contains("poison", failure.Message);
            Assert.Contains(Name, failure.Message);
            Assert.NotNull(failure.InnerException);
            Assert.Equal(1, _server.CallCount(FakeRpc.ManagedSubscribe));
            Assert.DoesNotContain(_server.ManagedFetchRequests, r => r.CommitReplayIdRequest != null);
        }

        [Fact]
        public async Task Canceling_Ends_The_Enumeration()
        {
            await using var client = CreateClient();
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
            await using var events = client.ManagedSubscribeAsync(Name, cancel.Token).GetAsyncEnumerator();
            var next = events.MoveNextAsync().AsTask();

            cancel.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.WaitAsync(TimeSpan.FromSeconds(10)));
        }

        [Fact]
        public async Task Commits_Reading_Ahead_Do_Not_Stall_The_Enumerator()
        {
            // A commit's read can queue a batch while the enumerator writes held credit; the read after it then
            // holds the next top-up and waits on the server. The enumerator must take the queued batch, not wait.
            await using var client = CreateClient();
            client.Options.BatchSize = 7;
            for (var round = 0; round < 20; round++)
            {
                var subscription = $"Round_{round}";
                for (var i = 1; i <= 70; i++)
                {
                    Add(_server.Managed(subscription), i);
                }

                using var cts = CancellationTokenSource.CreateLinkedTokenSource(Token);
                var events = client.ManagedSubscribeAsync(subscription, cts.Token).GetAsyncEnumerator(cts.Token);
                var commits = new List<Task>();
                try
                {
                    for (var i = 1; i <= 70; i++)
                    {
                        var move = events.MoveNextAsync().AsTask();
                        if (await Task.WhenAny(move, Task.Delay(TimeSpan.FromSeconds(2), Token)) != move)
                        {
                            await cts.CancelAsync();
                            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => move);
                            Assert.Fail($"The enumerator stalled before event {i} of round {round}.");
                        }

                        Assert.True(await move);
                        var e = events.Current;
                        Assert.Equal(i, (int)e.Fields["n"]);
                        commits.Add(Task.Run(() => e.CommitAsync(Token)));
                        commits.Add(Task.Run(() => e.CommitAsync(Token)));
                    }

                    await Task.WhenAll(commits).WaitAsync(TimeSpan.FromSeconds(2));
                }
                finally
                {
                    await events.DisposeAsync();
                }
            }
        }

        private static byte[] Payload(AvroCodec codec, int n) =>
            codec.Encode(SchemaId, Schema, new Dictionary<string, object> { ["n"] = n });

        private byte[] Payload(int n) => Payload(_codec, n);

        private void Add(StreamScript script, int n) =>
            script.Event(Payload(n), Encoding.ASCII.GetBytes($"replay-{n}"), SchemaId);

        private PubSubClient CreateClient() =>
            new PubSubClient(
                new PubSubClientOptions { Endpoint = _server.Endpoint, HttpHandler = _server.HttpHandler },
                new FakeAuthProvider())
            {
                BackoffDelay = (_, _) => Task.CompletedTask,
            };

        private IAsyncEnumerator<ManagedPubSubEvent> Subscribe(PubSubClient client, string subscription = Name) =>
            client.ManagedSubscribeAsync(subscription, Token).GetAsyncEnumerator(Token);

        private static async Task<ManagedPubSubEvent> NextAsync(IAsyncEnumerator<ManagedPubSubEvent> events)
        {
            Assert.True(await events.MoveNextAsync());
            return events.Current;
        }
    }
}
