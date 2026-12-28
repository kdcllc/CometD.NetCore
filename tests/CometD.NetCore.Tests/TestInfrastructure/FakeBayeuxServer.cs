using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using CometD.NetCore.Bayeux;

using Newtonsoft.Json;

using Xunit;

namespace CometD.NetCore.Tests.TestInfrastructure
{
    /// <summary>In-process Bayeux HTTP server bound to the loopback address.</summary>
    public sealed class FakeBayeuxServer : IDisposable
    {
        // Private serializer: JsonSerializer.Create does not merge JsonConvert.DefaultSettings, so the fake server stays honest.
        private static readonly JsonSerializer Plain = JsonSerializer.Create(new JsonSerializerSettings());

        private static string PlainSerialize(object value)
        {
            var sw = new StringWriter();
            Plain.Serialize(sw, value);
            return sw.ToString();
        }

        private readonly HttpListener _listener = new HttpListener();
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly ConcurrentQueue<RecordedRequest> _requests = new ConcurrentQueue<RecordedRequest>();
        private readonly ConcurrentQueue<IDictionary<string, object>> _events = new ConcurrentQueue<IDictionary<string, object>>();
        private readonly ConcurrentDictionary<string, Func<RecordedRequest, ServerReply>> _handlers = new ConcurrentDictionary<string, Func<RecordedRequest, ServerReply>>();
        private int _disposed;

        /// <summary>Reserves a free loopback port; call <see cref="Start"/> to listen.</summary>
        public FakeBayeuxServer()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            Url = $"http://127.0.0.1:{port}/cometd/";
            _listener.Prefixes.Add(Url);
        }

        /// <summary>Endpoint URL, ending with /cometd/.</summary>
        public string Url { get; }

        /// <summary>Client id handed out on handshake.</summary>
        public string ClientId { get; set; } = BayeuxMessages.DefaultClientId;

        /// <summary>Time a /meta/connect is held before the response is written.</summary>
        public TimeSpan ConnectHold { get; set; } = TimeSpan.FromMilliseconds(50);

        /// <summary>advice.timeout (ms) in default connect replies.</summary>
        public int ConnectTimeout { get; set; } = 30000;

        /// <summary>Override for any request; return null for the default behavior.</summary>
        public Func<RecordedRequest, ServerReply> Responder { get; set; }

        /// <summary>Snapshot of all requests in arrival order.</summary>
        public IReadOnlyList<RecordedRequest> Requests => _requests.ToArray();

        /// <summary>Overrides the reply for requests whose first message is on <paramref name="channel"/>; takes precedence over <see cref="Responder"/>.</summary>
        public void On(string channel, Func<RecordedRequest, ServerReply> handler) => _handlers[channel] = handler;

        /// <summary>Queues a data event delivered with the next /meta/connect response that has no raw body and a 200 status.</summary>
        public void EnqueueEvent(string channel, object data) => _events.Enqueue(BayeuxMessages.Event(channel, data));

        /// <summary>Starts listening.</summary>
        public void Start()
        {
            _listener.Start();
            _ = Task.Run(AcceptLoopAsync);
        }

        /// <summary>Returns the first recorded request (past or future) matching the predicate; fails the test on timeout.</summary>
        public RecordedRequest WaitForRequest(Func<RecordedRequest, bool> predicate, TimeSpan timeout)
        {
            RecordedRequest match = null;
            Eventually.True(
                () => (match = _requests.FirstOrDefault(predicate)) != null,
                $"no matching request reached {Url}; received: [{string.Join(", ", _requests.Select(r => r.Path))}]",
                timeout);
            return match;
        }

        /// <summary>Stops the listener; safe to call more than once.</summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _stop.Cancel();
            try
            {
                _listener.Close();
            }
            catch (Exception e) when (e is ObjectDisposedException || e is HttpListenerException || e is SocketException)
            {
                // already torn down
            }
        }

        private async Task AcceptLoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception e) when (e is ObjectDisposedException || e is HttpListenerException || e is InvalidOperationException)
                {
                    return;
                }

                _ = Task.Run(() => HandleAsync(context));
            }
        }

        private async Task HandleAsync(HttpListenerContext context)
        {
            try
            {
                var request = await RecordAsync(context.Request);
                var channel = request.Messages.Count > 0 && request.Messages[0].TryGetValue(MessageFields.CHANNEL_FIELD, out var value)
                    ? value as string
                    : null;

                ServerReply reply = null;
                if (channel != null && _handlers.TryGetValue(channel, out var handler))
                {
                    reply = handler(request);
                }

                reply ??= Responder?.Invoke(request);
                reply ??= new ServerReply
                {
                    Messages = request.Messages
                        .Select(m => (IDictionary<string, object>)BayeuxMessages.SuccessReplyTo(m, ClientId, ConnectTimeout))
                        .ToList(),
                };

                var connect = request.HasChannel(ChannelFields.META_CONNECT);
                var delay = reply.Delay ?? (connect ? ConnectHold : TimeSpan.Zero);
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, _stop.Token);
                }

                await WriteAsync(context.Response, reply, connect);
            }
            catch (Exception e) when (e is OperationCanceledException || e is ObjectDisposedException || e is HttpListenerException || e is IOException)
            {
                // server stopped or client went away
            }
            catch (Exception)
            {
                // a throwing handler surfaces to the client as a server error instead of a hang
                context.Response.StatusCode = 500;
                context.Response.Close();
            }
        }

        private async Task<RecordedRequest> RecordAsync(HttpListenerRequest request)
        {
            string body;
            using (var reader = new StreamReader(request.InputStream, Encoding.UTF8))
            {
                body = await reader.ReadToEndAsync();
            }

            List<IDictionary<string, object>> messages = null;
            try
            {
                messages = Plain.Deserialize<List<Dictionary<string, object>>>(new JsonTextReader(new StringReader(body)))?
                    .Cast<IDictionary<string, object>>()
                    .ToList();
            }
            catch (JsonException)
            {
                // recorded as raw body only
            }

            var recorded = new RecordedRequest
            {
                Path = request.Url.AbsolutePath,
                Method = request.HttpMethod,
                Headers = new NameValueCollection(request.Headers),
                Cookies = request.Cookies.Cast<Cookie>().ToList(),
                Body = body,
                Messages = messages ?? new List<IDictionary<string, object>>(),
            };
            _requests.Enqueue(recorded);
            return recorded;
        }

        private async Task WriteAsync(HttpListenerResponse response, ServerReply reply, bool connect)
        {
            var body = reply.RawBody;
            if (body == null)
            {
                var messages = new List<IDictionary<string, object>>();
                if (connect && reply.StatusCode == 200)
                {
                    while (_events.TryDequeue(out var queued))
                    {
                        messages.Add(queued);
                    }
                }

                messages.AddRange(reply.Messages);
                body = PlainSerialize(messages);
            }

            var bytes = Encoding.UTF8.GetBytes(body);
            response.StatusCode = reply.StatusCode;
            response.ContentType = "application/json;charset=UTF-8";
            foreach (var cookie in reply.SetCookies)
            {
                response.AppendHeader("Set-Cookie", cookie);
            }

            response.ContentLength64 = bytes.Length;
            await response.OutputStream.WriteAsync(bytes, _stop.Token);
            response.Close();
        }
    }
}
