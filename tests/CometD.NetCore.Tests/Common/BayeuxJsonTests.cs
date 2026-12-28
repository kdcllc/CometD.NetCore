using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Reflection;

using CometD.NetCore.Common;
using CometD.NetCore.Tests.TestInfrastructure;

using Newtonsoft.Json.Linq;

using Xunit;

namespace CometD.NetCore.Tests.Common
{
    [Collection(GlobalJsonSettingsCollection.Name)]
    public class BayeuxJsonTests
    {
        private static DictionaryMessage Handshake() => new DictionaryMessage(new Dictionary<string, object>
        {
            ["channel"] = "/meta/handshake",
            ["version"] = "1.0",
            ["supportedConnectionTypes"] = new ReadOnlyCollection<string>(new List<string> { "long-polling" }),
            ["id"] = "1",
        });

        private const string Reply =
            "[{\"channel\":\"/topic/x\",\"data\":{\"a\":1,\"b\":[1,2],\"c\":{\"d\":\"e\"}},\"ext\":{\"replay\":5},\"advice\":{\"reconnect\":\"retry\",\"interval\":0},\"id\":\"2\"}]";

        [Fact]
        public void Json_UnderHostileDefaults_MatchesNoDefaultsOutput()
        {
            var expected = Handshake().Json;

            using (new HostileJsonDefaults())
            {
                var actual = Handshake().Json;

                Assert.DoesNotContain("$type", actual);
                Assert.DoesNotContain("$values", actual);
                Assert.Equal(expected, actual);
            }
        }

        [Fact]
        public void ParseMessages_UnderHostileDefaults_MatchesNoDefaultsResult()
        {
            var expected = DictionaryMessage.ParseMessages(Reply)[0];

            using (new HostileJsonDefaults())
            {
                var actual = DictionaryMessage.ParseMessages(Reply)[0];

                Assert.Equal(expected.Json, actual.Json);
                Assert.Equal(expected.Data.GetType(), actual.Data.GetType());
                Assert.True(JToken.DeepEquals((JToken)expected.Data, (JToken)actual.Data));
                Assert.Equal(expected.Ext.Count, actual.Ext.Count);
                Assert.Equal(expected.Advice.Count, actual.Advice.Count);
                Assert.Equal(expected.Advice["reconnect"], actual.Advice["reconnect"]);
            }
        }

        [Fact]
        public void ToObject_UnderHostileDefaults_IgnoresThem()
        {
            var token = JObject.Parse("{\"a\":1,\"b\":\"x\"}");
            var expected = Invoke(token);

            using (new HostileJsonDefaults())
            {
                var actual = Invoke(token);

                Assert.Equal(expected.Count, actual.Count);
                Assert.Equal(expected["a"], actual["a"]);
                Assert.Equal(expected["b"], actual["b"]);
                Assert.False(actual.ContainsKey("$type"));
            }
        }

        private static Dictionary<string, object> Invoke(JToken token)
        {
            var type = typeof(DictionaryMessage).Assembly.GetType("CometD.NetCore.Common.BayeuxJson", throwOnError: true);
            var method = type.GetMethod("ToObject", BindingFlags.Public | BindingFlags.Static).MakeGenericMethod(typeof(Dictionary<string, object>));
            return (Dictionary<string, object>)method.Invoke(null, new object[] { token });
        }
    }
}
