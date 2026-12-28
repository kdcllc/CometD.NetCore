using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CometD.NetCore.PubSub.Internal;
using CometD.NetCore.PubSub.Tests.Fakes;
using Grpc.Core;
using Xunit;

namespace CometD.NetCore.PubSub.Tests.Gaps
{
    public sealed class AuthGapTests : IAsyncLifetime
    {
        private const string SchemaId = "schema-1";
        private const string Schema = @"{""type"":""record"",""name"":""Test__e"",""fields"":[{""name"":""n"",""type"":""int""}]}";

        private readonly CancellationTokenSource _timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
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
        public async Task A_Provider_Returning_No_Credentials_Throws_Without_A_Call()
        {
            await using var client = CreateClient(new ScriptedProvider(_ => null));

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetSchemaJsonAsync(SchemaId, Token));

            Assert.Contains("no credentials", error.Message);
            Assert.Equal(0, _server.CallCount(FakeRpc.GetSchema));
        }

        [Fact]
        public async Task A_Provider_Returning_No_Credentials_On_Refresh_Throws()
        {
            _server.FailNextCalls(FakeRpc.GetSchema, 1, StatusCode.Unauthenticated);
            await using var client = CreateClient(new ScriptedProvider(force => force ? null : Auth()));

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => client.GetSchemaJsonAsync(SchemaId, Token));

            Assert.Contains("no credentials", error.Message);
            Assert.Equal(1, _server.CallCount(FakeRpc.GetSchema));
        }

        [Fact]
        public async Task A_Provider_Error_During_A_Subscription_Schema_Lookup_Surfaces_Unchanged()
        {
            // FormatException is one of the types the decoder wraps, so wrapping here would be visible.
            var expected = new FormatException("provider broke");
            _server.FailNextCalls(FakeRpc.GetSchema, 1, StatusCode.Unauthenticated);
            _server.Topic("/event/Test__e").Event(new byte[] { 2 }, new byte[] { 1 }, SchemaId);
            await using var client = CreateClient(new ScriptedProvider(force => force ? throw expected : Auth()));
            await using var events = client
                .SubscribeAsync("/event/Test__e", ReplayPreset.Latest, null, Token)
                .GetAsyncEnumerator(Token);

            var actual = await Assert.ThrowsAsync<FormatException>(() => events.MoveNextAsync().AsTask());

            Assert.Same(expected, actual);
            Assert.Equal(1, _server.CallCount(FakeRpc.GetSchema));
        }

        [Fact]
        public async Task A_Provider_Error_During_A_Managed_Schema_Lookup_Surfaces_Unchanged()
        {
            var expected = new FormatException("provider broke");
            _server.FailNextCalls(FakeRpc.GetSchema, 1, StatusCode.Unauthenticated);
            _server.Managed("sub").Event(new byte[] { 2 }, new byte[] { 1 }, SchemaId);
            await using var client = CreateClient(new ScriptedProvider(force => force ? throw expected : Auth()));
            await using var events = client.ManagedSubscribeAsync("sub", Token).GetAsyncEnumerator(Token);

            var actual = await Assert.ThrowsAsync<FormatException>(() => events.MoveNextAsync().AsTask());

            Assert.Same(expected, actual);
            Assert.Equal(1, _server.CallCount(FakeRpc.GetSchema));
        }

        [Fact]
        public async Task A_Managed_Event_Without_A_Schema_Id_Ends_The_Stream()
        {
            _server.Managed("sub").Event(new byte[] { 2 }, new byte[] { 1 }, string.Empty, "no-schema");
            await using var client = CreateClient(new ScriptedProvider(_ => Auth()));
            await using var events = client.ManagedSubscribeAsync("sub", Token).GetAsyncEnumerator(Token);

            var error = await Assert.ThrowsAsync<PubSubException>(() => events.MoveNextAsync().AsTask());

            Assert.Equal((int)StatusCode.Internal, error.StatusCode);
            Assert.Contains("no-schema", error.Message);
            Assert.Equal("The event has no schema ID.", error.InnerException.Message);
            Assert.Equal(0, _server.CallCount(FakeRpc.GetSchema));
        }

        private static PubSubAuth Auth() => new PubSubAuth("token", "https://instance.example", "org-1");

        private PubSubClient CreateClient(IPubSubAuthProvider provider) =>
            new PubSubClient(
                new PubSubClientOptions { Endpoint = _server.Endpoint, HttpHandler = _server.HttpHandler },
                provider)
            {
                BackoffDelay = (_, _) => Task.CompletedTask,
            };

        private sealed class ScriptedProvider : IPubSubAuthProvider
        {
            private readonly Func<bool, PubSubAuth> _next;

            public ScriptedProvider(Func<bool, PubSubAuth> next)
            {
                _next = next;
            }

            public ValueTask<PubSubAuth> GetAuthAsync(bool forceRefresh, CancellationToken cancellationToken) =>
                ValueTask.FromResult(_next(forceRefresh));
        }
    }
}
