using System;
using System.Collections.Generic;

using CometD.NetCore.Bayeux;
using CometD.NetCore.Common;

using Newtonsoft.Json.Linq;

using Xunit;

namespace CometD.NetCore.Tests.Common
{
    public class ObjectConverterTests
    {
        public static TheoryData<object, bool, bool> Booleans => new TheoryData<object, bool, bool>
        {
            { null, true, true },
            { null, false, false },
            { "TRUE", false, true },
            { 0, true, false },
            { new JValue(true), false, true },
            { "yes", true, true },
            { new JObject(), true, true },
            { new Dictionary<string, object>(), false, false },
            { new Text("true"), false, true },
        };

        public static TheoryData<object, int> Int32s => new TheoryData<object, int>
        {
            { null, -1 },
            { "12", 12 },
            { 7L, 7 },
            { 3.7, 4 },
            { new JValue(5), 5 },
            { "x", -1 },
            { long.MaxValue, -1 },
            { new JArray(), -1 },
            { new Text("8"), 8 },
        };

        public static TheoryData<object, long> Int64s => new TheoryData<object, long>
        {
            { null, -1 },
            { "12", 12 },
            { long.MaxValue, long.MaxValue },
            { new JValue(5), 5 },
            { "x", -1 },
            { new JObject(), -1 },
            { new Text("8"), 8 },
        };

        [Theory]
        [MemberData(nameof(Booleans))]
        public void ToBoolean_ConvertsOrDefaults(object input, bool fallback, bool expected)
        {
            var convert = Method<Func<object, bool, bool>>("ToBoolean", typeof(object), typeof(bool));

            Assert.Equal(expected, convert(input, fallback));
        }

        [Theory]
        [MemberData(nameof(Int32s))]
        public void ToInt32_ConvertsOrDefaults(object input, int expected)
        {
            var convert = Method<Func<object, int, int>>("ToInt32", typeof(object), typeof(int));

            Assert.Equal(expected, convert(input, -1));
        }

        [Theory]
        [MemberData(nameof(Int64s))]
        public void ToInt64_ConvertsOrDefaults(object input, long expected)
        {
            var convert = Method<Func<object, long, long>>("ToInt64", typeof(object), typeof(long));

            Assert.Equal(expected, convert(input, -1));
        }

        [Fact]
        public void ToString_ConvertsOrDefaults()
        {
            var convert = Method<Func<object, string, string>>("ToString", typeof(object), typeof(string));

            Assert.Equal("d", convert(null, "d"));
            Assert.Equal("5", convert(5, "d"));
            Assert.Equal("[]", convert(new JArray(), "d"));
            Assert.Equal("d", convert(new Text(null), "d"));
        }

        [Fact]
        public void ToListOfDictionaryAndIMessage_KeepInstancesInOrder()
        {
            IList<IMutableMessage> input = new List<IMutableMessage> { new DictionaryMessage(), new DictionaryMessage() };
            var toDictionaries = Method<Func<IList<IMutableMessage>, IList<IDictionary<string, object>>>>("ToListOfDictionary", typeof(IList<IMutableMessage>));
            var toMessages = Method<Func<IList<IMutableMessage>, IList<IMessage>>>("ToListOfIMessage", typeof(IList<IMutableMessage>));

            var dictionaries = toDictionaries(input);
            var messages = toMessages(input);

            Assert.Equal(2, dictionaries.Count);
            Assert.Equal(2, messages.Count);
            Assert.Same(input[0], dictionaries[0]);
            Assert.Same(input[1], messages[1]);
            Assert.Throws<NullReferenceException>(() => toDictionaries(null));
            Assert.Throws<NullReferenceException>(() => toMessages(null));
        }

        private static T Method<T>(string name, params Type[] parameters)
            where T : Delegate
        {
            var type = typeof(DictionaryMessage).Assembly.GetType("CometD.NetCore.Common.ObjectConverter", true);
            return (T)type.GetMethod(name, parameters).CreateDelegate(typeof(T));
        }

        private sealed class Text
        {
            private readonly string _value;

            public Text(string value) => _value = value;

            public override string ToString() => _value ?? throw new InvalidOperationException();
        }
    }
}
