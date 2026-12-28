using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;

using CometD.NetCore.Client.Transport;
using CometD.NetCore.Tests.TestInfrastructure;

using Microsoft.Extensions.Logging.Abstractions;

using Newtonsoft.Json.Linq;

using Xunit;

using static CometD.NetCore.Tests.Client.Transport.TransportTestKit;

namespace CometD.NetCore.Tests.Client.Transport
{
    public class LongPollingTransportTests
    {
        [Fact]
        public void Send_PostsJsonArrayAndReportsParsedReply()
        {
            using var server = StartServer();
            var transport = new LongPollingTransport(null, new NameValueCollection(), NullLogger.Instance) { Url = server.Url };
            transport.SetCookieCollection(new CookieCollection());
            transport.Init();

            var listener = Send(transport, Message("/meta/handshake", "7"));
            var outcome = listener.Wait();

            var request = Assert.Single(server.Requests);
            Assert.Equal("POST", request.Method);
            Assert.Equal("application/json;charset=UTF-8", request.Headers["Content-Type"]);
            var sent = Assert.Single(JArray.Parse(request.Body));
            Assert.Equal("/meta/handshake", (string)sent["channel"]);
            Assert.Equal("7", (string)sent["id"]);
            Assert.Equal("OnMessages", outcome.Callback);
            var reply = Assert.Single(outcome.Messages);
            Assert.True(reply.Successful);
            Assert.Equal(server.ClientId, reply.ClientId);
            Assert.Equal(1, listener.SendingCount);
        }

        [Theory]
        [InlineData("", "/meta/handshake", "/cometd/handshake")]
        [InlineData("", "/meta/connect", "/cometd/connect")]
        [InlineData("?x=1", "/meta/handshake", "/cometd/")]
        [InlineData("#frag", "/meta/handshake", "/cometd/")]
        [InlineData("", "/foo/bar", "/cometd/")]
        public void Send_SingleMessage_BuildsUrl(string suffix, string channel, string expectedPath)
        {
            using var server = StartServer();
            var transport = Create(server.Url + suffix);

            Send(transport, Message(channel)).Wait();

            Assert.Equal(expectedPath, Assert.Single(server.Requests).Path);
        }

        [Fact]
        public void Send_UrlWithoutTrailingSlash_AppendsMessageType()
        {
            using var server = StartServer();
            var transport = Create(server.Url.TrimEnd('/'));

            // The listener prefix is /cometd/, so only the appended form reaches it.
            Send(transport, Message("/meta/handshake")).Wait();

            Assert.Equal("/cometd/handshake", Assert.Single(server.Requests).Path);
        }

        [Fact]
        public void Send_WithoutInit_PostsToBaseUrl()
        {
            using var server = StartServer();
            var transport = new LongPollingTransport(null, new NameValueCollection()) { Url = server.Url };
            transport.SetCookieCollection(new CookieCollection());

            Send(transport, Message("/meta/handshake")).Wait();

            Assert.Equal("/cometd/", Assert.Single(server.Requests).Path);
        }

        [Fact]
        public void Send_Batch_PostsAllMessagesToBaseUrl()
        {
            using var server = StartServer();
            var transport = Create(server.Url);

            Send(transport, Message("/meta/subscribe", "1"), Message("/meta/subscribe", "2")).Wait();

            var request = Assert.Single(server.Requests);
            Assert.Equal("/cometd/", request.Path);
            Assert.Equal(2, request.Messages.Count);
        }

        [Fact]
        public void Send_NonAsciiContent_ArrivesIntact()
        {
            using var server = StartServer();
            var transport = Create(server.Url);
            var message = Message("/foo");
            message["data"] = "\u00e9\u00e9\u00e9";

            Send(transport, message).Wait();

            // FIXED (B5): the body is written as UTF-8 bytes with their byte length
            var body = Assert.Single(server.Requests).Body;
            var expected = Newtonsoft.Json.JsonConvert.SerializeObject(new[] { message });
            Assert.Equal(expected, body);
        }

        [Theory]
        [InlineData(401)]
        [InlineData(500)]
        public void Send_NonSuccessStatus_ReportsOnExceptionWithSentMessages(int status)
        {
            using var server = StartServer();
            server.Responder = _ => new ServerReply { StatusCode = status };
            var transport = Create(server.Url);
            var message = Message("/meta/handshake");

            var outcome = Send(transport, message).Wait();

            Assert.Equal("OnException", outcome.Callback);
            Assert.Same(message, Assert.Single(outcome.Messages));
            var error = Assert.IsType<WebException>(outcome.Error);
            Assert.Equal(WebExceptionStatus.ProtocolError, error.Status);
            Assert.Equal(status, (int)error.Data["StatusCode"]);
            AssertIdle(transport);
        }

        [Fact]
        public void Send_NothingListening_ReportsOnExceptionNotOnConnectException()
        {
            using var unstarted = new FakeBayeuxServer();
            var transport = Create(unstarted.Url);
            var message = Message("/meta/handshake");

            var outcome = Send(transport, message).Wait();

            Assert.Equal("OnException", outcome.Callback);
            Assert.Same(message, Assert.Single(outcome.Messages));
            AssertIdle(transport);
        }

        [Fact]
        public void Send_InvalidJsonReply_ReportsSentMessagesAsReceived()
        {
            using var server = StartServer();
            server.Responder = _ => new ServerReply { RawBody = "not json" };
            var transport = Create(server.Url);
            var message = Message("/meta/handshake");

            var outcome = Send(transport, message).Wait();

            // CHARACTERIZATION: suspected bug — unparsable reply echoes the request to OnMessages
            Assert.Equal("OnMessages", outcome.Callback);
            Assert.Same(message, Assert.Single(outcome.Messages));
        }

        [Fact]
        public void Send_EmptyBodyReply_ReportsEmptyMessages()
        {
            using var server = StartServer();
            server.Responder = _ => new ServerReply { RawBody = string.Empty };

            var outcome = Send(Create(server.Url), Message("/meta/handshake")).Wait();

            Assert.Equal("OnMessages", outcome.Callback);
            Assert.Empty(outcome.Messages);
        }

        [Fact]
        public void Send_ReplySlowerThanTimeout_ReportsOnException()
        {
            using var server = StartServer();
            server.Responder = _ => new ServerReply { Delay = TimeSpan.FromSeconds(10) };
            var options = new Dictionary<string, object> { { ClientTransport.MAX_NETWORK_DELAY_OPTION, 100 } };
            var transport = Create(server.Url, options);
            var message = Message("/meta/handshake");
            var listener = new CapturingListener();

            transport.Send(listener, new[] { message }, 200);
            var outcome = listener.Wait();

            Assert.Equal("OnException", outcome.Callback);
            Assert.Same(message, Assert.Single(outcome.Messages));
            Assert.IsType<WebException>(outcome.Error);
            AssertIdle(transport);
        }

        [Fact]
        public void SetCookieFromServer_IsSentBackOnNextRequest()
        {
            using var server = StartServer();
            server.On("/meta/handshake", _ => new ServerReply { SetCookies = { "BAYEUX_BROWSER=xyz; Path=/" } });
            var transport = Create(server.Url);

            Send(transport, Message("/meta/handshake")).Wait();
            Send(transport, Message("/meta/connect", "2")).Wait();

            var cookie = Assert.Single(server.Requests[1].Cookies);
            Assert.Equal("BAYEUX_BROWSER", cookie.Name);
            Assert.Equal("xyz", cookie.Value);
        }

        [Fact]
        public void Abort_PendingRequest_ReportsOnException()
        {
            using var server = StartServer();
            server.Responder = _ => new ServerReply { Delay = TimeSpan.FromSeconds(10) };
            var transport = Create(server.Url);
            var message = Message("/meta/handshake");
            var listener = Send(transport, message);
            server.WaitForRequest(r => r.HasChannel("/meta/handshake"), TimeSpan.FromSeconds(5));

            // FIXED (B35): Abort does not throw while a request is in flight
            transport.Abort();
            var outcome = listener.Wait();

            Assert.Equal("OnException", outcome.Callback);
            Assert.Same(message, Assert.Single(outcome.Messages));
            var error = Assert.IsType<WebException>(outcome.Error);
            Assert.Equal(WebExceptionStatus.RequestCanceled, error.Status);
            AssertIdle(transport);
        }

        [Fact]
        public void Abort_InFlightAndQueuedRequests_AbortsAll()
        {
            using var server = StartServer();
            server.Responder = _ => new ServerReply { Delay = TimeSpan.FromSeconds(10) };
            var transport = Create(server.Url);
            var messages = new[] { "1", "2", "3" }.Select(i => Message("/meta/subscribe", i)).ToList();
            var listeners = messages.Select(m => Send(transport, m)).ToList();
            Eventually.True(() => server.Requests.Count == 2, "two requests in flight");

            // FIXED (B35): every pending request is cancelled, the queued one included
            transport.Abort();

            for (var i = 0; i < listeners.Count; i++)
            {
                var outcome = listeners[i].Wait();
                Assert.Equal("OnException", outcome.Callback);
                Assert.Same(messages[i], Assert.Single(outcome.Messages));
            }

            AssertIdle(transport);
            Assert.Equal(2, server.Requests.Count);
        }

        [Fact]
        public void Abort_NothingPending_DoesNothing()
        {
            var transport = Create("http://127.0.0.1:1/cometd/");

            transport.Abort();

            Assert.False(transport.IsSending);
        }

        [Fact]
        public async Task IsSending_IsTrueOnlyWhileRequestsAreQueuedOrBeingWritten()
        {
            using var server = StartServer();
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            server.Responder = _ =>
            {
                release.Task.Wait(TimeSpan.FromSeconds(5));
                return null;
            };
            var transport = Create(server.Url);
            Assert.False(transport.IsSending);

            var listeners = new List<CapturingListener>();
            for (var i = 0; i < 3; i++)
            {
                listeners.Add(Send(transport, Message("/meta/subscribe", i.ToString())));
            }

            // Only two transmissions run at once, so the third is queued.
            Eventually.True(() => server.Requests.Count == 2, "two requests in flight");
            Assert.True(transport.IsSending);
            release.SetResult();
            foreach (var listener in listeners)
            {
                Assert.Equal("OnMessages", listener.Wait().Callback);
            }

            AssertIdle(transport);
            await release.Task;
        }

        [Fact]
        public void IsSending_AwaitingResponse_IsFalse()
        {
            using var server = StartServer();
            server.Responder = _ => new ServerReply { Delay = TimeSpan.FromSeconds(10) };
            var transport = Create(server.Url);
            var listener = Send(transport, Message("/meta/handshake"));
            server.WaitForRequest(r => r.HasChannel("/meta/handshake"), TimeSpan.FromSeconds(5));

            // CHARACTERIZATION: suspected bug — IsSending is false while the response is still outstanding
            AssertIdle(transport);
            Assert.Empty(listener.Outcomes);
        }

        [Fact]
        public void ResetInitAndAccept_LeaveTransportUsable()
        {
            using var server = StartServer();
            var transport = Create(server.Url);

            transport.Reset();
            transport.Init();

            Assert.True(transport.Accept("1.0"));
            Assert.True(transport.Accept("anything"));
            Assert.Equal("long-polling", transport.Name);
            Assert.Equal("OnMessages", Send(transport, Message("/meta/handshake")).Wait().Callback);
            Assert.Equal("/cometd/handshake", Assert.Single(server.Requests).Path);
        }

        [Fact]
        public void Send_Concurrently_DeliversEveryRequest()
        {
            using var server = StartServer();
            var transport = Create(server.Url);
            var listeners = new CapturingListener[8];

            Parallel.For(0, listeners.Length, i => listeners[i] = Send(transport, Message("/meta/subscribe", i.ToString())));
            var replies = listeners.Select(l => l.Wait()).ToList();

            Assert.All(replies, r => Assert.Equal("OnMessages", r.Callback));
            Assert.Equal(
                Enumerable.Range(0, 8).Select(i => i.ToString()),
                server.Requests.Select(r => (string)r.Messages[0]["id"]).OrderBy(i => i));
            AssertIdle(transport);
        }

        private static FakeBayeuxServer StartServer()
        {
            var server = new FakeBayeuxServer { ConnectHold = TimeSpan.Zero };
            server.Start();
            return server;
        }

        private static void AssertIdle(LongPollingTransport transport)
            => Eventually.True(() => !transport.IsSending, "transport still sending");
    }
}
