using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CometD.NetCore.PubSub.Internal;
using CometD.NetCore.PubSub.Tests.Client;
using CometD.NetCore.PubSub.Tests.Fakes;
using Google.Protobuf;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;
using Xunit;
using Proto = Eventbus.V1;

namespace CometD.NetCore.PubSub.Tests.Publish
{
    public sealed class PublishTests : IAsyncLifetime
    {
        private const string Topic = "/event/Test__e";
        private const string SchemaId = "schema-1";
        private const int Megabyte = 1024 * 1024;

        private const string TextSchema =
            "{\"type\":\"record\",\"name\":\"E\",\"fields\":[{\"name\":\"Text\",\"type\":\"string\"}]}";

        private readonly CancellationTokenSource _timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        private readonly FakeAuthProvider _auth = new FakeAuthProvider();
        private readonly LevelLogger _logger = new LevelLogger();
        private FakePubSubServer _server;

        private CancellationToken Token => _timeout.Token;

        public async Task InitializeAsync()
        {
            _server = await FakePubSubServer.StartAsync();
            _server.AddTopic(Topic, SchemaId, TextSchema);
        }

        public async Task DisposeAsync()
        {
            await _server.DisposeAsync();
            _timeout.Dispose();
        }

        [Fact]
        public async Task The_Encoded_Payload_Decodes_On_The_Server()
        {
            await using var client = CreateClient();

            var results = await client.PublishAsync(Topic, new[] { Text("a"), Text("b") }, Token);

            var request = Assert.Single(_server.PublishRequests);
            Assert.Equal(Topic, request.TopicName);
            Assert.Equal(new[] { "a", "b" }, request.Events.Select(e => (string)Decode(e, TextSchema)["Text"]));
            Assert.All(request.Events, e => Assert.Equal(SchemaId, e.SchemaId));
            Assert.All(request.Events, e => Assert.True(Guid.TryParse(e.Id, out _)));
            Assert.NotEqual(request.Events[0].Id, request.Events[1].Id);
            Assert.Equal(request.Events.Select(e => e.Id), results.Select(r => r.CorrelationKey));
            Assert.All(results, r => Assert.True(r.IsSuccess));
            Assert.Equal(1, _server.CallCount(FakeRpc.GetTopic));
            Assert.Equal(1, _server.CallCount(FakeRpc.GetSchema));
        }

        [Fact]
        public async Task The_Schema_Is_Fetched_Once_Across_Calls()
        {
            await using var client = CreateClient();

            await client.PublishAsync(Topic, new[] { Text("a") }, Token);
            await client.PublishAsync(Topic, new[] { Text("b") }, Token);

            Assert.Equal(1, _server.CallCount(FakeRpc.GetSchema));
        }

        [Theory]
        [InlineData("\"long\"", "\"string\"")]
        [InlineData("[\"null\",\"long\"]", "[\"null\",\"string\"]")]
        [InlineData("{\"type\":\"long\",\"logicalType\":\"timestamp-millis\"}", "\"string\"")]
        [InlineData("[\"null\",{\"type\":\"long\",\"logicalType\":\"timestamp-millis\"}]", "\"string\"")]
        public async Task Omitted_CreatedDate_And_CreatedById_Are_Filled_In(string dateType, string userType)
        {
            var schema = PlatformSchema(dateType, userType);
            _server.AddTopic(Topic, SchemaId, schema);
            await using var client = CreateClient();
            var input = Text("a");

            var before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await client.PublishAsync(Topic, new[] { input }, Token);
            var after = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            var fields = Decode(Assert.Single(Assert.Single(_server.PublishRequests).Events), schema);
            var created = fields["CreatedDate"] is DateTime date
                ? new DateTimeOffset(date.ToUniversalTime()).ToUnixTimeMilliseconds()
                : (long)fields["CreatedDate"];
            Assert.InRange(created, before, after);
            Assert.Equal(string.Empty, fields["CreatedById"]);
            Assert.Equal("a", fields["Text"]);
            Assert.Single(input);
        }

        [Fact]
        public async Task Supplied_CreatedDate_And_CreatedById_Are_Kept()
        {
            var schema = PlatformSchema("\"long\"", "\"string\"");
            _server.AddTopic(Topic, SchemaId, schema);
            await using var client = CreateClient();
            var input = new Dictionary<string, object> { ["Text"] = "a", ["CreatedDate"] = 42L, ["CreatedById"] = "005" };

            await client.PublishAsync(Topic, new[] { input }, Token);

            var fields = Decode(Assert.Single(Assert.Single(_server.PublishRequests).Events), schema);
            Assert.Equal(42L, fields["CreatedDate"]);
            Assert.Equal("005", fields["CreatedById"]);
        }

        [Fact]
        public async Task An_Event_Of_Exactly_One_Megabyte_Is_Sent()
        {
            await using var client = CreateClient();

            await client.PublishAsync(Topic, new[] { Sized(Megabyte) }, Token);

            var sent = Assert.Single(Assert.Single(_server.PublishRequests).Events);
            Assert.Equal(Megabyte, sent.Payload.Length);
        }

        [Fact]
        public async Task An_Event_Over_One_Megabyte_Is_Rejected_Before_Any_Send()
        {
            await using var client = CreateClient();

            var error = await Assert.ThrowsAsync<ArgumentException>(
                () => client.PublishAsync(Topic, new[] { Text("ok"), Sized(Megabyte + 1) }, Token));

            Assert.Contains((Megabyte + 1).ToString(), error.Message);
            Assert.Equal(0, _server.CallCount(FakeRpc.Publish));
        }

        [Theory]
        [InlineData(0, 1)]
        [InlineData(1, 2)]
        public async Task A_Request_Is_Split_Only_Above_Three_Megabytes(int extra, int requests)
        {
            // With this topic and schema ID, each large event adds its payload plus 56 bytes to a 16 byte request.
            var total = (3 * Megabyte) - 16 - (3 * 56) + extra;
            var events = new[] { Sized(total / 3), Sized(total / 3), Sized(total - (2 * (total / 3))) };
            await using var client = CreateClient();

            var results = await client.PublishAsync(Topic, events, Token);

            Assert.Equal(3, results.Count);
            Assert.Equal(requests, _server.PublishRequests.Count);
            if (extra == 0)
            {
                Assert.Equal(3 * Megabyte, _server.PublishRequests[0].CalculateSize());
            }

            Assert.All(_server.PublishRequests, r => Assert.True(r.CalculateSize() <= 3 * Megabyte));
        }

        [Fact]
        public async Task Results_Keep_The_Input_Order_Across_Split_Requests()
        {
            var events = Enumerable.Range(0, 7).Select(i => Text(i + new string('x', 900_000))).ToArray();
            await using var client = CreateClient();

            var results = await client.PublishAsync(Topic, events, Token);

            Assert.Equal(3, _server.PublishRequests.Count);
            var sent = _server.PublishRequests.SelectMany(r => r.Events).ToArray();
            Assert.Equal(events.Select(e => e["Text"]), sent.Select(e => Decode(e, TextSchema)["Text"]));
            Assert.Equal(sent.Select(e => e.Id), results.Select(r => r.CorrelationKey));
            Assert.Equal(Enumerable.Range(1, 7).Select(i => (long)i), results.Select(r => BitConverter.ToInt64(r.ReplayId.Span)));
        }

        [Theory]
        [InlineData(200, 0)]
        [InlineData(201, 1)]
        public async Task More_Than_200_Events_Logs_One_Warning(int count, int warnings)
        {
            await using var client = CreateClient();

            var results = await client.PublishAsync(Topic, Enumerable.Range(0, count).Select(_ => Text("a")), Token);

            Assert.Equal(count, results.Count);
            Assert.Equal(warnings, _logger.Levels.Count(l => l == LogLevel.Warning));
        }

        [Fact]
        public async Task A_Topic_That_Cannot_Publish_Throws_Without_Sending()
        {
            _server.AddTopic(Topic, SchemaId, TextSchema, canPublish: false);
            await using var client = CreateClient();

            var error = await Assert.ThrowsAsync<PubSubException>(() => client.PublishAsync(Topic, new[] { Text("a") }, Token));

            Assert.Equal((int)StatusCode.PermissionDenied, error.StatusCode);
            Assert.Equal(0, _server.CallCount(FakeRpc.Publish));
        }

        [Fact]
        public async Task Error_Results_Are_Mapped()
        {
            var response = new Proto.PublishResponse();
            response.Results.Add(new Proto.PublishResult { CorrelationKey = "k1", ReplayId = ByteString.CopyFrom(9) });
            response.Results.Add(new Proto.PublishResult
            {
                CorrelationKey = "k2",
                Error = new Proto.Error { Code = Proto.ErrorCode.Publish, Msg = "rejected" },
            });
            response.Results.Add(new Proto.PublishResult
            {
                CorrelationKey = "k3",
                Error = new Proto.Error { Code = Proto.ErrorCode.Publish },
            });
            _server.PublishResponses.Enqueue(response);
            await using var client = CreateClient();

            var results = await client.PublishAsync(Topic, new[] { Text("a"), Text("b"), Text("c") }, Token);

            Assert.Equal(new[] { "k1", "k2", "k3" }, results.Select(r => r.CorrelationKey));
            Assert.Equal(new[] { null, "rejected", "Publish" }, results.Select(r => r.Error));
            Assert.Equal(new[] { true, false, false }, results.Select(r => r.IsSuccess));
            Assert.Equal(new byte[] { 9 }, results[0].ReplayId.ToArray());
        }

        [Fact]
        public async Task A_Wrong_Result_Count_Is_An_Error()
        {
            _server.PublishResponses.Enqueue(new Proto.PublishResponse());
            await using var client = CreateClient();

            var error = await Assert.ThrowsAsync<PubSubException>(() => client.PublishAsync(Topic, new[] { Text("a") }, Token));

            Assert.Equal((int)StatusCode.Internal, error.StatusCode);
        }

        [Fact]
        public async Task A_Rejected_Token_Is_Refreshed_And_The_Publish_Succeeds()
        {
            _server.FailNextCalls(FakeRpc.Publish, 1, StatusCode.Unauthenticated);
            await using var client = CreateClient();

            var results = await client.PublishAsync(Topic, new[] { Text("a") }, Token);

            Assert.True(Assert.Single(results).IsSuccess);
            Assert.Equal(new[] { false, true }, _auth.Calls);
            Assert.Equal(
                new[] { "token-1", "token-2" },
                _server.Calls.Where(c => c.Rpc == FakeRpc.Publish).Select(c => c.Headers["accesstoken"]));
        }

        [Fact]
        public async Task No_Events_Makes_No_Call_And_Bad_Input_Throws()
        {
            await using var client = CreateClient();

            Assert.Empty(await client.PublishAsync(Topic, Array.Empty<IReadOnlyDictionary<string, object>>(), Token));
            await Assert.ThrowsAsync<ArgumentException>(
                () => client.PublishAsync(Topic, new IReadOnlyDictionary<string, object>[] { null }, Token));
            await Assert.ThrowsAsync<ArgumentNullException>(() => client.PublishAsync(Topic, null, Token));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => client.PublishAsync(Topic, new[] { Text("a") }, new CancellationToken(canceled: true)));
            Assert.Empty(_server.Calls);
        }

        [Fact]
        public async Task Two_Publish_Calls_On_One_Server_Return_Different_Replay_Ids()
        {
            using var channel = GrpcChannel.ForAddress(_server.Endpoint, new GrpcChannelOptions { HttpHandler = _server.HttpHandler });
            var client = new Proto.PubSub.PubSubClient(channel);
            var request = new Proto.PublishRequest { TopicName = Topic, Events = { new Proto.ProducerEvent { Id = "e1" } } };

            var first = await client.PublishAsync(request, cancellationToken: Token);
            var second = await client.PublishAsync(request, cancellationToken: Token);

            Assert.NotEqual(Assert.Single(first.Results).ReplayId, Assert.Single(second.Results).ReplayId);
        }

        private static IReadOnlyDictionary<string, object> Text(string text) =>
            new Dictionary<string, object> { ["Text"] = text };

        // An Avro string is its bytes after a 3 byte length for the sizes used here.
        private static IReadOnlyDictionary<string, object> Sized(int payloadBytes) => Text(new string('x', payloadBytes - 3));

        private static string PlatformSchema(string dateType, string userType) =>
            "{\"type\":\"record\",\"name\":\"E\",\"fields\":[{\"name\":\"CreatedDate\",\"type\":" + dateType
            + "},{\"name\":\"CreatedById\",\"type\":" + userType + "},{\"name\":\"Text\",\"type\":\"string\"}]}";

        private static IReadOnlyDictionary<string, object> Decode(Proto.ProducerEvent producerEvent, string schema) =>
            new AvroCodec().Decode(producerEvent.SchemaId, schema, producerEvent.Payload.Memory);

        private PubSubClient CreateClient()
        {
            var options = new PubSubClientOptions
            {
                Endpoint = _server.Endpoint,
                HttpHandler = _server.HttpHandler,
                Logger = _logger,
            };
            return new PubSubClient(options, _auth);
        }

        private sealed class LevelLogger : ILogger
        {
            public ConcurrentQueue<LogLevel> Levels { get; } = new ConcurrentQueue<LogLevel>();

            public IDisposable BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
            {
                Levels.Enqueue(logLevel);
            }
        }
    }
}
