using System;
using System.Collections.Generic;
using CometD.NetCore.PubSub.Internal;
using Google.Protobuf;
using Xunit;
using Proto = Eventbus.V1;

namespace CometD.NetCore.PubSub.Tests.Avro
{
    public sealed class CdcBitmapTests
    {
        private readonly AvroCodec _codec = new AvroCodec();

        [Fact]
        public void CreateEvent_TopLevelBitmap_MapsBitsToSchemaPositions()
        {
            // 0x0212 = bits 1, 4 and 9.
            var result = Create(new[] { "0x0212" });

            Assert.Equal(new[] { "Name", "F4", "F9" }, result.ChangedFields);
        }

        [Fact]
        public void CreateEvent_NestedBitmap_UsesParentDotChild()
        {
            // Top level: bit 2. Field 1 (Name): 0x6 = bits 1 and 2.
            var result = Create(new[] { "0x04", "1-0x06" });

            Assert.Equal(new[] { "F2", "Name.FirstName", "Name.LastName" }, result.ChangedFields);
        }

        [Fact]
        public void CreateEvent_AllNestedBitsSet_CollapsesToParent()
        {
            var result = Create(new[] { "0x04", "1-0x07" });

            Assert.Equal(new[] { "F2", "Name" }, result.ChangedFields);
        }

        [Fact]
        public void CreateEvent_NulledAndDiffFields_AreDecodedSeparately()
        {
            var result = Create(new string[0], new[] { "0x800" }, new[] { "1-0x01" });

            Assert.Empty(result.ChangedFields);
            Assert.Equal(new[] { "F11" }, result.NulledFields);
            Assert.Equal(new[] { "Name.Salutation" }, result.DiffFields);
        }

        [Fact]
        public void CreateEvent_BitsAndParentsOutsideSchema_AreIgnored()
        {
            // 0x1004 = bits 2 and 12 (12 is past the last field); 99 is no field; field 2 is not compound.
            var result = Create(new[] { "0x1004", "99-0x01", "2-0x01" });

            Assert.Equal(new[] { "F2" }, result.ChangedFields);
        }

        [Theory]
        [InlineData("F2")]
        [InlineData("0xZZ")]
        public void CreateEvent_MalformedBitmap_Throws(string entry)
        {
            Assert.Throws<FormatException>(() => Create(new[] { entry }));
        }

        [Fact]
        public void CreateEvent_PopulatesEventMetadata()
        {
            var result = Create(new[] { "0x04" });

            Assert.Equal("/data/ContactChangeEvent", result.Topic);
            Assert.Equal("event-1", result.EventId);
            Assert.Equal("cdc", result.SchemaId);
            Assert.Equal(new byte[] { 9, 8 }, result.ReplayId.ToArray());
            Assert.NotEmpty(result.Payload.ToArray());
            var header = Assert.IsAssignableFrom<IReadOnlyDictionary<string, object>>(result.Fields["ChangeEventHeader"]);
            Assert.Equal("Contact", header["entityName"]);
        }

        [Fact]
        public void CreateEvent_WithoutChangeEventHeader_HasEmptyBitmapFields()
        {
            const string schema = @"{""type"":""record"",""name"":""E"",""fields"":[{""name"":""A"",""type"":""string""}]}";
            var payload = _codec.Encode("plain", schema, new Dictionary<string, object> { ["A"] = "a" });

            var result = _codec.CreateEvent("/event/E", Consumer("plain", payload), schema);

            Assert.Empty(result.ChangedFields);
            Assert.Empty(result.NulledFields);
            Assert.Empty(result.DiffFields);
        }

        private static Proto.ConsumerEvent Consumer(string schemaId, byte[] payload)
        {
            return new Proto.ConsumerEvent
            {
                Event = new Proto.ProducerEvent { Id = "event-1", SchemaId = schemaId, Payload = ByteString.CopyFrom(payload) },
                ReplayId = ByteString.CopyFrom(9, 8)
            };
        }

        private PubSubEvent Create(string[] changed, string[] nulled = null, string[] diff = null)
        {
            var header = new Dictionary<string, object>
            {
                ["entityName"] = "Contact",
                ["changedFields"] = changed,
                ["nulledFields"] = nulled ?? new string[0],
                ["diffFields"] = diff ?? new string[0]
            };
            var payload = _codec.Encode(
                "cdc",
                TestSchemas.ChangeEvent,
                new Dictionary<string, object> { ["ChangeEventHeader"] = header });

            return _codec.CreateEvent("/data/ContactChangeEvent", Consumer("cdc", payload), TestSchemas.ChangeEvent);
        }
    }
}
