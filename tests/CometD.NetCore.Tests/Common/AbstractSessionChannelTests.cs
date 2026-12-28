using System;
using System.Collections.Generic;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Bayeux.Client;
using CometD.NetCore.Common;

using Microsoft.Extensions.Logging;

using Xunit;

namespace CometD.NetCore.Tests.Common
{
    public class AbstractSessionChannelTests
    {
        [Fact]
        public void Properties_ReflectChannelId()
        {
            var id = new ChannelId("/meta/**");

            var channel = new TestChannel(id, 12);

            Assert.Same(id, channel.ChannelId);
            Assert.Equal(12, channel.ReplayId);
            Assert.Equal("/meta/**", channel.Id);
            Assert.Equal("/meta/**", channel.ToString());
            Assert.True(channel.Meta);
            Assert.False(channel.Service);
            Assert.True(channel.Wild);
            Assert.True(channel.DeepWild);
            Assert.True(new TestChannel(new ChannelId("/service/a"), -1).Service);
        }

        [Fact]
        public void Subscribe_SendsOnlyForFirstAndUnsubscribeOnlyForLast()
        {
            var channel = Create();
            var first = new Listener();
            var second = new Listener();

            channel.Subscribe(first);
            channel.Subscribe(second);
            channel.Unsubscribe(first);

            Assert.Equal(1, channel.SubscribeCount);
            Assert.Equal(0, channel.UnsubscribeCount);

            channel.Unsubscribe(second);

            Assert.Equal(1, channel.UnsubscribeCount);
        }

        [Fact]
        public void UnsubscribeAll_RemovesEveryListenerAndSendsOnce()
        {
            var channel = Create();
            var listener = new Listener();
            channel.Subscribe(listener);
            channel.Subscribe(listener);

            channel.Unsubscribe();
            channel.NotifyMessageListeners(Message("data"));

            Assert.Equal(1, channel.UnsubscribeCount);
            Assert.Empty(listener.Messages);
        }

        [Fact]
        public void UnsubscribeAll_WithoutSubscriptions_SendsNothing()
        {
            var channel = Create();

            channel.Unsubscribe();

            Assert.Equal(0, channel.UnsubscribeCount);
        }

        [Fact]
        public void Unsubscribe_UnknownListener_StillCountsDownAndSends()
        {
            var channel = Create();
            var subscribed = new Listener();
            channel.Subscribe(subscribed);

            // CHARACTERIZATION: suspected bug — unsubscribing an unknown listener sends unsubscribe while others remain
            channel.Unsubscribe(new Listener());
            channel.Unsubscribe(new Listener());
            channel.NotifyMessageListeners(Message("data"));

            Assert.Equal(2, channel.UnsubscribeCount);
            Assert.Single(subscribed.Messages);

            channel.Subscribe(new Listener());

            Assert.Equal(2, channel.SubscribeCount);
        }

        [Fact]
        public void ResetSubscriptions_ClearsWithoutSendingAndAllowsResubscribe()
        {
            var channel = Create();
            var listener = new Listener();
            channel.Subscribe(listener);
            channel.Subscribe(new Listener());

            channel.ResetSubscriptions();
            channel.NotifyMessageListeners(Message("data"));

            Assert.Equal(0, channel.UnsubscribeCount);
            Assert.Empty(listener.Messages);

            channel.Subscribe(listener);

            Assert.Equal(2, channel.SubscribeCount);
        }

        [Fact]
        public void Notify_SubscribersNeedDataButChannelListenersDoNot()
        {
            var channel = Create();
            var channelListener = new Listener();
            var subscriber = new Listener();
            channel.AddListener(channelListener);
            channel.AddListener(new PlainListener());
            channel.Subscribe(subscriber);
            var empty = Message(null);
            var full = Message("data");

            channel.NotifyMessageListeners(empty);
            channel.NotifyMessageListeners(full);

            Assert.Equal(new[] { empty, full }, channelListener.Messages);
            Assert.Same(full, Assert.Single(subscriber.Messages));
            Assert.Same(channel, subscriber.Channel);
        }

        [Fact]
        public void RemoveListener_StopsNotification()
        {
            var channel = Create();
            var listener = new Listener();
            channel.AddListener(listener);

            channel.RemoveListener(listener);
            channel.NotifyMessageListeners(Message("data"));

            Assert.Empty(listener.Messages);
        }

        [Fact]
        public void Notify_ListenerExceptions_AreLoggedAndOthersStillRun()
        {
            var logger = new CapturingLogger();
            var channel = new TestChannel(new ChannelId("/a"), 0, logger);
            var survivor = new Listener();
            channel.AddListener(new Listener { Throw = true });
            channel.AddListener(survivor);
            channel.Subscribe(new Listener { Throw = true });

            channel.NotifyMessageListeners(Message("data"));

            Assert.Single(survivor.Messages);
            Assert.Equal(2, logger.Errors.Count);
            Assert.All(logger.Errors, e => Assert.Contains("listener failed", e));
        }

        [Fact]
        public void Notify_ListenerException_WithoutLogger_IsSwallowed()
        {
            var channel = Create();
            var survivor = new Listener();
            channel.Subscribe(new Listener { Throw = true });
            channel.Subscribe(survivor);

            channel.NotifyMessageListeners(Message("data"));

            Assert.Single(survivor.Messages);
        }

        [Fact]
        public void Attributes_SetGetRemove()
        {
            var channel = Create();

            channel.SetAttribute("a", 1);
            channel.SetAttribute("a", 2);

            Assert.Equal(2, channel.GetAttribute("a"));
            Assert.Equal(new[] { "a" }, channel.AttributeNames);
            Assert.Equal(2, channel.RemoveAttribute("a"));
            Assert.Null(channel.GetAttribute("a"));
            Assert.Null(channel.RemoveAttribute("a"));
            Assert.Empty(channel.AttributeNames);
            Assert.Throws<ArgumentNullException>(() => channel.SetAttribute(null, 1));
        }

        [Fact]
        public void LongConstructors_MapToNumericToken()
        {
            var plain = new TestChannel(new ChannelId("/a"), 5);
            var logged = new TestChannel(new ChannelId("/a"), 6, new CapturingLogger());

            Assert.Equal(new ReplayToken(5L), plain.ReplayToken);
            Assert.Equal(new ReplayToken(6L), logged.ReplayToken);
        }

        [Fact]
        public void TokenConstructor_Text_KeepsTokenAndLongReplayIdThrows()
        {
            var channel = new TestChannel(new ChannelId("/a"), new ReplayToken("abc"));

            Assert.Equal("abc", channel.ReplayToken.Value);
            Assert.Equal("/a", channel.Id);
            var error = Assert.Throws<InvalidOperationException>(() => channel.ReplayId);
            Assert.Contains("ReplayToken", error.Message);
        }

        [Fact]
        public void TokenConstructor_WithLogger_LogsListenerErrors()
        {
            var logger = new CapturingLogger();
            var channel = new TestChannel(new ChannelId("/a"), new ReplayToken("abc"), logger);
            channel.AddListener(new Listener { Throw = true });

            channel.NotifyMessageListeners(Message("data"));

            Assert.Equal("abc", channel.ReplayToken.Value);
            Assert.Single(logger.Errors);
        }

        [Fact]
        public void UpdateReplayToken_ReplacesToken()
        {
            var channel = Create();

            channel.UpdateReplayTokenForTest(new ReplayToken(99L));

            Assert.Equal(99L, channel.ReplayId);

            channel.UpdateReplayTokenForTest(new ReplayToken("next"));

            Assert.Equal("next", channel.ReplayToken.Value);
        }

        private static TestChannel Create() => new TestChannel(new ChannelId("/a"), 0);

        private static DictionaryMessage Message(object data) => new DictionaryMessage { Channel = "/a", Data = data };

        private sealed class TestChannel : AbstractSessionChannel
        {
            public TestChannel(ChannelId id, long replayId)
                : base(id, replayId)
            {
            }

            public TestChannel(ChannelId id, long replayId, ILogger logger)
                : base(id, replayId, logger)
            {
            }

            public TestChannel(ChannelId id, ReplayToken replayToken)
                : base(id, replayToken)
            {
            }

            public TestChannel(ChannelId id, ReplayToken replayToken, ILogger logger)
                : base(id, replayToken, logger)
            {
            }

            public int SubscribeCount { get; private set; }

            public int UnsubscribeCount { get; private set; }

            public override IClientSession Session => null;

            public override void Publish(object param1)
            {
            }

            public override void Publish(object param1, string param2)
            {
            }

            public void UpdateReplayTokenForTest(ReplayToken token) => UpdateReplayToken(token);

            protected override void SendSubscribe() => SubscribeCount++;

            protected override void SendUnSubscribe() => UnsubscribeCount++;
        }

        private sealed class Listener : IMessageListener
        {
            public List<IMessage> Messages { get; } = new List<IMessage>();

            public IClientSessionChannel Channel { get; private set; }

            public bool Throw { get; set; }

            public void OnMessage(IClientSessionChannel channel, IMessage message)
            {
                if (Throw)
                {
                    throw new InvalidOperationException("listener failed");
                }

                Channel = channel;
                Messages.Add(message);
            }
        }

        private sealed class PlainListener : IClientSessionChannelListener
        {
        }

        private sealed class CapturingLogger : ILogger
        {
            public List<string> Errors { get; } = new List<string>();

            public IDisposable BeginScope<TState>(TState state) => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter)
            {
                if (logLevel == LogLevel.Error)
                {
                    Errors.Add(formatter(state, exception));
                }
            }
        }
    }
}
