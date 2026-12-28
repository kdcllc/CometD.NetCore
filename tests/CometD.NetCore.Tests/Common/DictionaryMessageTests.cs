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
        public void Constructor_Null_ThrowsArgumentNull()
        {
            // FIXED (B21): a null source throws ArgumentNullException instead of NullReferenceException
            var error = Assert.Throws<ArgumentNullException>(() => new DictionaryMessage(null));

            Assert.Equal("message", error.ParamName);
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

            // FIXED (B22): a missing replayId reads as -1 instead of throwing
            Assert.Equal(-1L, message.ReplayId);
            Assert.Equal(ReplayToken.NewEvents, message.ReplayToken);
            Assert.Empty(message);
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

            // FIXED (B23): ReplayId accepts a boxed int
            Assert.Equal(1L, message.ReplayId);

            // CHARACTERIZATION: suspected bug — Advice does not parse JSON strings, unlike Ext and DataAsDictionary
            Assert.Throws<InvalidCastException>(() => message.Advice);
        }

        [Fact]
        public void ReplayId_JValue_IsRead()
        {
            var message = new DictionaryMessage { ["replayId"] = new JValue(17L) };

            // FIXED (B23): ReplayId accepts a JValue
            Assert.Equal(17L, message.ReplayId);
        }

        [Fact]
        public void ReplayToken_Numeric_RoundTripsAsJsonNumber()
        {
            var message = new DictionaryMessage { ReplayToken = new ReplayToken("42") };

            Assert.Equal(42L, Assert.IsType<long>(message["replayId"]));
            Assert.Equal("{\"replayId\":42}", message.Json);
            Assert.Equal(new ReplayToken(42L), message.ReplayToken);
            Assert.Equal(42L, message.ReplayId);

            var parsed = Assert.Single(DictionaryMessage.ParseMessages("[" + message.Json + "]"));

            Assert.Equal(new ReplayToken(42L), Assert.IsType<DictionaryMessage>(parsed).ReplayToken);
        }

        [Fact]
        public void ReplayToken_Text_RoundTripsAsJsonString()
        {
            var message = new DictionaryMessage { ReplayToken = new ReplayToken("007-abc") };

            Assert.Equal("007-abc", message["replayId"]);
            Assert.Equal("{\"replayId\":\"007-abc\"}", message.Json);
            Assert.Equal("007-abc", message.ReplayToken.Value);
            Assert.False(message.ReplayToken.IsNumeric);
        }

        [Fact]
        public void ReplayId_NonNumeric_ThrowsNamingReplayToken()
        {
            var message = new DictionaryMessage { ["replayId"] = "abc" };

            var error = Assert.Throws<InvalidOperationException>(() => message.ReplayId);

            Assert.Contains("ReplayToken", error.Message);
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
        public void DataAsDictionary_WireObject_IsConvertedAndCached()
        {
            var message = BayeuxMessages.ToMessage(BayeuxMessages.Event("/a", new { x = 1 }));

            Assert.IsType<JObject>(message.Data);

            // FIXED (B25): DataAsDictionary reads the JObject produced by ParseMessages
            // FIXED (B8): the JObject is converted, not cast
            var data = message.DataAsDictionary;

            Assert.Equal(1L, data["x"]);
            Assert.IsType<Dictionary<string, object>>(message.Data);
            Assert.Same(data, message.Data);
            Assert.Same(data, message.GetDataAsDictionary(false));
        }

        [Fact]
        public void DataAsDictionary_OtherDictionaryImplementation_IsReturned()
        {
            var data = new SortedDictionary<string, object> { ["b"] = 2 };
            var message = new DictionaryMessage { Data = data };

            Assert.Same(data, message.DataAsDictionary);
        }

        [Fact]
        public void DataAsDictionary_MissingData_IsNull()
        {
            Assert.Null(new DictionaryMessage().DataAsDictionary);
            Assert.Null(new DictionaryMessage { Data = null }.DataAsDictionary);
        }

        [Fact]
        public void DataAsDictionary_WrongType_ThrowsWithMessage()
        {
            var message = new DictionaryMessage { Data = 5 };

            var error = Assert.Throws<InvalidCastException>(() => message.DataAsDictionary);

            Assert.Contains("Int32 cannot be read as a dictionary", error.Message);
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
#pragma warning disable CS0618 // the obsolete interface member keeps working
            Assert.Equal(9L, parsed.ReplayId);
#pragma warning restore CS0618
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
