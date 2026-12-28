using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Proto = Eventbus.V1;

namespace CometD.NetCore.PubSub.Tests.Fakes
{
    /// <summary>
    /// A scriptable, in-memory Pub/Sub API server. It opens no network port.
    /// </summary>
    internal sealed class FakePubSubServer : IAsyncDisposable
    {
        private readonly object _gate = new object();
        private readonly List<RecordedCall> _calls = new List<RecordedCall>();
        private readonly List<Proto.FetchRequest> _fetchRequests = new List<Proto.FetchRequest>();
        private readonly List<Proto.PublishRequest> _publishRequests = new List<Proto.PublishRequest>();
        private readonly List<Proto.ManagedFetchRequest> _managedRequests = new List<Proto.ManagedFetchRequest>();
        private readonly Dictionary<(FakeRpc Rpc, int Call), Status> _failures = new Dictionary<(FakeRpc Rpc, int Call), Status>();
        private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();
        private WebApplication _app;
        private long _published;

        private FakePubSubServer()
        {
        }

        public Uri Endpoint { get; } = new Uri("http://localhost");

        public HttpMessageHandler HttpHandler { get; private set; }

        public ConcurrentDictionary<string, Proto.TopicInfo> Topics { get; } = new ConcurrentDictionary<string, Proto.TopicInfo>();

        public ConcurrentDictionary<string, string> Schemas { get; } = new ConcurrentDictionary<string, string>();

        /// <summary>Gets the responses Publish returns, in order; when empty every event succeeds.</summary>
        public ConcurrentQueue<Proto.PublishResponse> PublishResponses { get; } = new ConcurrentQueue<Proto.PublishResponse>();

        /// <summary>Gets or sets the error message put on every CommitReplayResponse; null means success.</summary>
        public string CommitError { get; set; }

        public Func<Proto.TopicRequest, ServerCallContext, Task<Proto.TopicInfo>> GetTopicHandler { get; set; }

        public Func<Proto.SchemaRequest, ServerCallContext, Task<Proto.SchemaInfo>> GetSchemaHandler { get; set; }

        public Func<Proto.PublishRequest, ServerCallContext, Task<Proto.PublishResponse>> PublishHandler { get; set; }

        public Func<IAsyncStreamReader<Proto.FetchRequest>, IServerStreamWriter<Proto.FetchResponse>, ServerCallContext, Task> SubscribeHandler { get; set; }

        public Func<IAsyncStreamReader<Proto.ManagedFetchRequest>, IServerStreamWriter<Proto.ManagedFetchResponse>, ServerCallContext, Task> ManagedSubscribeHandler { get; set; }

        public IReadOnlyList<RecordedCall> Calls => Snapshot(_calls);

        public IReadOnlyList<Proto.FetchRequest> FetchRequests => Snapshot(_fetchRequests);

        public IReadOnlyList<Proto.PublishRequest> PublishRequests => Snapshot(_publishRequests);

        public IReadOnlyList<Proto.ManagedFetchRequest> ManagedFetchRequests => Snapshot(_managedRequests);

        internal CancellationToken Shutdown => _shutdown.Token;

        private ConcurrentDictionary<string, StreamScript> TopicScripts { get; } = new ConcurrentDictionary<string, StreamScript>();

        private ConcurrentDictionary<string, StreamScript> ManagedScripts { get; } = new ConcurrentDictionary<string, StreamScript>();

        public static async Task<FakePubSubServer> StartAsync()
        {
            var server = new FakePubSubServer();
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();
            builder.Services.AddGrpc();
            builder.Services.AddSingleton(server);

            server._app = builder.Build();
            server._app.MapGrpcService<FakePubSubService>();
            await server._app.StartAsync();
            server.HttpHandler = server._app.GetTestServer().CreateHandler();
            return server;
        }

        public void AddTopic(string topic, string schemaId, string schemaJson, bool canPublish = true, bool canSubscribe = true)
        {
            Topics[topic] = new Proto.TopicInfo
            {
                TopicName = topic,
                SchemaId = schemaId,
                CanPublish = canPublish,
                CanSubscribe = canSubscribe,
            };
            Schemas[schemaId] = schemaJson;
        }

        public StreamScript Topic(string topic) => TopicScripts.GetOrAdd(topic, _ => new StreamScript());

        /// <summary>Gets the script of a managed subscription, keyed by the ID or developer name the client sends.</summary>
        public StreamScript Managed(string subscription) => ManagedScripts.GetOrAdd(subscription, _ => new StreamScript());

        public int CallCount(FakeRpc rpc)
        {
            lock (_gate)
            {
                return _calls.FindAll(c => c.Rpc == rpc).Count;
            }
        }

        /// <summary>Fails the Nth (1-based) call of an RPC. Streams fail after their first request is recorded.</summary>
        public void FailCall(FakeRpc rpc, int call, StatusCode code, string detail = "scripted failure")
        {
            lock (_gate)
            {
                _failures[(rpc, call)] = new Status(code, detail);
            }
        }

        /// <summary>Fails the next <paramref name="count"/> calls of an RPC.</summary>
        public void FailNextCalls(FakeRpc rpc, int count, StatusCode code, string detail = "scripted failure")
        {
            var made = CallCount(rpc);
            for (var i = 1; i <= count; i++)
            {
                FailCall(rpc, made + i, code, detail);
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _shutdown.CancelAsync();
            HttpHandler?.Dispose();
            await _app.DisposeAsync();
            _shutdown.Dispose();
        }

        /// <summary>Returns the next publish replay ID; unique across the calls to this server.</summary>
        internal long NextReplayId() => Interlocked.Increment(ref _published);

        /// <summary>Records the call and returns the scripted failure for it, if any.</summary>
        internal Status? Begin(FakeRpc rpc, ServerCallContext context)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in context.RequestHeaders)
            {
                if (!entry.IsBinary)
                {
                    headers[entry.Key] = entry.Value;
                }
            }

            lock (_gate)
            {
                _calls.Add(new RecordedCall(rpc, headers));
                var call = _calls.FindAll(c => c.Rpc == rpc).Count;
                return _failures.TryGetValue((rpc, call), out var status) ? status : null;
            }
        }

        internal void Record(object request)
        {
            lock (_gate)
            {
                switch (request)
                {
                    case Proto.FetchRequest fetch:
                        _fetchRequests.Add(fetch);
                        break;
                    case Proto.PublishRequest publish:
                        _publishRequests.Add(publish);
                        break;
                    case Proto.ManagedFetchRequest managed:
                        _managedRequests.Add(managed);
                        break;
                }
            }
        }

        private IReadOnlyList<T> Snapshot<T>(List<T> list)
        {
            lock (_gate)
            {
                return list.ToArray();
            }
        }
    }
}
