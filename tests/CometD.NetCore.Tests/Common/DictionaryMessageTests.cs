using System;
using System.Collections.Generic;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Common;
using CometD.NetCore.Tests.TestInfrastructure;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

using Xunit;

namespace CometD.NetCore.Tests.Common
{
    public class DictionaryMessageTests
    {
        [Fact]
        public void Constructor_CopiesSourceDictionary()
        {
            var source = new Dictionary<string, object> { ["channel"] = "/a" };

            var message = new DictionaryMessage(source);
            source["channel"] = "/changed";

            Assert.Equal("/a", message.Channel);
        }

        [Fact]
        public void Constructor_Null_ThrowsNullReference()
        {
            // CHARACTERIZATION: suspected bug — null source throws NullReferenceException, not ArgumentNullException
            Assert.Throws<NullReferenceException>(() => new DictionaryMessage(null));
        }

        [Fact]
        public void Setters_WriteWireKeys()
        {
            var message = new DictionaryMessage
            {
                Channel = "/meta/subscribe",
                Subscription = "/topic/x",
                ClientId = "c1",
                Id = "7",
                Data = 5,
                ReplayId = 42L,
                Successful = true,
            };

            Assert.Equal("/meta/subscribe", message[MessageFields.CHANNEL_FIELD]);
            Assert.Equal("/topic/x", message[MessageFields.SUBSCRIPTION_FIELD]);
            Assert.Equal("c1", message[MessageFields.CLIENT_ID_FIELD]);
            Assert.Equal("7", message[MessageFields.ID_FIELD]);
            Assert.Equal(5, message[MessageFields.DATA_FIELD]);
            Assert.Equal(42L, message[MessageFields.REPLAY_ID_FIELD]);
            Assert.Equal(true, message[MessageFields.SUCCESSFUL_FIELD]);
            Assert.Equal("/topic/x", message.Subscription);
            Assert.Equal("c1", message.ClientId);
            Assert.Equal("7", message.Id);
            Assert.Equal(5, message.Data);
            Assert.Equal(42L, message.ReplayId);
            Assert.True(message.Successful);
            Assert.True(message.Meta);
            Assert.Equal(new ChannelId("/meta/subscribe"), message.ChannelId);
        }

        [Fact]
        public void MissingFields_ReturnDefaults()
        {
            var message = new DictionaryMessage();

            Assert.Null(message.Channel);
            Assert.Null(message.Subscription);
            Assert.Null(message.ClientId);
            Assert.Null(message.Id);
            Assert.Null(message.Data);
            Assert.Null(message.DataAsDictionary);
            Assert.Null(message.Ext);
            Assert.Null(message.Advice);
            Assert.False(message.Successful);
            Assert.False(message.Meta);
            Assert.Throws<ArgumentException>(() => message.ChannelId);

            // CHARACTERIZATION: suspected bug — ReplayId throws when the field is absent
            Assert.Throws<NullReferenceException>(() => message.ReplayId);
        }

        [Fact]
        public void WrongTypes_Throw()
        {
            var message = new DictionaryMessage
            {
                ["channel"] = 1,
                ["clientId"] = 1,
                ["id"] = 1,
                ["subscription"] = 1,
                ["replayId"] = 1,
                ["advice"] = "{\"reconnect\":\"retry\"}",
            };

            Assert.Throws<InvalidCastException>(() => message.Channel);
            Assert.Throws<InvalidCastException>(() => message.ClientId);
            Assert.Throws<InvalidCastException>(() => message.Id);
            Assert.Throws<InvalidCastException>(() => message.Subscription);

            // CHARACTERIZATION: suspected bug — ReplayId rejects a boxed int
            Assert.Throws<InvalidCastException>(() => message.ReplayId);

            // CHARACTERIZATION: suspected bug — Advice does not parse JSON strings, unlike Ext and DataAsDictionary
            Assert.Throws<InvalidCastException>(() => message.Advice);
        }

        [Theory]
        [InlineData(true, true)]
        [InlineData("true", true)]
        [InlineData(1, true)]
        [InlineData(0, false)]
        [InlineData("nope", false)]
        public void Successful_ConvertsValue(object raw, bool expected)
        {
            var message = new DictionaryMessage { ["successful"] = raw };

            Assert.Equal(expected, message.Successful);
        }

        [Fact]
        public void Advice_JObject_IsConvertedAndCached()
        {
            var message = new DictionaryMessage { ["advice"] = new JObject { ["timeout"] = 10 } };

            var advice = message.Advice;

            Assert.Equal(10L, advice["timeout"]);
            Assert.Same(advice, message["advice"]);
        }

        [Fact]
        public void Ext_StringAndJObject_AreConvertedAndCached()
        {
            var fromString = new DictionaryMessage { ["ext"] = "{\"a\":1}" };
            var fromJObject = new DictionaryMessage { ["ext"] = new JObject { ["a"] = 2 } };

            Assert.Equal(1L, fromString.Ext["a"]);
            Assert.Equal(2L, fromJObject.Ext["a"]);
            Assert.IsType<Dictionary<string, object>>(fromString["ext"]);
            Assert.IsType<Dictionary<string, object>>(fromJObject["ext"]);
        }

        [Fact]
        public void DataAsDictionary_StringAndDictionary()
        {
            var fromString = new DictionaryMessage { Data = "{\"a\":1}" };
            var data = new Dictionary<string, object> { ["b"] = 2 };
            var fromDictionary = new DictionaryMessage { Data = data };

            Assert.Equal(1L, fromString.DataAsDictionary["a"]);
            Assert.IsType<Dictionary<string, object>>(fromString.Data);
            Assert.Same(data, fromDictionary.DataAsDictionary);
            Assert.Throws<JsonReaderException>(() => new DictionaryMessage { Data = "not json" }.DataAsDictionary);
        }

        [Fact]
        public void DataAsDictionary_WireObject_Throws()
        {
            var message = BayeuxMessages.ToMessage(BayeuxMessages.Event("/a", new { x = 1 }));

            Assert.IsType<JObject>(message.Data);

            // CHARACTERIZATION: suspected bug — DataAsDictionary cannot cast the JObject produced by ParseMessages
            Assert.Throws<InvalidCastException>(() => message.DataAsDictionary);
        }

        [Fact]
        public void GetHelpers_CreateOnlyWhenRequested()
        {
            var message = new DictionaryMessage();

            Assert.Null(message.GetAdvice(false));
            Assert.Null(message.GetExt(false));
            Assert.Null(message.GetDataAsDictionary(false));
            Assert.Empty(message);

            var advice = message.GetAdvice(true);
            var ext = message.GetExt(true);
            var data = message.GetDataAsDictionary(true);

            Assert.Same(advice, message.Advice);
            Assert.Same(ext, message.Ext);
            Assert.Same(data, message.Data);
            Assert.Same(advice, message.GetAdvice(true));
            Assert.Same(ext, message.GetExt(true));
            Assert.Same(data, message.GetDataAsDictionary(true));
        }

        [Fact]
        public void Json_RoundTripsThroughParseMessages()
        {
            var message = new DictionaryMessage { Channel = "/a", Id = "3", ReplayId = 9L };

            Assert.Equal("{\"channel\":\"/a\",\"id\":\"3\",\"replayId\":9}", message.Json);
            Assert.Equal(message.Json, message.ToString());

            var parsed = Assert.Single(DictionaryMessage.ParseMessages("[" + message.Json + "]"));

            Assert.Equal("/a", parsed.Channel);
            Assert.Equal("3", parsed.Id);
            Assert.Equal(9L, parsed.ReplayId);
        }

        [Theory]
        [InlineData("", 0)]
        [InlineData("null", 0)]
        [InlineData("[]", 0)]
        [InlineData("[null,{\"channel\":\"/a\"}]", 1)]
        public void ParseMessages_SkipsEmptyContent(string content, int count)
        {
            Assert.Equal(count, DictionaryMessage.ParseMessages(content).Count);
        }

        [Theory]
        [InlineData("not json")]
        [InlineData("{\"channel\":\"/a\"}")]
        [InlineData("[1]")]
        public void ParseMessages_Malformed_Throws(string content)
        {
            Assert.ThrowsAny<JsonException>(() => DictionaryMessage.ParseMessages(content));
        }
    }
}
