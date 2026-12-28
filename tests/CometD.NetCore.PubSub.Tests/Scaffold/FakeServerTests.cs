using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CometD.NetCore.PubSub.Tests.Fakes;
using Grpc.Core;
using Grpc.Net.Client;
using Xunit;
using Proto = Eventbus.V1;

namespace CometD.NetCore.PubSub.Tests.Scaffold
{
    public class FakeServerTests
    {
        private const string Topic = "/event/Test__e";

        [Fact]
        public async Task GetTopic_Through_The_Fake_Records_The_Metadata()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var server = await FakePubSubServer.StartAsync();
            server.AddTopic(Topic, "schema-1", "{}");
            using var channel = Connect(server);
            var client = new Proto.PubSub.PubSubClient(channel);
            var headers = new Metadata { { "accesstoken", "token" }, { "instanceurl", "https://x" }, { "tenantid", "org" } };

            var topic = await client.GetTopicAsync(
                new Proto.TopicRequest { TopicName = Topic }, headers, cancellationToken: timeout.Token);

            Assert.Equal("schema-1", topic.SchemaId);
            var call = Assert.Single(server.Calls);
            Assert.Equal(FakeRpc.GetTopic, call.Rpc);
            Assert.Equal("token", call.Headers["accesstoken"]);
            Assert.Equal("https://x", call.Headers["instanceurl"]);
            Assert.Equal("org", call.Headers["tenantid"]);
        }

        [Fact]
        public async Task Subscribe_Sends_No_More_Than_The_Requested_Credit()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var server = await FakePubSubServer.StartAsync();
            for (byte i = 1; i <= 3; i++)
            {
                server.Topic(Topic).Event(new[] { i }, new[] { i }, "schema-1");
            }

            using var channel = Connect(server);
            using var call = new Proto.PubSub.PubSubClient(channel).Subscribe(cancellationToken: timeout.Token);

            await call.RequestStream.WriteAsync(new Proto.FetchRequest { TopicName = Topic, NumRequested = 2 });
            Assert.True(await call.ResponseStream.MoveNext(timeout.Token));
            Assert.Equal(2, call.ResponseStream.Current.Events.Count);
            Assert.Equal(0, call.ResponseStream.Current.PendingNumRequested);

            await call.RequestStream.WriteAsync(new Proto.FetchRequest { NumRequested = 5 });
            Assert.True(await call.ResponseStream.MoveNext(timeout.Token));
            Assert.Equal(3, Assert.Single(call.ResponseStream.Current.Events).ReplayId[0]);
            Assert.Equal(4, call.ResponseStream.Current.PendingNumRequested);
            Assert.Equal(new[] { 2, 5 }, server.FetchRequests.Select(r => r.NumRequested));
        }

        [Fact]
        public async Task Scripted_Failures_And_Stream_Errors_Surface_As_Status_Codes()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var server = await FakePubSubServer.StartAsync();
            server.AddTopic(Topic, "schema-1", "{}");
            using var channel = Connect(server);
            var client = new Proto.PubSub.PubSubClient(channel);
            var request = new Proto.SchemaRequest { SchemaId = "schema-1" };

            server.FailNextCalls(FakeRpc.GetSchema, 2, StatusCode.Unauthenticated);
            for (var i = 0; i < 2; i++)
            {
                var error = await Assert.ThrowsAsync<RpcException>(
                    async () => await client.GetSchemaAsync(request, cancellationToken: timeout.Token));
                Assert.Equal(StatusCode.Unauthenticated, error.StatusCode);
            }

            Assert.Equal("{}", (await client.GetSchemaAsync(request, cancellationToken: timeout.Token)).SchemaJson);
            Assert.Equal(3, server.CallCount(FakeRpc.GetSchema));

            server.Topic(Topic).KeepAlive(new byte[] { 9 });
            server.Topic(Topic).Fail(StatusCode.InvalidArgument, "replay id is invalid");
            using var call = client.Subscribe(cancellationToken: timeout.Token);
            await call.RequestStream.WriteAsync(new Proto.FetchRequest { TopicName = Topic, NumRequested = 1 });
            Assert.True(await call.ResponseStream.MoveNext(timeout.Token));
            Assert.Equal(9, call.ResponseStream.Current.LatestReplayId[0]);
            var failed = await Assert.ThrowsAsync<RpcException>(() => call.ResponseStream.MoveNext(timeout.Token));
            Assert.Equal(StatusCode.InvalidArgument, failed.StatusCode);
        }

        [Fact]
        public async Task ManagedSubscribe_Echoes_Commits_And_Completes()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var server = await FakePubSubServer.StartAsync();
            server.CommitError = "nope";
            server.Managed("sub").Event(new byte[] { 1 }, new byte[] { 7 }, "schema-1");
            using var channel = Connect(server);
            using var call = new Proto.PubSub.PubSubClient(channel).ManagedSubscribe(cancellationToken: timeout.Token);

            await call.RequestStream.WriteAsync(new Proto.ManagedFetchRequest { DeveloperName = "sub", NumRequested = 1 });
            Assert.True(await call.ResponseStream.MoveNext(timeout.Token));
            var received = Assert.Single(call.ResponseStream.Current.Events);

            await call.RequestStream.WriteAsync(new Proto.ManagedFetchRequest
            {
                CommitReplayIdRequest = new Proto.CommitReplayRequest { CommitRequestId = "c1", ReplayId = received.ReplayId },
            });
            Assert.True(await call.ResponseStream.MoveNext(timeout.Token));
            Assert.Equal("c1", call.ResponseStream.Current.CommitResponse.CommitRequestId);
            Assert.Equal("nope", call.ResponseStream.Current.CommitResponse.Error.Msg);

            server.Managed("sub").Complete();
            Assert.False(await call.ResponseStream.MoveNext(timeout.Token));
            Assert.Equal(2, server.ManagedFetchRequests.Count);
        }

        [Fact]
        public async Task Publish_Is_Recorded_And_Handlers_Can_Be_Overridden()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await using var server = await FakePubSubServer.StartAsync();
            using var channel = Connect(server);
            var client = new Proto.PubSub.PubSubClient(channel);
            var publish = new Proto.PublishRequest { TopicName = Topic, Events = { new Proto.ProducerEvent { Id = "e1" } } };

            var response = await client.PublishAsync(publish, cancellationToken: timeout.Token);
            server.GetTopicHandler = (r, _) => Task.FromResult(new Proto.TopicInfo { TopicName = r.TopicName, SchemaId = "hooked" });
            var topic = await client.GetTopicAsync(new Proto.TopicRequest { TopicName = Topic }, cancellationToken: timeout.Token);

            Assert.Equal("e1", Assert.Single(response.Results).CorrelationKey);
            Assert.Equal("e1", Assert.Single(Assert.Single(server.PublishRequests).Events).Id);
            Assert.Equal("hooked", topic.SchemaId);
        }

        private static GrpcChannel Connect(FakePubSubServer server)
        {
            return GrpcChannel.ForAddress(server.Endpoint, new GrpcChannelOptions { HttpHandler = server.HttpHandler });
        }
    }
}
