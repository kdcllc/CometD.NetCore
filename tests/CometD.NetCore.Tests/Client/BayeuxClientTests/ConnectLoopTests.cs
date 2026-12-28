using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Client;
using CometD.NetCore.Tests.TestInfrastructure;

using Xunit;

using State = CometD.NetCore.Client.BayeuxClient.State;

namespace CometD.NetCore.Tests.Client.BayeuxClientTests
{
    public class ConnectLoopTests : ClientTestBase
    {
        [Fact]
        public void Connect_Repeats_WithTypeAndInitialZeroTimeoutAdvice()
        {
            var transport = new FakeClientTransport();
            var client = Connect(transport);

            WaitSends(transport, ChannelFields.META_CONNECT, 3);

            var connects = transport.Sends.Where(s => On(s, ChannelFields.META_CONNECT)).ToList();
            Assert.All(connects, s => Assert.Equal("long-polling", s.Messages[0][MessageFields.CONNECTION_TYPE_FIELD]));
            Assert.All(connects, s => Assert.Equal(client.Id, s.Messages[0].ClientId));
            Assert.Equal(0, Convert.ToInt32(connects[0].Messages[0].Advice[MessageFields.TIMEOUT_FIELD]));
            Assert.Null(connects[1].Messages[0].Advice);
            Assert.Equal(30000, connects[1].Timeout);
            Assert.Empty(transport.CallbackErrors);
        }

        [Fact]
        public void Connect_HonorsAdviceIntervalAndTimeout()
        {
            var watch = Stopwatch.StartNew();
            var times = new ConcurrentQueue<long>();
            var transport = new FakeClientTransport { ConnectDelay = TimeSpan.Zero };
            transport.Responder = r =>
            {
                if (!On(r, ChannelFields.META_CONNECT))
                {
                    return null;
                }

                times.Enqueue(watch.ElapsedMilliseconds);
                return TransportReply.With(BayeuxMessages.ConnectSuccess(advice: BayeuxMessages.Advice("retry", 200, 4321)));
            };
            Connect(transport);

            WaitSends(transport, ChannelFields.META_CONNECT, 3);

            var t = times.ToArray();
            Assert.True(t[2] - t[1] >= 170, $"interval was {t[2] - t[1]}");
            Assert.Equal(4321, transport.Sends.Where(s => On(s, ChannelFields.META_CONNECT)).ElementAt(1).Timeout);
        }

        [Fact]
        public void ConnectFailure_AdviceHandshake_Rehandshakes()
        {
            var transport = new FakeClientTransport();
            transport.Responder = r => On(r, ChannelFields.META_CONNECT) && Count(transport, ChannelFields.META_CONNECT) == 2
                ? TransportReply.With(BayeuxMessages.ConnectFailure("402", advice: BayeuxMessages.Advice("handshake")))
                : null;
            var client = Connect(transport);

            WaitSends(transport, ChannelFields.META_HANDSHAKE, 2);

            Reach(client, State.CONNECTED);
        }

        [Fact]
        public void ConnectFailure_AdviceNone_DisconnectsAndStops()
        {
            var transport = new FakeClientTransport();
            transport.Responder = r => On(r, ChannelFields.META_CONNECT)
                ? TransportReply.With(BayeuxMessages.ConnectFailure("403", advice: BayeuxMessages.Advice("none")))
                : null;
            var client = Create(transport);
            var meta = Listen(client, ChannelFields.META_CONNECT);

            client.Handshake();

            Assert.False(meta.Wait().Successful);
            Reach(client, State.DISCONNECTED);
            Assert.Single(transport.Sends, s => On(s, ChannelFields.META_CONNECT));
            Assert.Equal(0, Count(transport, ChannelFields.META_DISCONNECT));
        }

        [Fact]
        public void ConnectSuccess_AdviceNone_SendsDisconnect()
        {
            var transport = new FakeClientTransport();
            transport.Responder = r => On(r, ChannelFields.META_CONNECT)
                ? TransportReply.With(BayeuxMessages.ConnectSuccess(advice: BayeuxMessages.Advice("none")))
                : null;
            var client = Create(transport);

            client.Handshake();

            WaitSends(transport, ChannelFields.META_DISCONNECT, 1);
            Reach(client, State.DISCONNECTED);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ConnectFailure_GoesUnconnectedThenRetries(bool transportError)
        {
            var transport = new FakeClientTransport();
            transport.Responder = r =>
            {
                if (!On(r, ChannelFields.META_CONNECT) || Count(transport, ChannelFields.META_CONNECT) != 2)
                {
                    return null;
                }

                return transportError
                    ? TransportReply.Exception(new InvalidOperationException("down"))
                    : TransportReply.With(BayeuxMessages.ConnectFailure("500", advice: BayeuxMessages.Advice("retry", 0, 30000)));
            };
            var client = Create(transport);
            client.SetOption(BayeuxClient.BACKOFF_INCREMENT_OPTION, 300);
            client.Handshake();

            Reach(client, State.UNCONNECTED);
            Assert.True(client.Handshook);
            Assert.False(client.Connected);

            Reach(client, State.CONNECTED);
            Assert.Equal(1, Count(transport, ChannelFields.META_HANDSHAKE));
            Assert.Equal(transportError ? 1 : 0, client.Failures.Count);
        }

        [Fact]
        public void ConnectBackoff_ResetsAfterSuccessfulConnect()
        {
            var watch = Stopwatch.StartNew();
            var times = new ConcurrentQueue<long>();
            var transport = new FakeClientTransport { ConnectDelay = TimeSpan.Zero };
            transport.Responder = r =>
            {
                if (!On(r, ChannelFields.META_CONNECT))
                {
                    return null;
                }

                times.Enqueue(watch.ElapsedMilliseconds);
                var n = times.Count;
                return n == 2 || n == 3 || n == 5 ? TransportReply.Expire() : null;
            };
            var client = Create(transport);
            client.SetOption(BayeuxClient.BACKOFF_INCREMENT_OPTION, 150);

            client.Handshake();

            Eventually.True(() => times.Count >= 6, "six connects");
            var t = times.ToArray();
            Assert.True(t[3] - t[2] >= 260, $"second backoff {t[3] - t[2]}");
            Assert.InRange(t[5] - t[4], 120, 280);
        }

        // FIXED (B16) a connect reply with no advice, or advice without timeout, no longer throws
        // FIXED (B64) the connect loop goes on after such a reply
        // FIXED (B84) also when neither this reply nor an earlier one carried advice
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ConnectReply_WithoutAdviceTimeout_KeepsTheLoopRunning(bool withAdvice)
        {
            var transport = new FakeClientTransport();
            transport.Responder = r => On(r, ChannelFields.META_CONNECT)
                ? TransportReply.With(BayeuxMessages.ConnectSuccess(advice: withAdvice ? BayeuxMessages.Advice("retry") : null))
                : null;
            var client = Create(transport);

            client.Handshake();

            WaitSends(transport, ChannelFields.META_CONNECT, 3);
            Assert.Empty(transport.CallbackErrors);
            Assert.True(client.Connected);
        }
    }
}
