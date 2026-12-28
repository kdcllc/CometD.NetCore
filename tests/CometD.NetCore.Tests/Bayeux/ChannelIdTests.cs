using System;

using CometD.NetCore.Bayeux;

using Xunit;

namespace CometD.NetCore.Tests.Bayeux
{
    public class ChannelIdTests
    {
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("/")]
        [InlineData("a/b")]
        [InlineData("//")]
        [InlineData("/a//b")]
        public void Constructor_InvalidName_Throws(string name)
        {
            Assert.Throws<ArgumentException>(() => new ChannelId(name));
        }

        [Fact]
        public void Constructor_ParsesSegmentsDepthAndParent()
        {
            var id = new ChannelId("/a/b/c");

            Assert.Equal(3, id.Depth());
            Assert.Equal("a", id.GetSegment(0));
            Assert.Equal("c", id.GetSegment(2));
            Assert.Equal("/a/b", id.GetParent());
            Assert.Equal("/a/b/c", id.ToString());
            Assert.Null(new ChannelId("/a").GetParent());
        }

        [Fact]
        public void GetSegment_OutOfRange_ThrowsAtDepthAndReturnsNullBeyond()
        {
            var id = new ChannelId("/a");

            // CHARACTERIZATION: suspected bug — GetSegment(Depth()) throws instead of returning null (guard uses > not >=)
            Assert.Throws<IndexOutOfRangeException>(() => id.GetSegment(1));
            Assert.Null(id.GetSegment(2));
            Assert.Throws<IndexOutOfRangeException>(() => id.GetSegment(-1));
        }

        [Fact]
        public void TrailingSlash_EqualsButHashAndToStringDiffer()
        {
            var plain = new ChannelId("/a/b");
            var slashed = new ChannelId("/a/b/");

            Assert.True(plain.Equals(slashed));
            Assert.Equal(2, slashed.Depth());
            Assert.Equal("/a/b/", slashed.ToString());

            // CHARACTERIZATION: suspected bug — equal ChannelIds have different hash codes (trailing slash)
            Assert.NotEqual(plain.GetHashCode(), slashed.GetHashCode());
        }

        [Theory]
        [InlineData("/a/b", false, false)]
        [InlineData("/a/*", true, false)]
        [InlineData("/a/**", true, true)]
        [InlineData("/*/a", false, false)]
        public void WildFlags_DependOnLastSegment(string name, bool wild, bool deep)
        {
            var id = new ChannelId(name);

            Assert.Equal(wild, id.Wild);
            Assert.Equal(deep, id.DeepWild);
        }

        [Fact]
        public void Wilds_ListsPatternsFromMostSpecific()
        {
            Assert.Equal(new[] { "/a/b/*", "/a/b/**", "/a/**", "/**" }, new ChannelId("/a/b/c").Wilds);
            Assert.Equal(new[] { "/*", "/**" }, new ChannelId("/a").Wilds);
        }

        [Fact]
        public void Wilds_WildChannelIsEmptyAndListIsReadOnly()
        {
            Assert.Empty(new ChannelId("/a/*").Wilds);
            Assert.Empty(new ChannelId("/a/**").Wilds);
            Assert.Throws<NotSupportedException>(() => new ChannelId("/a").Wilds.Add("/x"));
        }

        [Theory]
        [InlineData("/a/b", "/a/b", true)]
        [InlineData("/a/b", "/a/c", false)]
        [InlineData("/a/b", "/a/*", false)]
        [InlineData("/a/*", "/a/b", true)]
        [InlineData("/a/*", "/x/b", false)]
        [InlineData("/a/*", "/a/b/c", false)]
        [InlineData("/a/*", "/a", false)]
        [InlineData("/a/*", "/a/*", true)]
        [InlineData("/a/**", "/a/*", false)]
        [InlineData("/a/**", "/a/b", true)]
        [InlineData("/a/**", "/a/b/c", true)]
        [InlineData("/a/**", "/x/b", false)]
        [InlineData("/a/**", "/a", false)]
        [InlineData("/**", "/x/y", true)]
        public void Matches_AppliesWildcards(string pattern, string name, bool expected)
        {
            Assert.Equal(expected, new ChannelId(pattern).Matches(new ChannelId(name)));
        }

        [Fact]
        public void Equals_ComparesSegmentsOnly()
        {
            var id = new ChannelId("/a/b");

            Assert.True(id.Equals(id));
            Assert.True(id.Equals(new ChannelId("/a/b")));
            Assert.Equal(id.GetHashCode(), new ChannelId("/a/b").GetHashCode());
            Assert.False(id.Equals(new ChannelId("/a/c")));
            Assert.False(id.Equals(new ChannelId("/a")));
            Assert.False(id.Equals((object)"/a/b"));
            Assert.False(id.Equals(null));
        }

        [Theory]
        [InlineData("/a", "/a/b", true, true)]
        [InlineData("/a", "/a/b/c", true, false)]
        [InlineData("/a", "/a", false, false)]
        [InlineData("/a", "/x/b", false, false)]
        [InlineData("/a/*", "/a/b/c", false, false)]
        public void AncestorAndParent(string first, string second, bool ancestor, bool parent)
        {
            var a = new ChannelId(first);
            var b = new ChannelId(second);

            Assert.Equal(ancestor, a.IsAncestorOf(b));
            Assert.Equal(parent, a.IsParentOf(b));
        }

        [Theory]
        [InlineData("/meta/connect", true, false)]
        [InlineData("/service/x", false, true)]
        [InlineData("/topic/x", false, false)]
        public void MetaAndService_InstanceAndStaticAgree(string name, bool meta, bool service)
        {
            var id = new ChannelId(name);

            Assert.Equal(meta, id.IsMeta());
            Assert.Equal(service, id.IsService());
            Assert.Equal(meta, ChannelId.IsMeta(name));
            Assert.Equal(service, ChannelId.IsService(name));
        }

        [Fact]
        public void MetaAndService_BareRootAndNull()
        {
            // CHARACTERIZATION: suspected bug — instance IsMeta/IsService accept "/meta" but the static overloads do not
            Assert.True(new ChannelId("/meta").IsMeta());
            Assert.False(ChannelId.IsMeta("/meta"));
            Assert.True(new ChannelId("/service").IsService());
            Assert.False(ChannelId.IsService("/service"));
            Assert.False(ChannelId.IsMeta((string)null));
            Assert.False(ChannelId.IsService((string)null));
        }
    }
}
