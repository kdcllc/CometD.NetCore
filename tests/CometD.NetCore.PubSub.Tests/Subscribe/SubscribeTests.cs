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
using Proto = Eventbus.V1;

namespace CometD.NetCore.PubSub.Tests.Subscribe
{
    public sealed class SubscribeTests : IAsyncLifetime
    {
        private const string Topic = "/event/Test__e";
        private const string SchemaId = "schema-1";
        private const string Schema = @"{""type"":""record"",""name"":""Test__e"",""fields"":[{""name"":""n"",""type"":""int""}]}";
        private const string RejectedDetail = "replay id is invalid";

        private readonly CancellationTokenSource _timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        private readonly FakeAuthProvider _auth = new FakeAuthProvider();
        private readonly RecordingStore _store = new RecordingStore();
        private readonly List<int> _delays = new List<int>();
        private readonly AvroCodec _codec = new AvroCodec();
        private FakePubSubServer _server;

        private CancellationToken Token => _timeout.Token;

        private StreamScript Script => _server.Topic(Topic);

        public async Task InitializeAsync()
        {
            _server = await FakePubSubServer.StartAsync();
            _server.AddTopic(Topic, SchemaId, Schema);
        }

        public async Task DisposeAsync()
        {
            await _server.DisposeAsync();
            _timeout.Dispose();
        }

        [Fact]
        public async Task Flow_Control_Requests_A_Batch_At_A_Time()
        {
            for (var i = 1; i <= 250; i++)
            {
                Add(i);
            }

            await using var client = CreateClient();
            await using var events = Subscribe(client);

            for (var i = 1; i <= 250; i++)
            {
                Assert.Equal(i, await NextAsync(events));
            }

            // A keepalive after the last event: once it is stored, the client has handled the third batch.
            Script.KeepAlive(Id(999));
            Script.Fail(StatusCode.PermissionDenied, "end");
            await Assert.ThrowsAsync<PubSubException>(() => events.MoveNextAsync().AsTask());

            var requests = _server.FetchRequests;
            Assert.Equal(new[] { 100, 100, 100 }, requests.Select(r => r.NumRequested));
            Assert.All(requests, r => Assert.Equal(Topic, r.TopicName));
            Assert.Equal(1, _server.CallCount(FakeRpc.GetSchema));
        }

        [Theory]
        [InlineData(ReplayPreset.Latest)]
        [InlineData(ReplayPreset.Earliest)]
        [InlineData(ReplayPreset.Custom)]
        public async Task The_First_Request_Carries_The_Preset_And_Only_Custom_The_Replay_Id(ReplayPreset preset)
        {
            _store.Seed(Id(50));
            Add(1);
            await using var client = CreateClient();
            client.Options.BatchSize = 7;
            await using var events = Subscribe(client, preset, Id(5));

            await NextAsync(events);

            var request = Assert.Single(_server.FetchRequests);
            Assert.Equal(Topic, request.TopicName);
            Assert.Equal((int)preset, (int)request.ReplayPreset);
            Assert.Equal(preset == ReplayPreset.Custom ? Id(5) : Array.Empty<byte>(), request.ReplayId.ToByteArray());
            Assert.Equal(7, request.NumRequested);
        }

        [Fact]
        public async Task An_Event_Is_Decoded_And_Its_Replay_Id_Stored_Before_It_Is_Returned()
        {
            Add(41, eventId: "event-a");
            Add(42);
            await using var client = CreateClient();
            await using var events = Subscribe(client);

            Assert.True(await events.MoveNextAsync());

            Assert.Equal(Topic, events.Current.Topic);
            Assert.Equal("event-a", events.Current.EventId);
            Assert.Equal(SchemaId, events.Current.SchemaId);
            Assert.Equal(41, events.Current.Fields["n"]);
            Assert.Equal(Id(41), events.Current.ReplayId.ToArray());
            Assert.Equal(new[] { Id(41) }, _store.Saved);
        }

        [Fact]
        public async Task A_Keepalive_Stores_The_Latest_Replay_Id()
        {
            Script.KeepAlive(Id(7));
            Add(8);
            await using var client = CreateClient();
            await using var events = Subscribe(client);

            Assert.Equal(8, await NextAsync(events));

            Assert.Equal(new[] { Id(7), Id(8) }, _store.Saved);
        }

        [Theory]
        [InlineData(null)]
        [InlineData(StatusCode.Unavailable)]
        [InlineData(StatusCode.Internal)]
        [InlineData(StatusCode.DeadlineExceeded)]
        public async Task A_Server_Close_Resumes_From_The_Stored_Replay_Id(StatusCode? code)
        {
            Add(1);
            Close(code);
            Add(2);
            await using var client = CreateClient();
            await using var events = Subscribe(client);

            Assert.Equal(1, await NextAsync(events));
            Assert.Equal(2, await NextAsync(events));

            Assert.Equal(2, _server.CallCount(FakeRpc.Subscribe));
            var reopen = Openings()[1];
            Assert.Equal(Proto.ReplayPreset.Custom, reopen.ReplayPreset);
            Assert.Equal(Id(1), reopen.ReplayId.ToByteArray());
            Assert.Equal(new[] { 1 }, _delays);
        }

        [Fact]
        public async Task A_Server_Close_Resumes_From_A_Keepalive_Replay_Id()
        {
            Script.KeepAlive(Id(7));
            Script.Complete();
            Add(8);
            await using var client = CreateClient();
            await using var events = Subscribe(client);

            Assert.Equal(8, await NextAsync(events));

            Assert.Equal(Proto.ReplayPreset.Custom, Openings()[1].ReplayPreset);
            Assert.Equal(Id(7), Openings()[1].ReplayId.ToByteArray());
        }

        [Fact]
        public async Task A_Server_Close_With_Nothing_Stored_Keeps_The_Preset()
        {
            Script.Complete();
            Add(1);
            await using var client = CreateClient();
            await using var events = Subscribe(client, ReplayPreset.Earliest);

            await NextAsync(events);

            Assert.Equal(
                new[] { Proto.ReplayPreset.Earliest, Proto.ReplayPreset.Earliest },
                Openings().Select(r => r.ReplayPreset));
        }

        [Fact]
        public async Task The_Backoff_Doubles_To_30_Seconds_And_An_Event_Resets_It()
        {
            _server.FailNextCalls(FakeRpc.Subscribe, 7, StatusCode.Unavailable);
            Add(1);
            Script.Complete();
            Add(2);
            await using var client = CreateClient();
            await using var events = Subscribe(client);

            await NextAsync(events);
            await NextAsync(events);

            Assert.Equal(new[] { 1, 2, 4, 8, 16, 30, 30, 1 }, _delays);
        }

        [Fact]
        public async Task Another_Status_Surfaces_Without_A_Re_Open()
        {
            Script.Fail(StatusCode.PermissionDenied, "no access");
            await using var client = CreateClient();
            await using var events = Subscribe(client);

            var error = await Assert.ThrowsAsync<PubSubException>(() => events.MoveNextAsync().AsTask());

            Assert.Equal((int)StatusCode.PermissionDenied, error.StatusCode);
            Assert.Equal(1, _server.CallCount(FakeRpc.Subscribe));
        }

        [Theory]
        [InlineData(InvalidReplayIdPolicy.FallbackToLatest, ReplayPreset.Latest)]
        [InlineData(InvalidReplayIdPolicy.FallbackToEarliest, ReplayPreset.Earliest)]
        public async Task An_Invalid_Replay_Id_Falls_Back_Once(InvalidReplayIdPolicy policy, ReplayPreset fallback)
        {
            _server.FailCall(FakeRpc.Subscribe, 1, StatusCode.InvalidArgument, RejectedDetail);
            Add(1);
            Script.Fail(StatusCode.InvalidArgument, "The Replay ID is invalid again");
            Add(2);
            await using var client = CreateClient(policy);
            await using var events = Subscribe(client, ReplayPreset.Custom, Id(99));

            Assert.Equal(1, await NextAsync(events));
            var error = await Assert.ThrowsAsync<PubSubException>(() => events.MoveNextAsync().AsTask());

            Assert.Equal((int)StatusCode.InvalidArgument, error.StatusCode);
            Assert.Equal("The Replay ID is invalid again", error.Detail);
            Assert.Equal(2, _server.CallCount(FakeRpc.Subscribe));
            Assert.Equal((int)fallback, (int)Openings()[1].ReplayPreset);
            Assert.Empty(Openings()[1].ReplayId);
        }

        [Fact]
        public async Task The_Throw_Policy_Surfaces_An_Invalid_Replay_Id()
        {
            _server.FailCall(FakeRpc.Subscribe, 1, StatusCode.InvalidArgument, RejectedDetail);
            Add(1);
            await using var client = CreateClient(InvalidReplayIdPolicy.Throw);
            await using var events = Subscribe(client, ReplayPreset.Custom, Id(99));

            var error = await Assert.ThrowsAsync<PubSubException>(() => events.MoveNextAsync().AsTask());

            Assert.Equal((int)StatusCode.InvalidArgument, error.StatusCode);
            Assert.Equal(RejectedDetail, error.Detail);
            Assert.Equal(1, _server.CallCount(FakeRpc.Subscribe));
        }

        [Fact]
        public async Task An_Invalid_Argument_About_Something_Else_Is_Not_A_Replay_Failure()
        {
            _server.FailCall(FakeRpc.Subscribe, 1, StatusCode.InvalidArgument, "bad topic name");
            Add(1);
            await using var client = CreateClient();
            await using var events = Subscribe(client);

            var error = await Assert.ThrowsAsync<PubSubException>(() => events.MoveNextAsync().AsTask());

            Assert.Equal("bad topic name", error.Detail);
            Assert.Equal(1, _server.CallCount(FakeRpc.Subscribe));
        }

        [Fact]
        public async Task After_A_Fallback_A_Close_Never_Re_Uses_The_Rejected_Replay_Id()
        {
            // Event 1 is stored, then the server rejects its ID on the re-open.
            Add(1);
            Script.Complete();
            _server.FailCall(FakeRpc.Subscribe, 2, StatusCode.InvalidArgument, RejectedDetail);
            Script.Complete();
            Add(2);
            await using var client = CreateClient(InvalidReplayIdPolicy.FallbackToEarliest);
            await using var events = Subscribe(client);

            Assert.Equal(1, await NextAsync(events));
            Assert.Equal(2, await NextAsync(events));

            var openings = Openings();
            Assert.Equal(4, openings.Count);
            Assert.Equal(Id(1), openings[1].ReplayId.ToByteArray());
            Assert.Equal(Proto.ReplayPreset.Earliest, openings[2].ReplayPreset);
            Assert.Equal(Proto.ReplayPreset.Earliest, openings[3].ReplayPreset);
            Assert.Empty(openings[3].ReplayId);
        }

        [Theory]
        [InlineData(StatusCode.Unauthenticated, ReplayPreset.Earliest)]
        [InlineData(StatusCode.Unauthenticated, ReplayPreset.Custom)]
        [InlineData(StatusCode.Unavailable, ReplayPreset.Earliest)]
        [InlineData(StatusCode.Unavailable, ReplayPreset.Custom)]
        public async Task A_Re_Open_Before_Anything_Is_Stored_Ignores_An_Earlier_Runs_Replay_Id(
            StatusCode code,
            ReplayPreset preset)
        {
            _store.Seed(Id(50));
            _server.FailCall(FakeRpc.Subscribe, 1, code);
            Add(1);
            await using var client = CreateClient();
            await using var events = Subscribe(client, preset, Id(5));

            await NextAsync(events);

            Assert.Equal(2, _server.CallCount(FakeRpc.Subscribe));
            var reopen = Openings()[1];
            Assert.Equal((int)preset, (int)reopen.ReplayPreset);
            Assert.Equal(preset == ReplayPreset.Custom ? Id(5) : Array.Empty<byte>(), reopen.ReplayId.ToByteArray());
        }

        [Fact]
        public async Task A_Rejected_Token_Mid_Stream_Is_Refreshed_And_The_Stream_Resumes()
        {
            Add(1);
            Script.Fail(StatusCode.Unauthenticated, "expired");
            Add(2);
            await using var client = CreateClient();
            await using var events = Subscribe(client);

            Assert.Equal(1, await NextAsync(events));
            Assert.Equal(2, await NextAsync(events));

            Assert.Equal(new[] { false, true }, _auth.Calls);
            var tokens = _server.Calls.Where(c => c.Rpc == FakeRpc.Subscribe).Select(c => c.Headers["accesstoken"]);
            Assert.Equal(new[] { "token-1", "token-2" }, tokens);
            Assert.Equal(Id(1), Openings()[1].ReplayId.ToByteArray());
            Assert.Empty(_delays);
        }

        [Fact]
        public async Task The_Token_Refreshes_Are_Bounded()
        {
            _server.FailNextCalls(FakeRpc.Subscribe, 10, StatusCode.Unauthenticated);
            await using var client = CreateClient(maxRefresh: 2);
            await using var events = Subscribe(client);

            var error = await Assert.ThrowsAsync<PubSubException>(() => events.MoveNextAsync().AsTask());

            Assert.Equal((int)StatusCode.Unauthenticated, error.StatusCode);
            Assert.Equal(3, _server.CallCount(FakeRpc.Subscribe));
        }

        [Fact]
        public async Task A_Response_Renews_The_Refresh_Allowance()
        {
            Add(1);
            Script.Fail(StatusCode.Unauthenticated, "expired");
            Add(2);
            Script.Fail(StatusCode.Unauthenticated, "expired again");
            Add(3);
            await using var client = CreateClient(maxRefresh: 1);
            await using var events = Subscribe(client);

            Assert.Equal(1, await NextAsync(events));
            Assert.Equal(2, await NextAsync(events));
            Assert.Equal(3, await NextAsync(events));

            Assert.Equal(new[] { false, true, true }, _auth.Calls);
        }

        [Fact]
        public async Task Cancellation_Ends_A_Waiting_Stream()
        {
            Add(1);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
            await using var client = CreateClient();
            await using var events = client
                .SubscribeAsync(Topic, ReplayPreset.Latest, null, cancel.Token)
                .GetAsyncEnumerator();
            await NextAsync(events);

            var next = events.MoveNextAsync().AsTask();
            await cancel.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.WaitAsync(Token));
            Assert.Equal(1, _server.CallCount(FakeRpc.Subscribe));
        }

        [Fact]
        public async Task Cancellation_Ends_A_Backoff_Wait()
        {
            Script.Complete();
            var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
            await using var client = CreateClient();
            client.BackoffDelay = (_, token) =>
            {
                waiting.SetResult();
                return Task.Delay(Timeout.Infinite, token);
            };
            await using var events = client
                .SubscribeAsync(Topic, ReplayPreset.Latest, null, cancel.Token)
                .GetAsyncEnumerator();

            var next = events.MoveNextAsync().AsTask();
            await waiting.Task.WaitAsync(Token);
            await cancel.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.WaitAsync(Token));
        }

        [Fact]
        public async Task Leaving_The_Enumeration_Ends_The_Call()
        {
            var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _server.SubscribeHandler = async (requests, responses, context) =>
            {
                await requests.MoveNext(context.CancellationToken);
                var response = new Proto.FetchResponse { PendingNumRequested = 99 };
                response.Events.Add(new Proto.ConsumerEvent
                {
                    ReplayId = Google.Protobuf.ByteString.CopyFrom(Id(1)),
                    Event = new Proto.ProducerEvent
                    {
                        Id = "event-a",
                        SchemaId = SchemaId,
                        Payload = Google.Protobuf.ByteString.CopyFrom(Payload(1)),
                    },
                });
                await responses.WriteAsync(response);
                try
                {
                    await Task.Delay(Timeout.Infinite, context.CancellationToken);
                }
                catch (OperationCanceledException)
                {
                    ended.SetResult();
                }
            };
            await using var client = CreateClient();

            await foreach (var received in client.SubscribeAsync(Topic, ReplayPreset.Latest, null, Token))
            {
                Assert.Equal("event-a", received.EventId);
                break;
            }

            await ended.Task.WaitAsync(Token);
        }

        [Fact]
        public async Task An_Undecodable_Event_Ends_The_Stream_Without_Storing_Its_Replay_Id()
        {
            Add(1);
            Script.Event(Array.Empty<byte>(), Id(2), SchemaId, "poison");
            Add(3);
            await using var client = CreateClient();
            await using var events = Subscribe(client);
            await NextAsync(events);

            var error = await Assert.ThrowsAsync<PubSubException>(() => events.MoveNextAsync().AsTask());

            Assert.Equal((int)StatusCode.Internal, error.StatusCode);
            Assert.Contains("poison", error.Message);
            Assert.Contains(Topic, error.Message);
            Assert.NotNull(error.InnerException);
            Assert.Equal(new[] { Id(1) }, _store.Saved);
            Assert.Equal(1, _server.CallCount(FakeRpc.Subscribe));
            Assert.Empty(_delays);
        }

        [Fact]
        public async Task An_Event_Without_A_Schema_Id_Ends_The_Stream_Without_Storing_Its_Replay_Id()
        {
            Add(1);
            Script.Event(Payload(2), Id(2), string.Empty, "poison");
            Add(3);
            await using var client = CreateClient();
            await using var events = Subscribe(client);
            await NextAsync(events);

            var error = await Assert.ThrowsAsync<PubSubException>(() => events.MoveNextAsync().AsTask());

            Assert.Equal((int)StatusCode.Internal, error.StatusCode);
            Assert.Contains("poison", error.Message);
            Assert.Contains(Topic, error.Message);
            Assert.IsAssignableFrom<ArgumentException>(error.InnerException);
            Assert.Equal(new[] { Id(1) }, _store.Saved);
            Assert.Equal(1, _server.CallCount(FakeRpc.Subscribe));
            Assert.Empty(_delays);
        }

        [Fact]
        public async Task A_Disposed_Client_Does_Not_Re_Open()
        {
            Script.Complete();
            var client = CreateClient();
            client.BackoffDelay = async (_, _) => await client.DisposeAsync();
            await using var events = Subscribe(client);

            await Assert.ThrowsAsync<ObjectDisposedException>(() => events.MoveNextAsync().AsTask());

            Assert.Equal(1, _server.CallCount(FakeRpc.Subscribe));
        }

        [Fact]
        public async Task A_Client_Disposed_Mid_Stream_Surfaces_ObjectDisposedException()
        {
            Add(1);
            var client = CreateClient();
            await using var events = Subscribe(client);
            await NextAsync(events);

            var next = events.MoveNextAsync().AsTask();
            await client.DisposeAsync();

            await Assert.ThrowsAsync<ObjectDisposedException>(() => next.WaitAsync(Token));
            Assert.Equal(1, _server.CallCount(FakeRpc.Subscribe));
        }

        [Fact]
        public async Task The_Arguments_Are_Checked_At_The_Call()
        {
            await using var client = CreateClient();

            Assert.Throws<ArgumentException>(() => client.SubscribeAsync(" ", ReplayPreset.Latest, null, Token));
            Assert.Throws<ArgumentException>(() => client.SubscribeAsync(Topic, ReplayPreset.Custom, null, Token));
            Assert.Throws<ArgumentException>(
                () => client.SubscribeAsync(Topic, ReplayPreset.Custom, ReadOnlyMemory<byte>.Empty, Token));
        }

        private static byte[] Id(int value) => Encoding.ASCII.GetBytes($"replay-{value}");

        private static async Task<int> NextAsync(IAsyncEnumerator<PubSubEvent> events)
        {
            Assert.True(await events.MoveNextAsync());
            return (int)events.Current.Fields["n"];
        }

        private byte[] Payload(int value) =>
            _codec.Encode(SchemaId, Schema, new Dictionary<string, object> { ["n"] = value });

        private void Add(int value, string eventId = null) => Script.Event(Payload(value), Id(value), SchemaId, eventId);

        private void Close(StatusCode? code)
        {
            if (code == null)
            {
                Script.Complete();
            }
            else
            {
                Script.Fail(code.Value, "closed");
            }
        }

        // Every test that reads this receives far fewer events than a batch, so it holds no top-ups.
        private IReadOnlyList<Proto.FetchRequest> Openings() => _server.FetchRequests;

        private IAsyncEnumerator<PubSubEvent> Subscribe(
            PubSubClient client,
            ReplayPreset preset = ReplayPreset.Latest,
            byte[] replayId = null)
        {
            ReadOnlyMemory<byte>? id = replayId == null ? null : new ReadOnlyMemory<byte>(replayId);
            return client.SubscribeAsync(Topic, preset, id, Token).GetAsyncEnumerator();
        }

        private PubSubClient CreateClient(
            InvalidReplayIdPolicy policy = InvalidReplayIdPolicy.FallbackToLatest,
            int maxRefresh = 3)
        {
            var client = new PubSubClient(
                new PubSubClientOptions
                {
                    Endpoint = _server.Endpoint,
                    HttpHandler = _server.HttpHandler,
                    ReplayIdStore = _store,
                    InvalidReplayIdPolicy = policy,
                    MaxAuthRefreshAttempts = maxRefresh,
                },
                _auth);
            client.BackoffDelay = (delay, _) =>
            {
                _delays.Add((int)delay.TotalSeconds);
                return Task.CompletedTask;
            };
            return client;
        }

        private sealed class RecordingStore : IReplayIdStore
        {
            private readonly InMemoryReplayIdStore _inner = new InMemoryReplayIdStore();

            public List<byte[]> Saved { get; } = new List<byte[]>();

            public void Seed(byte[] replayId) => _inner.SetAsync(Topic, replayId, CancellationToken.None);

            public ValueTask<ReadOnlyMemory<byte>?> GetAsync(string topic, CancellationToken cancellationToken) =>
                _inner.GetAsync(topic, cancellationToken);

            public ValueTask SetAsync(string topic, ReadOnlyMemory<byte> replayId, CancellationToken cancellationToken)
            {
                Saved.Add(replayId.ToArray());
                return _inner.SetAsync(topic, replayId, cancellationToken);
            }
        }
    }
}
