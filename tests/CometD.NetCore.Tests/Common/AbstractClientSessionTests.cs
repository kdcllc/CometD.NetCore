using System;
using System.Collections.Generic;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Bayeux.Client;
using CometD.NetCore.Common;

using Xunit;

namespace CometD.NetCore.Tests.Common
{
    public class AbstractClientSessionTests
    {
        [Fact]
        public void GetChannel_NumericToken_CreatesThroughLongFactory()
        {
            var session = new TestSession();

            var channel = (AbstractSessionChannel)session.GetChannel("/topic/a", new ReplayToken("12"));

            Assert.Equal(new ReplayToken(12L), channel.ReplayToken);
            Assert.Equal(new[] { 12L }, session.Created);
        }

        [Fact]
        public void GetChannel_Token_ReturnsCachedChannel()
        {
            var session = new TestSession();
            var first = session.GetChannel("/topic/a", new ReplayToken(3L));

            Assert.Same(first, session.GetChannel("/topic/a", new ReplayToken(4L)));
            Assert.Same(first, session.GetChannel("/topic/a", 5L));
            Assert.Same(first, session.GetChannel("/topic/a"));
            Assert.Same(first, session.GetChannel("/topic/a", new ReplayToken("abc")));
            Assert.Equal(3L, ((AbstractSessionChannel)first).ReplayId);
            Assert.Equal(new[] { 3L }, session.Created);
        }

        [Fact]
        public void GetChannel_DefaultAndLongOverloads_UseTokenFactory()
        {
            var session = new TokenSession();

            session.GetChannel("/topic/a");
            session.GetChannel("/topic/b", 8L);

            Assert.Equal(new[] { ReplayToken.NewEvents, new ReplayToken(8L) }, session.Tokens);
        }

        [Fact]
        public void GetChannel_TextToken_ThrowsNotSupportedByDefault()
        {
            var session = new TestSession();

            Assert.Throws<NotSupportedException>(() => session.GetChannel("/topic/a", new ReplayToken("abc")));
            Assert.Empty(session.Created);

            var channel = (AbstractSessionChannel)session.GetChannel("/topic/a");

            Assert.Equal(-1L, channel.ReplayId);
        }

        private class TestSession : AbstractClientSession
        {
            public List<long> Created { get; } = new List<long>();

            public override bool Connected => false;

            public override bool Handshook => false;

            public override string Id => null;

            public override void Handshake()
            {
            }

            public override void Handshake(IDictionary<string, object> fields)
            {
            }

            public override void Disconnect()
            {
            }

            protected override AbstractSessionChannel NewChannel(ChannelId channelId, long replayId)
            {
                Created.Add(replayId);
                return new TestChannel(channelId, replayId);
            }

            protected override ChannelId NewChannelId(string channelId) => new ChannelId(channelId);

            protected override void SendBatch()
            {
            }
        }

        private sealed class TokenSession : TestSession
        {
            public List<ReplayToken> Tokens { get; } = new List<ReplayToken>();

            protected override AbstractSessionChannel NewChannel(ChannelId channelId, ReplayToken replayToken)
            {
                Tokens.Add(replayToken);
                return base.NewChannel(channelId, replayToken);
            }
        }

        private sealed class TestChannel : AbstractSessionChannel
        {
            public TestChannel(ChannelId id, long replayId)
                : base(id, replayId)
            {
            }

            public override IClientSession Session => null;

            public override void Publish(object param1)
            {
            }

            public override void Publish(object param1, string param2)
            {
            }

            protected override void SendSubscribe()
            {
            }

            protected override void SendUnSubscribe()
            {
            }
        }
    }
}
