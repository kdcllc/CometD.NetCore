using System;
using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Linq;
using System.Net;

using CometD.NetCore.Client.Transport;
using CometD.NetCore.Tests.TestInfrastructure;

using Microsoft.Extensions.Logging;

using Xunit;

using static CometD.NetCore.Tests.Client.Transport.TransportTestKit;

namespace CometD.NetCore.Tests.Client.Transport
{
    public class HttpClientTransportTests
    {
        [Fact]
        public void ConstructorHeaders_ArriveAtServer()
        {
            using var server = StartServer();
            var headers = new NameValueCollection { { "Authorization", "OAuth token-1" }, { "X-Custom", "v" } };
            var transport = Create(server.Url, headers: headers);

            var request = Exchange(server, transport);

            Assert.Equal("OAuth token-1", request.Headers["Authorization"]);
            Assert.Equal("v", request.Headers["X-Custom"]);
        }

        [Fact]
        public void Constructor_NullHeaders_SendsNoCustomHeaders()
        {
            using var server = StartServer();

            // FIXED (B40): a null headers collection is accepted
            var transport = new LongPollingTransport(null, null) { Url = server.Url };
            transport.Init();

            Assert.Null(Exchange(server, transport).Headers["Authorization"]);
        }

        [Fact]
        public void SetHeader_ReplacesExistingValue()
        {
            using var server = StartServer();
            var headers = new NameValueCollection { { "Authorization", "OAuth token-1" }, { "X-Custom", "v" } };
            var transport = Create(server.Url, headers: headers);
            Exchange(server, transport);

            transport.SetHeader("Authorization", "Bearer token-2");
            var request = Exchange(server, transport);

            Assert.Equal("Bearer token-2", request.Headers["Authorization"]);
            Assert.Equal("v", request.Headers["X-Custom"]);
        }

        [Fact]
        public void SetHeader_WhileSending_KeepsEveryRequestComplete()
        {
            using var server = StartServer();
            var transport = Create(server.Url, headers: new NameValueCollection { { "Authorization", "t" } });
            var listeners = Enumerable.Range(0, 20)
                .Select(i =>
                {
                    var listener = Send(transport, Message("/meta/subscribe", i.ToString()));
                    transport.SetHeader("X-Extra-" + i, "v");
                    transport.SetHeader("Authorization", "t");
                    return listener;
                })
                .ToList();

            Assert.All(listeners, l => Assert.Equal("OnMessages", l.Wait().Callback));
            Assert.All(server.Requests, r => Assert.Equal("t", r.Headers["Authorization"]));
        }

        [Fact]
        public void SetHeaderCollection_ReplacesConstructorHeaders()
        {
            using var server = StartServer();
            var transport = Create(server.Url, headers: new NameValueCollection { { "X-Old", "1" } });
            transport.SetHeaderCollection(new WebHeaderCollection { { "X-New", "2" } });

            var request = Exchange(server, transport);

            Assert.Equal("2", request.Headers["X-New"]);
            Assert.Null(request.Headers["X-Old"]);
        }

        [Fact]
        public void SetHeader_AfterNullHeaderCollection_SendsTheHeader()
        {
            using var server = StartServer();
            var transport = Create(server.Url, headers: new NameValueCollection { { "X-Old", "1" } });
            transport.SetHeaderCollection(null);
            Assert.Null(Exchange(server, transport).Headers["X-Old"]);

            transport.SetHeader("Authorization", "Bearer placeholder");
            var request = Exchange(server, transport);

            Assert.Equal("Bearer placeholder", request.Headers["Authorization"]);
            Assert.Null(request.Headers["X-Old"]);
        }

        [Fact]
        public void SetCookieCollection_CookiesArriveAtServer()
        {
            using var server = StartServer();
            var transport = Create(server.Url);
            transport.SetCookieCollection(new CookieCollection { new Cookie("sid", "abc", "/", "127.0.0.1") });

            var request = Exchange(server, transport);

            var cookie = Assert.Single(request.Cookies);
            Assert.Equal("sid", cookie.Name);
            Assert.Equal("abc", cookie.Value);
        }

        [Fact]
        public void AddCookie_ArrivesOnTheNextRequest()
        {
            using var server = StartServer();
            var transport = new ExposedTransport { Url = server.Url };
            transport.SetCookieCollection(new CookieCollection());
            transport.Init();
            Assert.Empty(Exchange(server, transport).Cookies);

            transport.Add(new Cookie("added", "yes", "/", "127.0.0.1"));
            var listener = Send(transport, Message("/meta/connect", "2"));
            listener.Wait();

            var cookie = Assert.Single(server.Requests.Last().Cookies);
            Assert.Equal("added", cookie.Name);
            Assert.Equal("yes", cookie.Value);
        }

        [Fact]
        public void AddCookie_WithoutCookieCollection_IsSilentlyDropped()
        {
            var transport = new ExposedTransport();

            transport.Add(new Cookie("a", "b", "/", "127.0.0.1"));

            Assert.Null(transport.Cookies);
        }

        [Fact]
        public void Send_WithoutCookieCollection_SendsNoCookies()
        {
            using var server = StartServer();
            server.Responder = _ => new ServerReply { SetCookies = { "a=b; Path=/" } };
            var transport = new LongPollingTransport(null, new NameValueCollection()) { Url = server.Url };
            transport.Init();

            // FIXED (B6): Send works when SetCookieCollection was never called
            Assert.Equal("OnMessages", Send(transport, Message("/meta/handshake")).Wait().Callback);

            Assert.Empty(Assert.Single(server.Requests).Cookies);
        }

        [Fact]
        public void Send_CookieWithoutDomain_IsSent()
        {
            using var server = StartServer();
            var transport = Create(server.Url);
            transport.SetCookieCollection(new CookieCollection { new Cookie("a", "1", null, null) });

            // FIXED (B68): a cookie with an empty domain is sent for the request URI
            var cookie = Assert.Single(Exchange(server, transport).Cookies);

            Assert.Equal("a", cookie.Name);
            Assert.Equal("1", cookie.Value);
        }

        [Fact]
        public void Send_CookieForAnotherDomain_IsNotSent()
        {
            using var server = StartServer();
            var transport = Create(server.Url);
            transport.SetCookieCollection(new CookieCollection { new Cookie("other", "1", "/", "example.com") });

            Assert.Empty(Exchange(server, transport).Cookies);
        }

        [Fact]
        public void SetCookieResponseHeader_IsStoredInTheSharedCollection()
        {
            using var server = StartServer();
            server.Responder = _ => new ServerReply { SetCookies = { "BAYEUX_BROWSER=xyz; Path=/", "second=2; Path=/" } };
            var cookies = new CookieCollection();
            var transport = Create(server.Url);
            transport.SetCookieCollection(cookies);

            Exchange(server, transport);

            Assert.Equal("xyz", cookies["BAYEUX_BROWSER"]?.Value);
            Assert.Equal("2", cookies["second"]?.Value);
        }

        [Fact]
        public void Logger_IsPerInstance()
        {
            using var server = StartServer();
            var first = new ListLogger();
            var transport = new LongPollingTransport(null, new NameValueCollection(), first) { Url = server.Url };
            var second = new ListLogger();
            _ = new LongPollingTransport(null, new NameValueCollection(), second);

            // FIXED (B7): a later instance does not take over the logger of an earlier one
            Exchange(server, transport);

            Assert.NotEmpty(first.Entries);
            Assert.Empty(second.Entries);
        }

        private static FakeBayeuxServer StartServer()
        {
            var server = new FakeBayeuxServer { ConnectHold = TimeSpan.Zero };
            server.Start();
            return server;
        }

        private static RecordedRequest Exchange(FakeBayeuxServer server, LongPollingTransport transport)
        {
            Assert.Equal("OnMessages", Send(transport, Message("/meta/handshake")).Wait().Callback);
            return server.Requests.Last();
        }

        private sealed class ListLogger : ILogger
        {
            public ConcurrentQueue<string> Entries { get; } = new ConcurrentQueue<string>();

            public IDisposable BeginScope<TState>(TState state) => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
                => Entries.Enqueue(formatter(state, exception));
        }

        private sealed class ExposedTransport : LongPollingTransport
        {
            public ExposedTransport()
                : base(null, new NameValueCollection())
            {
            }

            public CookieCollection Cookies => GetCookieCollection();

            public void Add(Cookie cookie) => AddCookie(cookie);
        }
    }
}
