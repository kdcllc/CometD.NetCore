using System;
using System.Collections.Generic;
using System.Linq;

using CometD.NetCore.Client.Transport;
using CometD.NetCore.Tests.TestInfrastructure;

using Newtonsoft.Json.Linq;

using Xunit;

namespace CometD.NetCore.Tests.Client.Transport
{
    public class TransportRegistryTests
    {
        [Fact]
        public void Add_PreservesOrderInAllowedTransportsAndIgnoresNull()
        {
            var registry = new TransportRegistry();
            registry.Add(new FakeClientTransport("b"));
            registry.Add(null);
            registry.Add(new FakeClientTransport("a"));

            Assert.Equal(new[] { "b", "a" }, registry.AllowedTransports);
            Assert.Equal(new[] { "a", "b" }, registry.KnownTransports.OrderBy(n => n));
            Assert.Throws<NotSupportedException>(() => registry.AllowedTransports.Add("c"));
        }

        [Fact]
        public void Add_SameNameTwice_ReplacesTransportButDuplicatesAllowedName()
        {
            var registry = new TransportRegistry();
            var second = new FakeClientTransport("a");
            registry.Add(new FakeClientTransport("a"));
            registry.Add(second);

            // CHARACTERIZATION: suspected bug — re-adding a name duplicates it in AllowedTransports
            Assert.Equal(new[] { "a", "a" }, registry.AllowedTransports);
            Assert.Same(second, registry.GetTransport("a"));
            Assert.Equal(2, registry.Negotiate(Requested("a"), "1.0").Count);
        }

        [Fact]
        public void Negotiate_ReturnsMatchesInRegistryOrder()
        {
            var registry = new TransportRegistry();
            var first = new FakeClientTransport("first");
            var second = new FakeClientTransport("second");
            registry.Add(first);
            registry.Add(second);

            var result = registry.Negotiate(Requested("second", "unknown", "first"), "1.0");

            Assert.Equal(new ClientTransport[] { first, second }, result);
        }

        [Fact]
        public void Negotiate_NoMatch_ReturnsEmpty()
        {
            var registry = new TransportRegistry();
            registry.Add(new FakeClientTransport("long-polling"));

            Assert.Empty(registry.Negotiate(Requested("websocket"), "1.0"));
        }

        [Fact]
        public void Negotiate_ExcludesTransportsThatRejectTheBayeuxVersion()
        {
            var registry = new TransportRegistry();
            var accepting = new VersionTransport("new", "2.0");
            registry.Add(new VersionTransport("old", "1.0"));
            registry.Add(accepting);

            var result = registry.Negotiate(Requested("old", "new"), "2.0");

            Assert.Equal(new ClientTransport[] { accepting }, result);
        }

        [Fact]
        public void Negotiate_PlainStringRequestedType_Throws()
        {
            var registry = new TransportRegistry();
            registry.Add(new FakeClientTransport("long-polling"));

            // CHARACTERIZATION: suspected bug — only JValue items are accepted despite IEnumerable<object>
            Assert.Throws<InvalidCastException>(() => registry.Negotiate(new object[] { "long-polling" }, "1.0"));
        }

        [Fact]
        public void GetTransport_KnownUnknownAndEmpty()
        {
            var registry = new TransportRegistry();
            var transport = new FakeClientTransport("long-polling");
            registry.Add(transport);

            Assert.Same(transport, registry.GetTransport("long-polling"));
            Assert.Null(registry.GetTransport("websocket"));
            Assert.Throws<ArgumentNullException>(() => registry.GetTransport(null));
            Assert.Throws<ArgumentNullException>(() => registry.GetTransport(string.Empty));
        }

        [Fact]
        public void ToString_ListsAllowedAndKnownTransports()
        {
            var registry = new TransportRegistry();
            var transport = new FakeClientTransport("long-polling");
            registry.Add(transport);
            registry.Add(new FakeClientTransport("other"));

            var text = registry.ToString();

            Assert.Contains("AllowedTransports: ['long-polling', 'other']", text);
            Assert.Contains($"+- 'long-polling': {transport}", text);
            Assert.Contains("+- 'other': ", text);
        }

        private static IEnumerable<object> Requested(params string[] names)
            => names.Select(n => (object)new JValue(n)).ToList();

        private sealed class VersionTransport : ClientTransport
        {
            private readonly string _version;

            public VersionTransport(string name, string version)
                : base(name, null)
            {
                _version = version;
            }

            public override bool IsSending => false;

            public override void Abort()
            {
            }

            public override bool Accept(string version) => version == _version;

            public override void Reset()
            {
            }

            public override void Send(ITransportListener listener, IList<global::CometD.NetCore.Bayeux.IMutableMessage> messages, int requestTimeOut)
            {
            }
        }
    }
}
