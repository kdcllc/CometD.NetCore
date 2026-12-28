using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using CometD.NetCore.Client.Transport;

using Microsoft.Extensions.Logging;

using Xunit;

using static CometD.NetCore.Tests.Client.Transport.TransportTestKit;

namespace CometD.NetCore.Tests.Client.Transport
{
    public class LongPollingRedirectTests
    {
        private const string Reply = "[{\"channel\":\"/meta/handshake\",\"successful\":true,\"id\":\"target\"}]";

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CrossHostRedirect_DoesNotForwardCredentials(bool suppliedSocketsHandler)
        {
            using var target = new Loopback("localhost", context => Respond(context, 200, Reply));
            using var source = new Loopback("127.0.0.1", context => Redirect(context, 307, target.Url));
            using var handler = suppliedSocketsHandler ? new SocketsHttpHandler() : null;
            using var transport = Create(source.Url, handler);

            var outcome = Send(transport, Message("/meta/handshake")).Wait();

            Assert.Equal("OnMessages", outcome.Callback);
            Assert.Equal("target", Assert.Single(outcome.Messages).Id);
            var first = Assert.Single(source.Requests);
            Assert.Contains("sid=secret", first.Headers["Cookie"]);
            var second = Assert.Single(target.Requests);
            Assert.Null(second.Headers["Cookie"]);
            Assert.Null(second.Headers["Authorization"]);
            Assert.Null(second.Headers["X-Authorization"]);
            Assert.Equal("v", second.Headers["X-Custom"]);
            Assert.Equal("POST", second.Method);
            Assert.Equal(first.Body, second.Body);
        }

        [Fact]
        public void CrossHostRedirect_SendsTheCookiesOfTheTargetHost()
        {
            using var target = new Loopback("localhost", context => Respond(context, 200, Reply));
            using var source = new Loopback("127.0.0.1", context => Redirect(context, 307, target.Url));
            using var transport = Create(source.Url);
            transport.SetCookieCollection(new CookieCollection
            {
                new Cookie("sid", "secret", "/", "127.0.0.1"),
                new Cookie("own", "1", "/", "localhost"),
            });

            Send(transport, Message("/meta/handshake")).Wait();

            Assert.Equal("own=1", Assert.Single(target.Requests).Headers["Cookie"]);
        }

        [Theory]
        [InlineData(301)]
        [InlineData(302)]
        [InlineData(303)]
        [InlineData(307)]
        [InlineData(308)]
        public void SameHostRedirect_KeepsPostCookiesAndAuthorization(int status)
        {
            using var server = new Loopback("127.0.0.1", context =>
            {
                if (context.Request.Url.AbsolutePath == "/moved")
                {
                    Respond(context, 200, Reply);
                }
                else
                {
                    Redirect(context, status, "/moved");
                }
            });
            using var transport = Create(server.Url);

            Assert.Equal("OnMessages", Send(transport, Message("/meta/handshake")).Wait().Callback);

            var moved = server.Requests.Last();
            Assert.Equal(2, server.Requests.Count);
            Assert.Equal("POST", moved.Method);
            Assert.Equal(server.Requests.First().Body, moved.Body);
            Assert.Contains("sid=secret", moved.Headers["Cookie"]);
            Assert.Contains("a=1", moved.Headers["Cookie"]);
            Assert.Equal("Bearer token", moved.Headers["Authorization"]);
        }

        [Fact]
        public void RedirectLoop_StopsAfterFiveHops()
        {
            using var server = new Loopback("127.0.0.1", context => Redirect(context, 307, context.Request.Url.AbsolutePath));
            using var transport = Create(server.Url);

            var outcome = Send(transport, Message("/meta/handshake")).Wait();

            Assert.Equal("OnException", outcome.Callback);
            var error = Assert.IsType<WebException>(outcome.Error);
            Assert.Equal(WebExceptionStatus.ProtocolError, error.Status);
            Assert.Equal(307, (int)error.Data["StatusCode"]);
            Assert.Equal(6, server.Requests.Count);
        }

        [Fact]
        public void HttpsToHttpRedirect_IsNotFollowed()
        {
            var handler = new DowngradeHandler();
            using var transport = Create("https://127.0.0.1:1/cometd/", handler);

            var outcome = Send(transport, Message("/meta/handshake")).Wait();

            Assert.Equal("OnException", outcome.Callback);
            Assert.Equal(1, handler.Calls);
        }

        [Fact]
        public void SuppliedHandlerWithCookies_SendsOnlyTheSharedCookies()
        {
            using var server = new Loopback("127.0.0.1", context => Respond(context, 200, Reply));
            using var handler = new HttpClientHandler { UseCookies = true };
            handler.CookieContainer.Add(new Uri(server.Url), new Cookie("handler", "own"));
            using var transport = Create(server.Url, handler);

            Send(transport, Message("/meta/handshake")).Wait();

            Assert.False(handler.UseCookies);
            Assert.False(handler.AllowAutoRedirect);
            var cookie = Assert.Single(server.Requests).Headers["Cookie"];
            Assert.DoesNotContain("handler", cookie);
            Assert.Equal(cookie.IndexOf("sid=", StringComparison.Ordinal), cookie.LastIndexOf("sid=", StringComparison.Ordinal));
        }

        [Fact]
        public async Task UsedHandlerThatRedirects_GetsNoCookiesAndOneWarning()
        {
            using var target = new Loopback("localhost", context => Respond(context, 200, Reply));
            using var source = new Loopback("127.0.0.1", context => Redirect(context, 307, target.Url));
            using var handler = new HttpClientHandler();
            using (var other = new HttpClient(handler, false))
            {
                using var warmUp = await other.GetAsync(target.Url);
            }

            var logger = new WarningLogger();
            using var transport = Create(source.Url, handler, logger);

            Assert.Equal("OnMessages", Send(transport, Message("/meta/handshake")).Wait().Callback);

            Assert.Null(Assert.Single(source.Requests).Headers["Cookie"]);
            Assert.Null(target.Requests.Last().Headers["Cookie"]);
            Assert.Equal(1, logger.Warnings);
        }

        private static LongPollingTransport Create(string url, HttpMessageHandler handler = null, ILogger logger = null)
        {
            var headers = new NameValueCollection
            {
                { "Authorization", "Bearer token" }, { "X-Authorization", "secret" }, { "X-Custom", "v" },
            };
            var transport = new LongPollingTransport(null, headers, handler, logger) { Url = url };

            // "a" is set by name only, "sid" is scoped to 127.0.0.1
            transport.SetCookieCollection(new CookieCollection
            {
                new Cookie("a", "1", null, null),
                new Cookie("sid", "secret", "/", "127.0.0.1"),
            });
            transport.Init();
            return transport;
        }

        private static void Redirect(HttpListenerContext context, int status, string location)
        {
            context.Response.AddHeader("Location", location);
            Respond(context, status, string.Empty);
        }

        private static void Respond(HttpListenerContext context, int status, string body)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            context.Response.StatusCode = status;
            context.Response.ContentLength64 = bytes.Length;
            context.Response.OutputStream.Write(bytes, 0, bytes.Length);
            context.Response.Close();
        }

        private sealed class Loopback : IDisposable
        {
            private readonly HttpListener _listener = new HttpListener();

            public Loopback(string host, Action<HttpListenerContext> respond)
            {
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                var port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();

                Url = $"http://{host}:{port}/cometd/";
                _listener.Prefixes.Add($"http://{host}:{port}/");
                _listener.Start();
                _ = Task.Run(async () =>
                {
                    while (_listener.IsListening)
                    {
                        var context = await _listener.GetContextAsync();
                        using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                        Requests.Enqueue(new Recorded(
                            context.Request.HttpMethod,
                            new NameValueCollection(context.Request.Headers),
                            await reader.ReadToEndAsync()));
                        respond(context);
                    }
                });
            }

            public string Url { get; }

            public ConcurrentQueue<Recorded> Requests { get; } = new ConcurrentQueue<Recorded>();

            public void Dispose() => _listener.Close();
        }

        private sealed class Recorded
        {
            public Recorded(string method, NameValueCollection headers, string body)
            {
                Method = method;
                Headers = headers;
                Body = body;
            }

            public string Method { get; }

            public NameValueCollection Headers { get; }

            public string Body { get; }
        }

        private sealed class DowngradeHandler : HttpMessageHandler
        {
            private int _calls;

            public int Calls => _calls;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref _calls);
                var response = new HttpResponseMessage(HttpStatusCode.TemporaryRedirect);
                response.Headers.Location = new Uri("http://127.0.0.1:1/cometd/");
                return Task.FromResult(response);
            }
        }

        private sealed class WarningLogger : ILogger
        {
            private int _warnings;

            public int Warnings => _warnings;

            public IDisposable BeginScope<TState>(TState state) => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
            {
                if (logLevel == LogLevel.Warning)
                {
                    Interlocked.Increment(ref _warnings);
                }
            }
        }
    }
}
