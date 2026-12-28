using System;
using System.Globalization;

using CometD.NetCore.Bayeux;

using Newtonsoft.Json.Linq;

using Xunit;

namespace CometD.NetCore.Tests.Bayeux
{
    public class ReplayTokenTests
    {
        [Theory]
        [InlineData(0L, "0")]
        [InlineData(42L, "42")]
        [InlineData(long.MinValue, "-9223372036854775808")]
        [InlineData(long.MaxValue, "9223372036854775807")]
        public void LongConstructor_IsNumeric(long number, string text)
        {
            var token = new ReplayToken(number);

            Assert.True(token.IsNumeric);
            Assert.Equal(text, token.Value);
            Assert.Equal(text, token.ToString());
            Assert.True(token.TryGetInt64(out var actual));
            Assert.Equal(number, actual);
            Assert.Equal(number, Assert.IsType<long>(token.ToWireValue()));
            Assert.Equal(token, ReplayToken.FromWire(token.ToWireValue()));
            Assert.Equal(token, new ReplayToken(text));
        }

        [Theory]
        [InlineData("abc")]
        [InlineData("12.5")]
        [InlineData("9223372036854775808")]
        public void StringConstructor_OpaqueText_StaysString(string text)
        {
            var token = new ReplayToken(text);

            Assert.False(token.IsNumeric);
            Assert.Equal(text, token.Value);
            Assert.False(token.TryGetInt64(out var actual));
            Assert.Equal(0L, actual);
            Assert.Equal(text, Assert.IsType<string>(token.ToWireValue()));
            Assert.Equal(token, ReplayToken.FromWire(token.ToWireValue()));
        }

        [Theory]
        [InlineData("007")]
        [InlineData(" 7 ")]
        [InlineData("+7")]
        [InlineData("-0")]
        public void StringConstructor_NonCanonicalNumericText_StaysString(string text)
        {
            var token = new ReplayToken(text);

            Assert.False(token.IsNumeric);
            Assert.Equal(text, token.Value);
            Assert.Equal(text, Assert.IsType<string>(token.ToWireValue()));
            Assert.NotEqual(new ReplayToken(7L), token);
        }

        [Fact]
        public void StringConstructor_Null_Throws()
        {
            Assert.Throws<ArgumentNullException>(() => new ReplayToken(null));
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        public void StringConstructor_Blank_Throws(string text)
        {
            Assert.Throws<ArgumentException>(() => new ReplayToken(text));
            Assert.Throws<ArgumentException>(() => ReplayToken.FromWire(text));
        }

        [Fact]
        public void Sentinels_HaveSalesforceValues()
        {
            Assert.Equal(-1L, ReplayToken.NewEvents.ToWireValue());
            Assert.Equal(-2L, ReplayToken.AllRetained.ToWireValue());
        }

        [Theory]
        [InlineData(5L)]
        [InlineData(5)]
        [InlineData((short)5)]
        [InlineData((byte)5)]
        [InlineData(5UL)]
        [InlineData("5")]
        public void FromWire_AcceptsNumericValue(object value)
        {
            var expected = new ReplayToken(5L);

            foreach (var input in new[] { value, new JValue(value) })
            {
                var token = ReplayToken.FromWire(input);

                Assert.True(token.IsNumeric);
                Assert.Equal(expected, token);
            }
        }

        [Fact]
        public void FromWire_AcceptsOpaqueJValue()
        {
            var token = ReplayToken.FromWire(new JValue("abc"));

            Assert.False(token.IsNumeric);
            Assert.Equal("abc", token.Value);
        }

        [Fact]
        public void FromWire_ULongBoundary()
        {
            Assert.Equal(new ReplayToken(long.MaxValue), ReplayToken.FromWire((ulong)long.MaxValue));
            Assert.Throws<ArgumentException>(() => ReplayToken.FromWire((ulong)long.MaxValue + 1));
        }

        [Fact]
        public void FromWire_Unsupported_Throws()
        {
            var values = new object[]
            {
                null, true, 1.5, 1.5m, new object(), new JObject(), new JArray(), new JValue(true), JValue.CreateNull(),
            };

            foreach (var value in values)
            {
                Assert.Throws<ArgumentException>(() => ReplayToken.FromWire(value));
            }
        }

        [Fact]
        public void ImplicitConversion_FromLong()
        {
            ReplayToken token = 9L;

            Assert.Equal(new ReplayToken(9L), token);
        }

        [Fact]
        public void Equality_NumericAndString_Match()
        {
            var number = new ReplayToken(5L);
            var text = new ReplayToken("5");

            Assert.True(number.Equals(text));
            Assert.True(number.Equals((object)text));
            Assert.True(number == text);
            Assert.False(number != text);
            Assert.Equal(number.GetHashCode(), text.GetHashCode());
        }

        [Fact]
        public void Equality_DifferentValues_DoNotMatch()
        {
            var lower = new ReplayToken("abc");
            var upper = new ReplayToken("ABC");

            Assert.False(lower.Equals(upper));
            Assert.False(lower == upper);
            Assert.True(lower != upper);
            Assert.False(lower.Equals((object)"abc"));
            Assert.False(lower.Equals(null));
        }

        [Fact]
        public void Default_HasNoValue()
        {
            var token = default(ReplayToken);

            Assert.False(token.IsNumeric);
            Assert.Null(token.Value);
            Assert.Null(token.ToString());
            Assert.False(token.TryGetInt64(out _));
            Assert.Throws<InvalidOperationException>(() => token.ToWireValue());
            Assert.True(token == default);
            Assert.True(token != new ReplayToken(0L));
            Assert.Equal(0, token.GetHashCode());
        }

        [Fact]
        public void Text_IsCultureIndependent()
        {
            var original = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = new CultureInfo("de-DE");

                Assert.Equal("-1234567", new ReplayToken(-1234567L).Value);
                Assert.Equal(1234567L, new ReplayToken("1234567").ToWireValue());
                Assert.False(new ReplayToken("1.234").IsNumeric);
            }
            finally
            {
                CultureInfo.CurrentCulture = original;
            }
        }
    }
}
