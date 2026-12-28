using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CometD.NetCore.PubSub.Tests.Fakes;
using Grpc.Core;
using Xunit;
using Proto = Eventbus.V1;

namespace CometD.NetCore.PubSub.Tests.Client
{
    public sealed class PubSubClientTests : IAsyncLifetime
    {
        private const string Topic = "/event/Test__e";

        private readonly CancellationTokenSource _timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        private readonly FakeAuthProvider _auth = new FakeAuthProvider();
        private readonly CapturingLogger _logger = new CapturingLogger();
        private FakePubSubServer _server;

        private CancellationToken Token => _timeout.Token;

        public async Task InitializeAsync()
        {
            _server = await FakePubSubServer.StartAsync();
            _server.AddTopic(Topic, "schema-1", "{\"type\":\"string\"}", canPublish: true, canSubscribe: false);
        }

        public async Task DisposeAsync()
        {
            await _server.DisposeAsync();
            _timeout.Dispose();
        }

        [Fact]
        public async Task GetTopic_Maps_The_Topic_And_Sends_The_Metadata()
        {
            await using var client = CreateClient();

            var topic = await client.GetTopicAsync(Topic, Token);

            Assert.Equal(Topic, topic.TopicName);
            Assert.Equal("schema-1", topic.SchemaId);
            Assert.True(topic.CanPublish);
            Assert.False(topic.CanSubscribe);
            AssertMetadata(Assert.Single(_server.Calls), "token-1");
            Assert.Equal(new[] { false }, _auth.Calls);
        }

        [Fact]
        public async Task GetSchema_Sends_The_Metadata()
        {
            await using var client = CreateClient();

            var json = await client.GetSchemaJsonAsync("schema-1", Token);

            Assert.Equal("{\"type\":\"string\"}", json);
            var call = Assert.Single(_server.Calls);
            Assert.Equal(FakeRpc.GetSchema, call.Rpc);
            AssertMetadata(call, "token-1");
        }

        [Fact]
        public async Task GetSchema_Is_Cached_By_Schema_Id()
        {
            _server.Schemas["schema-2"] = "\"int\"";
            await using var client = CreateClient();

            var first = await client.GetSchemaJsonAsync("schema-1", Token);
            var second = await client.GetSchemaJsonAsync("schema-1", Token);
            var other = await client.GetSchemaJsonAsync("schema-2", Token);

            Assert.Equal(first, second);
            Assert.Equal("\"int\"", other);
            Assert.Equal(2, _server.CallCount(FakeRpc.GetSchema));
        }

        [Fact]
        public async Task The_Credentials_Are_Loaded_Once_For_Concurrent_And_Later_Calls()
        {
            _auth.Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var client = CreateClient();

            var calls = Enumerable.Range(0, 5).Select(_ => client.GetTopicAsync(Topic, Token)).ToArray();
            _auth.Release.SetResult();
            await Task.WhenAll(calls);
            await client.GetTopicAsync(Topic, Token);

            Assert.Equal(new[] { false }, _auth.Calls);
        }

        [Fact]
        public async Task A_Rejected_Token_Is_Refreshed_Once_And_The_Call_Succeeds()
        {
            _server.FailNextCalls(FakeRpc.GetTopic, 1, StatusCode.Unauthenticated);
            await using var client = CreateClient();

            var topic = await client.GetTopicAsync(Topic, Token);
            await client.GetSchemaJsonAsync(topic.SchemaId, Token);

            Assert.Equal(new[] { false, true }, _auth.Calls);
            Assert.Equal(
                new[] { "token-1", "token-2", "token-2" },
                _server.Calls.Select(c => c.Headers["accesstoken"]));
        }

        [Fact]
        public async Task The_Last_Allowed_Refresh_Can_Still_Succeed()
        {
            _server.FailNextCalls(FakeRpc.GetTopic, 3, StatusCode.Unauthenticated);
            await using var client = CreateClient();

            await client.GetTopicAsync(Topic, Token);

            Assert.Equal(4, _server.CallCount(FakeRpc.GetTopic));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(3)]
        public async Task A_Token_Rejected_Past_The_Maximum_Throws(int maximum)
        {
            _server.FailNextCalls(FakeRpc.GetTopic, 10, StatusCode.Unauthenticated, "bad session");
            await using var client = CreateClient(maximum);

            var error = await Assert.ThrowsAsync<PubSubException>(() => client.GetTopicAsync(Topic, Token));

            Assert.Equal((int)StatusCode.Unauthenticated, error.StatusCode);
            Assert.Equal("bad session", error.Detail);
            Assert.Equal(maximum + 1, _server.CallCount(FakeRpc.GetTopic));
            Assert.Equal(maximum, _auth.Calls.Count(forced => forced));
        }

        [Fact]
        public async Task Concurrent_Rejections_Cause_One_Refresh()
        {
            const int Callers = 8;
            var arrived = 0;
            var allArrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _server.GetTopicHandler = async (request, context) =>
            {
                if (context.RequestHeaders.GetValue("accesstoken") == "token-1")
                {
                    if (Interlocked.Increment(ref arrived) == Callers)
                    {
                        allArrived.SetResult();
                    }

                    await allArrived.Task.WaitAsync(context.CancellationToken);
                    throw new RpcException(new Status(StatusCode.Unauthenticated, "expired"));
                }

                return new Proto.TopicInfo { TopicName = request.TopicName, SchemaId = "schema-1" };
            };
            await using var client = CreateClient();

            await Task.WhenAll(Enumerable.Range(0, Callers).Select(_ => client.GetTopicAsync(Topic, Token)));

            Assert.Equal(Callers, arrived);
            Assert.Equal(new[] { false, true }, _auth.Calls);
            Assert.Equal(2 * Callers, _server.CallCount(FakeRpc.GetTopic));
        }

        [Theory]
        [InlineData(StatusCode.NotFound)]
        [InlineData(StatusCode.PermissionDenied)]
        [InlineData(StatusCode.Unavailable)]
        public async Task Other_Statuses_Are_Mapped_Without_A_Refresh(StatusCode code)
        {
            _server.FailNextCalls(FakeRpc.GetSchema, 1, code, "server detail");
            await using var client = CreateClient();

            var error = await Assert.ThrowsAsync<PubSubException>(() => client.GetSchemaJsonAsync("schema-1", Token));

            Assert.Equal((int)code, error.StatusCode);
            Assert.Equal("server detail", error.Detail);
            Assert.IsType<RpcException>(error.InnerException);
            Assert.Equal(new[] { false }, _auth.Calls);

            // A failure is not cached.
            Assert.Equal("{\"type\":\"string\"}", await client.GetSchemaJsonAsync("schema-1", Token));
        }

        [Fact]
        public async Task Cancellation_Throws_OperationCanceledException()
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Token);
            _server.GetTopicHandler = async (_, context) =>
            {
                await cancel.CancelAsync();
                await Task.Delay(Timeout.Infinite, context.CancellationToken);
                return null;
            };
            await using var client = CreateClient();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetTopicAsync(Topic, cancel.Token));
        }

        [Fact]
        public async Task Calls_After_Dispose_Throw_ObjectDisposedException()
        {
            var client = CreateClient();
            await client.GetSchemaJsonAsync("schema-1", Token);

            await client.DisposeAsync();
            await client.DisposeAsync();

            await Assert.ThrowsAsync<ObjectDisposedException>(() => client.GetTopicAsync(Topic, Token));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => client.GetSchemaJsonAsync("schema-1", Token));
            Assert.Throws<ObjectDisposedException>(() => client.Rpc.GetTopicAsync(new Proto.TopicRequest()));
        }

        [Fact]
        public async Task The_Token_Is_Never_Logged()
        {
            _server.FailNextCalls(FakeRpc.GetTopic, 10, StatusCode.Unauthenticated);
            await using var client = CreateClient();

            var error = await Assert.ThrowsAsync<PubSubException>(() => client.GetTopicAsync(Topic, Token));

            Assert.Contains(_logger.Lines, line => line.Contains("refreshing credentials", StringComparison.Ordinal));
            Assert.DoesNotContain(_logger.Lines, line => line.Contains("token-", StringComparison.Ordinal));
            Assert.DoesNotContain("token-", error.ToString(), StringComparison.Ordinal);
        }

        [Fact]
        public async Task Invalid_Arguments_Are_Rejected()
        {
            Assert.Throws<ArgumentNullException>(() => new PubSubClient(null, _auth));
            Assert.Throws<ArgumentNullException>(() => new PubSubClient(new PubSubClientOptions(), null));
            Assert.Throws<ArgumentException>(() => new PubSubClient(new PubSubClientOptions { Endpoint = null }, _auth));
            Assert.Throws<ArgumentOutOfRangeException>(() => CreateClient(-1));
            await using var client = CreateClient();
            await Assert.ThrowsAsync<ArgumentException>(() => client.GetTopicAsync(" ", Token));
            await Assert.ThrowsAsync<ArgumentNullException>(() => client.GetSchemaJsonAsync(null, Token));
            Assert.Empty(_server.Calls);
        }

        private static void AssertMetadata(RecordedCall call, string token)
        {
            Assert.Equal(token, call.Headers["accesstoken"]);
            Assert.Equal("https://instance.example", call.Headers["instanceurl"]);
            Assert.Equal("org-1", call.Headers["tenantid"]);
        }

        private PubSubClient CreateClient(int maximumRefreshes = 3)
        {
            var options = new PubSubClientOptions
            {
                Endpoint = _server.Endpoint,
                HttpHandler = _server.HttpHandler,
                Logger = _logger,
                MaxAuthRefreshAttempts = maximumRefreshes,
            };
            return new PubSubClient(options, _auth);
        }
    }
}
