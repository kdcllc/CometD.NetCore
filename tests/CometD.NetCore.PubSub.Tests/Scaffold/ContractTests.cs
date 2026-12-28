using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CometD.NetCore.PubSub.Tests.Scaffold
{
    public class ContractTests
    {
        [Fact]
        public async Task InMemoryReplayIdStore_RoundTrips_A_Private_Copy()
        {
            var store = new InMemoryReplayIdStore();
            var buffer = new byte[] { 1, 2 };

            Assert.False((await store.GetAsync("t", CancellationToken.None)).HasValue);
            await store.SetAsync("t", buffer, CancellationToken.None);
            buffer[0] = 99;
            Assert.Equal(new byte[] { 1, 2 }, (await store.GetAsync("t", CancellationToken.None)).Value.ToArray());

            await store.SetAsync("t", new byte[] { 3 }, CancellationToken.None);
            Assert.Equal(new byte[] { 3 }, (await store.GetAsync("t", CancellationToken.None)).Value.ToArray());

            var cancelled = new CancellationToken(true);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.GetAsync("t", cancelled));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.SetAsync("t", buffer, cancelled));
        }

        [Fact]
        public async Task InMemoryReplayIdStore_Is_Safe_Under_Concurrent_Use()
        {
            var store = new InMemoryReplayIdStore();

            await Task.WhenAll(Enumerable.Range(0, 500).Select(i => Task.Run(async () =>
            {
                await store.SetAsync($"t{i}", BitConverter.GetBytes(i), CancellationToken.None);
                await store.SetAsync("shared", BitConverter.GetBytes(i), CancellationToken.None);
            })));

            for (var i = 0; i < 500; i++)
            {
                var stored = await store.GetAsync($"t{i}", CancellationToken.None);
                Assert.Equal(i, BitConverter.ToInt32(stored.Value.Span));
            }

            Assert.True((await store.GetAsync("shared", CancellationToken.None)).HasValue);
        }

        [Fact]
        public void PubSubAuth_Requires_Every_Value_And_Hides_The_Token()
        {
            Assert.Equal("accessToken", Assert.Throws<ArgumentException>(() => new PubSubAuth(" ", "u", "o")).ParamName);
            Assert.Equal("instanceUrl", Assert.Throws<ArgumentException>(() => new PubSubAuth("a", null, "o")).ParamName);
            Assert.Equal("tenantId", Assert.Throws<ArgumentException>(() => new PubSubAuth("a", "u", string.Empty)).ParamName);

            var auth = new PubSubAuth("secret-token", "https://x", "org");

            Assert.Equal("secret-token", auth.AccessToken);
            Assert.DoesNotContain("secret-token", auth.ToString(), StringComparison.Ordinal);
            Assert.Contains("org", auth.ToString(), StringComparison.Ordinal);
        }

        [Fact]
        public void Options_Have_The_Documented_Defaults_And_Clamp_BatchSize()
        {
            var options = new PubSubClientOptions();

            Assert.Equal(new Uri("https://api.pubsub.salesforce.com:7443"), options.Endpoint);
            Assert.Equal(100, options.BatchSize);
            Assert.Equal(3, options.MaxAuthRefreshAttempts);
            Assert.Equal(InvalidReplayIdPolicy.FallbackToLatest, options.InvalidReplayIdPolicy);
            Assert.IsType<InMemoryReplayIdStore>(options.ReplayIdStore);
            Assert.Null(options.HttpHandler);
            Assert.NotNull(options.Logger);

            foreach (var (set, expected) in new[] { (0, 1), (1, 1), (100, 100), (101, 100) })
            {
                options.BatchSize = set;
                Assert.Equal(expected, options.BatchSize);
            }
        }

        [Fact]
        public async Task Events_Default_Cdc_Lists_To_Empty_And_Commit_Through_The_Delegate()
        {
            var fields = new Dictionary<string, object> { ["a"] = 1 };
            var seen = CancellationToken.None;
            using var source = new CancellationTokenSource();
            var managed = new ManagedPubSubEvent(
                "t",
                "id",
                new byte[] { 1 },
                "s",
                new byte[] { 2 },
                fields,
                null,
                null,
                null,
                token =>
                {
                    seen = token;
                    return Task.CompletedTask;
                });

            await managed.CommitAsync(source.Token);

            Assert.Equal(source.Token, seen);
            Assert.Empty(managed.ChangedFields);
            Assert.Empty(managed.NulledFields);
            Assert.Empty(managed.DiffFields);
            Assert.Equal(("t", "id", "s"), (managed.Topic, managed.EventId, managed.SchemaId));
            Assert.Equal(1, managed.ReplayId.Span[0]);
            Assert.Equal(2, managed.Payload.Span[0]);
            Assert.Same(fields, managed.Fields);

            var cdc = new PubSubEvent("t", "id", default, "s", default, fields, new[] { "c" }, new[] { "n" }, new[] { "d" });
            Assert.Equal(new[] { "c", "n", "d" }, new[] { cdc.ChangedFields[0], cdc.NulledFields[0], cdc.DiffFields[0] });
        }

        [Fact]
        public void Result_Types_Expose_Their_Values()
        {
            var ok = new PublishResult(new byte[] { 1 }, "k", null);
            var failed = new PublishResult(default, "k", "boom");
            var topic = new TopicInfo("t", "s", true, false);
            var error = new PubSubException("m", 16, "d");

            Assert.True(ok.IsSuccess);
            Assert.False(failed.IsSuccess);
            Assert.Equal(("k", "boom", 1), (failed.CorrelationKey, failed.Error, ok.ReplayId.Length));
            Assert.Equal(("t", "s", true, false), (topic.TopicName, topic.SchemaId, topic.CanPublish, topic.CanSubscribe));
            Assert.Equal(("m", 16, "d"), (error.Message, error.StatusCode, error.Detail));
        }
    }
}
