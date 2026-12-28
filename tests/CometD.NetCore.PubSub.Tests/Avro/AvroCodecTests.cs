using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CometD.NetCore.PubSub.Internal;
using Xunit;

namespace CometD.NetCore.PubSub.Tests.Avro
{
    public sealed class AvroCodecTests
    {
        private readonly AvroCodec _codec = new AvroCodec();

        [Fact]
        public void RoundTrip_PlatformEvent_PreservesEveryType()
        {
            var result = RoundTrip(Event());

            Assert.Equal("hello", result["Text__c"]);
            Assert.Equal(123L, Assert.IsType<long>(result["CreatedDate"]));
            Assert.Equal(7, Assert.IsType<int>(result["Count__c"]));
            Assert.Equal(2.5, Assert.IsType<double>(result["Amount__c"]));
            Assert.Equal(0.5f, Assert.IsType<float>(result["Ratio__c"]));
            Assert.True(Assert.IsType<bool>(result["Active__c"]));
            Assert.Equal("note", result["Note__c"]);
            Assert.Null(result["Big__c"]);
            var address = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object>>(result["Address"]);
            Assert.Equal("Austin", address["City"]);
            Assert.Equal(new object[] { "a", "b" }, Assert.IsAssignableFrom<IReadOnlyList<object>>(result["Tags"]));
            Assert.Equal("OLD", Assert.IsType<string>(result["Kind"]));
            Assert.Equal(new byte[] { 1, 2, 3 }, Assert.IsType<byte[]>(result["Raw"]));
            var props = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object>>(result["Props"]);
            Assert.Equal(9L, props["x"]);
            Assert.Equal("mixed", result["Mixed"]);
            Assert.Equal(new byte[] { 4, 5 }, Assert.IsType<byte[]>(result["Hash"]));
        }

        [Fact]
        public void Encode_MissingNullableFields_WritesNull()
        {
            var input = Event();
            input.Remove("Note__c");
            input.Remove("Mixed");

            var result = RoundTrip(input);

            Assert.Null(result["Note__c"]);
            Assert.Null(result["Mixed"]);
        }

        [Fact]
        public void Encode_LosslessNumbers_AreCoerced()
        {
            var input = Event();
            input["CreatedDate"] = (short)5;
            input["Amount__c"] = 1.5f;
            input["Big__c"] = 42;
            input["Count__c"] = 3L;
            input["Mixed"] = 8;

            var result = RoundTrip(input);

            Assert.Equal(5L, result["CreatedDate"]);
            Assert.Equal(1.5, result["Amount__c"]);
            Assert.Equal(42L, result["Big__c"]);
            Assert.Equal(3, result["Count__c"]);
            Assert.Equal(8L, result["Mixed"]);
        }

        [Theory]
        [InlineData("Count__c", 2147483648L)]
        [InlineData("CreatedDate", 1.5)]
        [InlineData("Ratio__c", 0.1)]
        [InlineData("Text__c", 1)]
        [InlineData("Kind", "MISSING")]
        public void Encode_LossyOrWrongType_Throws(string field, object value)
        {
            var input = Event();
            input[field] = value;

            var error = Assert.Throws<ArgumentException>(() => RoundTrip(input));

            Assert.Contains(field, error.Message);
        }

        [Theory]
        [InlineData("Text__c")]
        [InlineData("Address")]
        public void Encode_MissingRequiredField_ThrowsNamingIt(string field)
        {
            var input = Event();
            input.Remove(field);

            var error = Assert.Throws<ArgumentException>(() => RoundTrip(input));

            Assert.Contains($"'{field}'", error.Message);
        }

        [Fact]
        public void Encode_MissingNestedRequiredField_ThrowsNamingPath()
        {
            var input = Event();
            input["Address"] = new Dictionary<string, object>();

            var error = Assert.Throws<ArgumentException>(() => RoundTrip(input));

            Assert.Contains("'Address.City'", error.Message);
        }

        [Fact]
        public void GetSchema_SameId_ParsesOnce()
        {
            var first = _codec.GetSchema("s", TestSchemas.PlatformEvent);
            var second = _codec.GetSchema("s", "not json");

            Assert.Same(first, second);
        }

        [Fact]
        public void GetSchema_FailedParse_IsNotCached()
        {
            Assert.ThrowsAny<Exception>(() => _codec.GetSchema("s", "not json"));

            Assert.NotNull(_codec.GetSchema("s", TestSchemas.PlatformEvent));
        }

        [Fact]
        public async Task Decode_InParallel_ReturnsOwnValues()
        {
            var tasks = Enumerable.Range(0, 200).Select(i => Task.Run(() =>
            {
                var input = Event();
                input["CreatedDate"] = (long)i;
                Assert.Equal((long)i, RoundTrip(input)["CreatedDate"]);
            }));

            await Task.WhenAll(tasks);
        }

        private static Dictionary<string, object> Event()
        {
            return new Dictionary<string, object>
            {
                ["Text__c"] = "hello",
                ["CreatedDate"] = 123L,
                ["Count__c"] = 7,
                ["Amount__c"] = 2.5,
                ["Ratio__c"] = 0.5f,
                ["Active__c"] = true,
                ["Note__c"] = "note",
                ["Big__c"] = null,
                ["Address"] = new Dictionary<string, object> { ["City"] = "Austin" },
                ["Tags"] = new[] { "a", "b" },
                ["Kind"] = "OLD",
                ["Raw"] = new byte[] { 1, 2, 3 },
                ["Props"] = new Dictionary<string, object> { ["x"] = 9L },
                ["Mixed"] = "mixed",
                ["Hash"] = new byte[] { 4, 5 }
            };
        }

        private IReadOnlyDictionary<string, object> RoundTrip(IReadOnlyDictionary<string, object> input)
        {
            var bytes = _codec.Encode("platform", TestSchemas.PlatformEvent, input);
            return _codec.Decode("platform", TestSchemas.PlatformEvent, bytes);
        }
    }
}
