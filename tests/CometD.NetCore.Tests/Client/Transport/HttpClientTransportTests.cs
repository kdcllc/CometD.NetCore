using System;
using System.Collections.Specialized;
using System.Linq;
using System.Net;

using CometD.NetCore.Client.Transport;
using CometD.NetCore.Tests.TestInfrastructure;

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
        public void Constructor_NullHeaders_Throws()
        {
            // CHARACTERIZATION: suspected bug — a null headers collection is not tolerated by the constructor
            Assert.Throws<ArgumentNullException>(() => new LongPollingTransport(null, null));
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
        public void Send_WithoutCookieCollection_Throws()
        {
            using var server = StartServer();
            var transport = new LongPollingTransport(null, new NameValueCollection()) { Url = server.Url };
            transport.Init();

            // CHARACTERIZATION: suspected bug — Send requires SetCookieCollection to have been called
            Assert.Throws<ArgumentNullException>(() => Send(transport, Message("/meta/handshake")));
            Assert.Empty(server.Requests);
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
