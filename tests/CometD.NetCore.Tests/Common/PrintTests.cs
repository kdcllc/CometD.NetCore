using System;
using System.Collections.Generic;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Common;

using Xunit;

namespace CometD.NetCore.Tests.Common
{
    public class PrintTests
    {
        [Fact]
        public void Dictionary_FormatsNestedEntries()
        {
            var print = Method<IDictionary<string, object>>("Dictionary");
            var input = new Dictionary<string, object>
            {
                ["a"] = 1,
                ["b"] = new Dictionary<string, object> { ["c"] = 2 },
            };

            Assert.Equal(" 'a:1' 'b: 'c:2''", print(input));
            Assert.Equal(string.Empty, print(new Dictionary<string, object>()));
            Assert.Equal(" (null)", print(null));
        }

        [Fact]
        public void Dictionary_NullValue_Throws()
        {
            var print = Method<IDictionary<string, object>>("Dictionary");

            // CHARACTERIZATION: suspected bug — a null value in the dictionary throws
            Assert.Throws<NullReferenceException>(() => print(new Dictionary<string, object> { ["a"] = null }));
        }

        [Fact]
        public void List_FormatsEntries()
        {
            var print = Method<IList<string>>("List");

            Assert.Equal(" 'a' 'b'", print(new[] { "a", "b" }));
            Assert.Equal(string.Empty, print(Array.Empty<string>()));

            // CHARACTERIZATION: suspected bug — Print.List(null) throws while the other printers return " (null)"
            Assert.Throws<NullReferenceException>(() => print(null));
        }

        [Fact]
        public void Messages_IMessage_FormatsJson()
        {
            var print = Method<IList<IMessage>>("Messages");

            Assert.Equal("[ {\"channel\":\"/a\"} ]", print(new List<IMessage> { new DictionaryMessage { Channel = "/a" } }));
            Assert.Equal("[ ]", print(new List<IMessage>()));
            Assert.Equal(" (null)", print(null));
        }

        [Fact]
        public void Messages_IMutableMessage_FormatsJson()
        {
            var print = Method<IList<IMutableMessage>>("Messages");

            Assert.Equal("[ {\"id\":\"1\"} {} ]", print(new List<IMutableMessage> { new DictionaryMessage { Id = "1" }, new DictionaryMessage() }));
            Assert.Equal(" (null)", print(null));
        }

        private static Func<T, string> Method<T>(string name)
        {
            var type = typeof(DictionaryMessage).Assembly.GetType("CometD.NetCore.Common.Print", true);
            var method = type.GetMethod(name, new[] { typeof(T) });
            return (Func<T, string>)method.CreateDelegate(typeof(Func<T, string>));
        }
    }
}
