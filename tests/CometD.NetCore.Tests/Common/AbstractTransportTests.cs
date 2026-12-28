using System;
using System.Collections.Generic;

using CometD.NetCore.Common;

using Xunit;

namespace CometD.NetCore.Tests.Common
{
    public class AbstractTransportTests
    {
        [Fact]
        public void Constructor_NullOptions_IsEmpty()
        {
            var transport = new AbstractTransport("t", null);

            Assert.Equal("t", transport.Name);
            Assert.Empty(transport.OptionNames);
            Assert.Null(transport.OptionPrefix);
            Assert.Null(transport.GetOption("x"));
        }

        [Fact]
        public void TypedGetOption_ConvertsStoredValue()
        {
            var transport = new AbstractTransport("t", new Dictionary<string, object>
            {
                ["s"] = "v",
                ["l"] = "5000000000",
                ["i"] = 7,
                ["b"] = "true",
            });

            Assert.Equal("v", transport.GetOption("s"));
            Assert.Equal("v", transport.GetOption("s", "d"));
            Assert.Equal(5000000000L, transport.GetOption("l", 1L));
            Assert.Equal(7, transport.GetOption("i", 1));
            Assert.True(transport.GetOption("b", false));
        }

        [Fact]
        public void TypedGetOption_MissingOrUnconvertible_ReturnsDefault()
        {
            var transport = new AbstractTransport("t", new Dictionary<string, object> { ["bad"] = "x" });

            Assert.Equal("d", transport.GetOption("none", "d"));
            Assert.Equal(3L, transport.GetOption("bad", 3L));
            Assert.Equal(4, transport.GetOption("bad", 4));
            Assert.True(transport.GetOption("bad", true));
        }

        [Fact]
        public void OptionNames_AreLastDotSegmentsWithoutDuplicates()
        {
            var transport = new AbstractTransport("t", new Dictionary<string, object>
            {
                ["a"] = 1,
                ["p.a"] = 2,
                ["p.q.b"] = 3,
            });

            var names = new List<string>(transport.OptionNames);
            names.Sort(StringComparer.Ordinal);

            Assert.Equal(new[] { "a", "b" }, names);
        }

        [Fact]
        public void SetOption_WithoutPrefix_AddsAndRejectsDuplicate()
        {
            var options = new Dictionary<string, object>();
            var transport = new AbstractTransport("t", options);

            transport.SetOption("a", 1);

            Assert.Equal(1, options["a"]);

            // CHARACTERIZATION: suspected bug — SetOption cannot overwrite an existing option
            Assert.Throws<ArgumentException>(() => transport.SetOption("a", 2));
        }

        [Fact]
        public void OptionPrefix_IsAppliedBySetOption()
        {
            var options = new Dictionary<string, object>();
            var transport = new AbstractTransport("t", options) { OptionPrefix = "p.q" };

            transport.SetOption("a", 1);

            Assert.Equal("p.q", transport.OptionPrefix);
            Assert.Equal(1, options["p.q.a"]);
            Assert.Throws<NullReferenceException>(() => transport.OptionPrefix = null);
        }

        [Theory]
        [InlineData("p.a", "p.a")]
        [InlineData("p.q.a", "p.q.a")]
        public void GetOption_PrefixedKey_ReturnsKeyNameInsteadOfValue(string storedKey, string expected)
        {
            var transport = new AbstractTransport("t", new Dictionary<string, object> { ["a"] = 1, [storedKey] = 99 })
            {
                OptionPrefix = "p.q",
            };

            // CHARACTERIZATION: suspected bug — a prefixed option yields its key string, not its value
            Assert.Equal(expected, transport.GetOption("a"));
            Assert.Equal(-1, transport.GetOption("a", -1));
        }

        [Fact]
        public void GetOption_PrefixWithoutMatch_FallsBackToPlainName()
        {
            var transport = new AbstractTransport("t", new Dictionary<string, object> { ["a"] = 1 })
            {
                OptionPrefix = "p.q",
            };

            Assert.Equal(1, transport.GetOption("a"));
        }
    }
}
