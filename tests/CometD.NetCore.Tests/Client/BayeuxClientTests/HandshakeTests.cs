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
    public class HandshakeTests : ClientTestBase
    {
        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void Handshake_EveryOverload_ReachesConnected(int overload)
        {
            var transport = new FakeClientTransport { ClientId = "cid-7" };
            var client = Create(transport);
            var meta = Listen(client, ChannelFields.META_HANDSHAKE);
            var fields = new Dictionary<string, object> { ["ext"] = "token" };

            switch (overload)
            {
                case 0:
                    client.Handshake();
                    break;
                case 1:
                    client.Handshake(fields);
                    break;
                case 2:
                    Assert.Equal(State.CONNECTING, client.Handshake(5000));
                    break;
                default:
                    Assert.Equal(State.CONNECTING, client.Handshake(fields, 5000));
                    break;
            }

            Reach(client, State.CONNECTED);
            Assert.True(client.Connected);
            Assert.True(client.Handshook);
            Assert.False(client.Disconnected);
            Assert.Equal("cid-7", client.Id);
            Assert.True(meta.Wait().Successful);
            var sent = First(transport, ChannelFields.META_HANDSHAKE);
            Assert.Equal(BayeuxClient.BAYEUX_VERSION, sent[MessageFields.VERSION_FIELD]);
            Assert.Equal(new[] { "long-polling" }, (IList<string>)sent[MessageFields.SUPPORTED_CONNECTION_TYPES_FIELD]);
            Assert.NotNull(sent.Id);

            // CHARACTERIZATION: suspected bug — minimumVersion is never sent
            Assert.False(sent.ContainsKey("minimumVersion"));
            Assert.Equal(overload % 2 == 1, sent.ContainsKey("ext"));
            Assert.Empty(transport.CallbackErrors);
        }

        [Fact]
        public void Handshake_TemplateCannotOverrideProtocolFields()
        {
            var transport = new FakeClientTransport();
            var client = Create(transport);

            client.Handshake(new Dictionary<string, object> { [MessageFields.VERSION_FIELD] = "9", [MessageFields.ID_FIELD] = "my-id" });

            var sent = First(transport, ChannelFields.META_HANDSHAKE);
            Assert.Equal("1.0", sent[MessageFields.VERSION_FIELD]);
            Assert.Equal("my-id", sent.Id);
        }

        [Fact]
        public void HandshakeFailure_AdviceNone_Disconnects()
        {
            var transport = new FakeClientTransport
            {
                Responder = r => TransportReply.With(BayeuxMessages.HandshakeFailure("403", advice: BayeuxMessages.Advice("none"))),
            };
            var client = Create(transport);
            var meta = Listen(client, ChannelFields.META_HANDSHAKE);

            Assert.Equal(State.DISCONNECTED, client.Handshake(5000));

            Assert.False(meta.Wait().Successful);
            Assert.True(client.Disconnected);
            Assert.False(client.Handshook);
            Assert.Null(client.Id);
            Assert.Single(transport.Sends);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("retry")]
        [InlineData("handshake")]
        public void HandshakeFailure_Rehandshakes_WithGrowingBackoff(string advice)
        {
            var watch = Stopwatch.StartNew();
            var times = new ConcurrentQueue<long>();
            var transport = new FakeClientTransport
            {
                Responder = r =>
                {
                    times.Enqueue(watch.ElapsedMilliseconds);
                    return TransportReply.With(BayeuxMessages.HandshakeFailure(
                        "403", advice: advice == null ? null : BayeuxMessages.Advice(advice)));
                },
            };
            var client = Create(transport);
            client.SetOption(BayeuxClient.BACKOFF_INCREMENT_OPTION, 100);

            client.Handshake();

            Eventually.True(() => times.Count >= 4, "three retries");
            var t = times.ToArray();
            Assert.True(t[1] - t[0] >= 80, $"first retry after {t[1] - t[0]}");
            Assert.True(t[3] - t[2] >= 250, $"third retry after {t[3] - t[2]}");
            Assert.Equal(State.REHANDSHAKING, client.Current);
            Assert.Equal(100, client.BackoffIncrement);
            Assert.Equal(30000, client.MaxBackoff);
        }

        [Fact]
        public void HandshakeFailure_BackoffIsCappedByMaxBackoff()
        {
            var transport = new FakeClientTransport
            {
                Responder = r => TransportReply.With(BayeuxMessages.HandshakeFailure("403")),
            };
            var client = Create(transport);
            client.SetOption(BayeuxClient.BACKOFF_INCREMENT_OPTION, 5000);
            client.SetOption(BayeuxClient.MAX_BACKOFF_OPTION, 20);

            client.Handshake();

            WaitSends(transport, ChannelFields.META_HANDSHAKE, 4);
        }

        [Theory]
        [InlineData(TransportReplyKind.Exception, typeof(InvalidOperationException))]
        [InlineData(TransportReplyKind.ConnectException, typeof(InvalidOperationException))]
        [InlineData(TransportReplyKind.Expire, typeof(TimeoutException))]
        [InlineData(TransportReplyKind.ProtocolError, typeof(System.Net.ProtocolViolationException))]
        public void HandshakeTransportFailure_NotifiesAndRetries(TransportReplyKind kind, Type expected)
        {
            var transport = new FakeClientTransport();
            transport.Responder = r => transport.Sends.Count == 1 ? Failure(kind) : null;
            var client = Create(transport);
            client.SetOption(BayeuxClient.BACKOFF_INCREMENT_OPTION, 20);
            var meta = Listen(client, ChannelFields.META_HANDSHAKE);

            client.Handshake();

            Reach(client, State.CONNECTED);
            Assert.False(meta.Messages[0].Successful);
            Assert.IsType(expected, meta.Messages[0]["exception"]);
            Assert.IsType(expected, Assert.Single(client.Failures));
            Assert.Equal(2, Count(transport, ChannelFields.META_HANDSHAKE));
        }

        [Fact]
        public void Handshake_NoCommonTransport_DisconnectsAfterNotifyingSuccess()
        {
            var reply = BayeuxMessages.HandshakeSuccess();
            reply[MessageFields.SUPPORTED_CONNECTION_TYPES_FIELD] = new[] { "websocket" };
            var transport = new FakeClientTransport { Responder = r => TransportReply.With(reply) };
            var client = Create(transport);
            var meta = Listen(client, ChannelFields.META_HANDSHAKE);

            client.Handshake();

            var message = meta.Wait();
            Reach(client, State.DISCONNECTED);

            // CHARACTERIZATION: suspected bug — listeners run before the message is marked unsuccessful
            Eventually.True(() => !message.Successful, "message marked unsuccessful afterwards");
            Assert.Contains("no transport", (string)message[MessageFields.ERROR_FIELD]);
            Assert.Single(transport.Sends);
        }

        [Fact]
        public void WaitFor_Timeout_ReturnsInvalidInsteadOfCurrentState()
        {
            var transport = new FakeClientTransport { Responder = r => TransportReply.None() };
            var client = Create(transport);

            // CHARACTERIZATION: suspected bug — a timed out wait reports INVALID, not the current state
            Assert.Equal(State.INVALID, client.Handshake(100));
            Assert.Equal(State.HANDSHAKING, client.Current);
            Assert.Equal(State.HANDSHAKING, client.WaitFor(0, new[] { State.HANDSHAKING }));
        }

        [Fact]
        public void WaitFor_AfterRejectedTransition_OnlyReturnsAtTimeout()
        {
            var transport = new FakeClientTransport();
            var client = Create(transport);
            client.Disconnect();
            client.Handshake();
            var watch = Stopwatch.StartNew();

            var state = client.WaitFor(400, new[] { State.CONNECTED });

            // CHARACTERIZATION: suspected bug — a rejected transition leaks _stateUpdateInProgress
            Assert.Equal(State.CONNECTED, state);
            Assert.True(watch.ElapsedMilliseconds >= 300, $"returned after {watch.ElapsedMilliseconds}");
        }

        private static TransportReply Failure(TransportReplyKind kind)
        {
            var error = new InvalidOperationException("boom");
            switch (kind)
            {
                case TransportReplyKind.Exception:
                    return TransportReply.Exception(error);
                case TransportReplyKind.ConnectException:
                    return TransportReply.ConnectException(error);
                case TransportReplyKind.Expire:
                    return TransportReply.Expire();
                default:
                    return TransportReply.ProtocolError("bad");
            }
        }
    }
}
