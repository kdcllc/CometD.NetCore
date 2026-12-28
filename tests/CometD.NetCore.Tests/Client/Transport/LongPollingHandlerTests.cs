using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using CometD.NetCore.Client.Transport;
using CometD.NetCore.Tests.Client.BayeuxClientTests;
using CometD.NetCore.Tests.TestInfrastructure;

using Xunit;

using static CometD.NetCore.Tests.Client.Transport.TransportTestKit;

using State = CometD.NetCore.Client.BayeuxClient.State;

namespace CometD.NetCore.Tests.Client.Transport
{
    public class LongPollingHandlerTests : ClientTestBase
    {
        [Fact]
        public void HandlerConstructor_SendsThroughHandler_AndDoesNotDisposeIt()
        {
            var handler = new RecordingHandler();
            var transport = Create(handler);

            Assert.Equal("OnMessages", Send(transport, Message("/meta/handshake")).Wait().Callback);
            transport.Dispose();

            Assert.Equal(1, handler.Calls);
            Assert.False(handler.Disposed);
        }

        [Fact]
        public void HandlerConstructor_TurnsOffHandlerCookies()
        {
            using var handler = new HttpClientHandler();
            using var transport = new LongPollingTransport(null, null, handler);

            Assert.False(handler.UseCookies);
        }

        [Theory]
        [InlineData(120000, 120000)]
        [InlineData(119999, 124999)]
        [InlineData(110000, 115000)]
        [InlineData(300000, 300000)]
        public void Send_LongTimeout_BoundsRequestWithItsOwnValue(int requested, int expected)
        {
            using var transport = Create(new RecordingHandler());
            var listener = new CapturingListener();

            transport.Send(listener, new[] { Message("/meta/handshake") }, requested);
            listener.Wait();

            // FIXED (B43): the Send timeout, not HttpClient's 100 s default, bounds the request
            var seam = typeof(LongPollingTransport).GetProperty("LastRequestTimeout", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.Equal(TimeSpan.FromMilliseconds(expected), seam.GetValue(transport));
            var client = (HttpClient)typeof(LongPollingTransport)
                .GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                .Single(f => f.FieldType == typeof(HttpClient))
                .GetValue(transport);
            Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
        }

        [Fact]
        public void Send_ShortTimeout_CancelsTheRequest()
        {
            var handler = new RecordingHandler { Hang = true };
            var options = new Dictionary<string, object> { { ClientTransport.MAX_NETWORK_DELAY_OPTION, 100 } };
            using var transport = Create(handler, options);
            var listener = new CapturingListener();

            transport.Send(listener, new[] { Message("/meta/handshake") }, 200);

            // FIXED (B43): the short timeout cancels the request and surfaces as OnException
            Eventually.True(() => listener.Outcomes.Count == 1, "not timed out", TimeSpan.FromSeconds(2));
            var error = Assert.IsType<WebException>(listener.Outcomes[0].Error);
            Assert.Equal(WebExceptionStatus.Timeout, error.Status);
            Assert.True(Assert.Single(handler.Tokens).IsCancellationRequested);
        }

        [Fact]
        public void Abort_ThenHandshake_Connects()
        {
            using var server = new FakeBayeuxServer();
            server.Start();
            var transport = new LongPollingTransport(null, new NameValueCollection());
            var client = Track(new TestClient(server.Url, transport));
            client.Handshake();
            Reach(client, State.CONNECTED);

            client.Abort();
            Reach(client, State.DISCONNECTED);
            client.Handshake();

            Reach(client, State.CONNECTED);
        }

        private static LongPollingTransport Create(HttpMessageHandler handler, IDictionary<string, object> options = null)
        {
            var transport = new LongPollingTransport(options, new NameValueCollection(), handler)
            {
                Url = "http://127.0.0.1:1/cometd/",
            };
            transport.Init();
            return transport;
        }

        private sealed class RecordingHandler : HttpMessageHandler
        {
            private int _calls;

            public int Calls => _calls;

            public bool Disposed { get; private set; }

            public bool Hang { get; set; }

            public ConcurrentQueue<CancellationToken> Tokens { get; } = new ConcurrentQueue<CancellationToken>();

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref _calls);
                Tokens.Enqueue(cancellationToken);
                if (Hang)
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("[]", Encoding.UTF8, "application/json"),
                };
            }

            protected override void Dispose(bool disposing)
            {
                Disposed = true;
                base.Dispose(disposing);
            }
        }
    }
}
