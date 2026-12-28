using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Net;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Client;
using CometD.NetCore.Client.Transport;
using CometD.NetCore.Common;
using CometD.NetCore.Tests.TestInfrastructure;

using Xunit;
using Xunit.Sdk;

namespace CometD.NetCore.Tests.InfrastructureTests
{
    public class InfrastructureTests
    {
        [Fact]
        public void LongPollingTransport_Handshake_RoundTripsThroughFakeServer()
        {
            using var server = new FakeBayeuxServer();
            server.Start();
            var transport = new LongPollingTransport(
                new Dictionary<string, object>(),
                new NameValueCollection { { "X-Test-Header", "infra" } })
            {
                Url = server.Url,
            };
            transport.SetCookieCollection(new CookieCollection());
            transport.Init();
            var listener = new RecordingListener();

            transport.Send(listener, Handshake(), 5000);

            Eventually.True(() => listener.Received.Count > 0, "no handshake reply");
            var reply = Assert.Single(listener.Received);
            Assert.True(reply.Successful);
            Assert.Equal("1", reply.Id);
            Assert.Equal(server.ClientId, reply.ClientId);
            var request = server.WaitForRequest(r => r.HasChannel(ChannelFields.META_HANDSHAKE), Eventually.DefaultTimeout);
            Assert.Equal("POST", request.Method);
            Assert.Equal("/cometd/handshake", request.Path);
            Assert.Contains(ChannelFields.META_HANDSHAKE, request.Body);
            Assert.Equal("infra", request.Headers["X-Test-Header"]);
        }

        [Fact]
        public void FakeClientTransport_Send_RecordsAndReplies()
        {
            var transport = new FakeClientTransport();
            var listener = new RecordingListener();

            transport.Send(listener, Handshake(), 1234);

            Eventually.True(() => listener.Received.Count > 0, "no fake reply");
            var send = Assert.Single(transport.Sends);
            Assert.Equal(1234, send.Timeout);
            Assert.Equal(ChannelFields.META_HANDSHAKE, send.Messages.Single().Channel);
            Assert.True(listener.Received.Single().Successful);
            Assert.Equal("1", listener.Received.Single().Id);
            Assert.Equal(new[] { "OnSending", "OnMessages" }, listener.Callbacks);
            Assert.Empty(transport.CallbackErrors);
        }

        [Fact]
        public void WaitForRequest_NoMatchingRequest_FailsAfterTimeout()
        {
            using var server = new FakeBayeuxServer();
            server.Start();

            var error = Assert.ThrowsAny<XunitException>(
                () => server.WaitForRequest(_ => true, TimeSpan.FromMilliseconds(100)));

            Assert.Contains("no matching request", error.Message);
        }

        [Fact]
        public void FakeBayeuxServer_QueuedEventAndCookie_ReachClientOnConnect()
        {
            using var server = new FakeBayeuxServer();
            server.On(ChannelFields.META_CONNECT, _ => new ServerReply
            {
                Messages = { BayeuxMessages.ConnectSuccess() },
                SetCookies = { "session=abc; Path=/" },
            });
            server.EnqueueEvent("/topic/a", "payload");
            server.Start();
            var cookies = new CookieCollection();
            var transport = new LongPollingTransport(new Dictionary<string, object>(), new NameValueCollection())
            {
                Url = server.Url,
            };
            transport.SetCookieCollection(cookies);
            transport.Init();
            var listener = new RecordingListener();

            transport.Send(listener, new List<IMutableMessage> { new DictionaryMessage { Channel = ChannelFields.META_CONNECT } }, 5000);

            Eventually.True(() => listener.Received.Count == 2, "no connect reply");
            Assert.Equal("/topic/a", listener.Received[0].Channel);
            Assert.Equal(ChannelFields.META_CONNECT, listener.Received[1].Channel);
            Eventually.True(() => cookies.Count == 1, "cookie not stored");
        }

        [Fact]
        public void FakeClientTransport_DrivesBayeuxClient_ThroughHandshakeConnectAndDisconnect()
        {
            var transport = new FakeClientTransport();
            using var client = new BayeuxClient("http://127.0.0.1/cometd", transport);

            var state = client.Handshake(5000);

            Assert.Equal(BayeuxClient.State.CONNECTING, state);
            Eventually.True(() => client.Connected, "client never connected");
            Assert.Empty(transport.CallbackErrors);

            client.Disconnect();

            Eventually.True(() => transport.Sends.Any(s => s.Messages.Any(m => m.Channel == ChannelFields.META_DISCONNECT)), "no disconnect sent");
            Eventually.True(() => client.Disconnected && !transport.IsSending, "client never disconnected");
            Assert.Empty(transport.CallbackErrors);
        }

        private static IList<IMutableMessage> Handshake()
            => new List<IMutableMessage>
            {
                new DictionaryMessage { Id = "1", Channel = ChannelFields.META_HANDSHAKE },
            };
    }
}
