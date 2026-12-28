using System;
using System.Buffers;
using System.Collections.Generic;
using Avro;
using CometD.NetCore.PubSub.Internal;
using Xunit;

namespace CometD.NetCore.PubSub.Tests.Avro
{
    public sealed class AvroErrorPathTests
    {
        private const string Timestamp = @"{""type"":""long"",""logicalType"":""timestamp-millis""}";

        private readonly AvroCodec _codec = new AvroCodec();

        [Theory]
        [InlineData(@"{""type"":""enum"",""name"":""K"",""symbols"":[""A""]}", "Z")]
        [InlineData(@"{""type"":""fixed"",""name"":""H"",""size"":2}", "ab")]
        [InlineData(@"{""type"":""array"",""items"":""string""}", "not-an-array")]
        [InlineData(@"{""type"":""map"",""values"":""long""}", 5)]
        [InlineData(@"{""type"":""record"",""name"":""R"",""fields"":[]}", 5)]
        [InlineData(@"[""null"",""int"",""boolean""]", "text")]
        [InlineData(@"[""int"",""boolean""]", null)]
        public void Encode_A_Value_That_Does_Not_Fit_Names_The_Field(string type, object value)
        {
            var schema = Record(type);

            var error = Assert.Throws<ArgumentException>(
                () => _codec.Encode("s", schema, new Dictionary<string, object> { ["f"] = value }));

            Assert.Contains("'f'", error.Message);
        }

        [Theory]
        [InlineData(Timestamp, "2026-01-01")]
        [InlineData(Timestamp, 5L)]
        [InlineData(@"[""null""," + Timestamp + "]", "2026-01-01")]
        public void Encode_A_Value_That_Does_Not_Fit_A_Logical_Type_Names_The_Field(string type, object value)
        {
            var error = Assert.Throws<ArgumentException>(
                () => _codec.Encode("s", Record(type), new Dictionary<string, object> { ["f"] = value }));

            Assert.Contains("'f'", error.Message);
        }

        [Theory]
        [InlineData(Timestamp)]
        [InlineData(@"[""null""," + Timestamp + "]")]
        public void A_DateTime_Round_Trips_Through_A_Logical_Type(string type)
        {
            var schema = Record(type);
            var moment = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

            var payload = _codec.Encode("s", schema, new Dictionary<string, object> { ["f"] = moment });

            Assert.Equal(moment, _codec.Decode("s", schema, payload)["f"]);
        }

        [Fact]
        public void Encode_Without_A_Required_Union_Field_Throws()
        {
            var error = Assert.Throws<ArgumentException>(
                () => _codec.Encode("s", Record(@"[""int"",""boolean""]"), new Dictionary<string, object>()));

            Assert.Contains("'f' is missing", error.Message);
        }

        [Fact]
        public void Null_Arguments_Are_Rejected()
        {
            Assert.Throws<ArgumentNullException>("schemaId", () => _codec.GetSchema(null, "\"int\""));
            Assert.Throws<ArgumentNullException>("fields", () => _codec.Encode("s", Record("\"int\""), null));
            Assert.Throws<ArgumentNullException>("consumerEvent", () => _codec.CreateEvent("t", null, "\"int\""));
            Assert.Throws<ArgumentNullException>(
                "consumerEvent",
                () => _codec.CreateEvent("t", new Eventbus.V1.ConsumerEvent(), "\"int\""));
        }

        [Fact]
        public void A_Schema_That_Is_Not_A_Record_Is_Rejected()
        {
            var error = Assert.Throws<ArgumentException>(() => _codec.Decode("s", "\"int\"", new byte[] { 2 }));

            Assert.Contains("not a record", error.Message);
        }

        [Fact]
        public void Decode_Reads_A_Payload_That_Is_Not_Backed_By_An_Array()
        {
            using var memory = new UnexposedMemory(new byte[] { 14 });

            var result = _codec.Decode("s", Record("\"int\""), memory.Memory);

            Assert.Equal(7, result["f"]);
        }

        [Fact]
        public void A_Cdc_Entry_Under_A_Parent_Without_Nested_Fields_Is_Ignored()
        {
            var schema = (RecordSchema)Schema.Parse(
                @"{""type"":""record"",""name"":""T"",""fields"":[{""name"":""f"",""type"":[""null"",""string""]}]}");

            Assert.Empty(CdcBitmapDecoder.Decode(schema, new object[] { "0-0x01" }));
        }

        private static string Record(string type) =>
            @"{""type"":""record"",""name"":""T"",""fields"":[{""name"":""f"",""type"":" + type + "}]}";

        private sealed class UnexposedMemory : MemoryManager<byte>
        {
            private readonly byte[] _data;

            public UnexposedMemory(byte[] data)
            {
                _data = data;
            }

            public override Span<byte> GetSpan() => _data;

            public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

            public override void Unpin()
            {
            }

            protected override void Dispose(bool disposing)
            {
            }
        }
    }
}
