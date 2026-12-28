using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Avro;
using Avro.Generic;
using Avro.IO;
using Proto = Eventbus.V1;

namespace CometD.NetCore.PubSub.Internal
{
    /// <summary>
    /// A thread-safe generic Avro codec for event payloads. Each schema is parsed once per schema ID.
    /// </summary>
    internal sealed class AvroCodec
    {
        private const string ChangeEventHeader = "ChangeEventHeader";

        private readonly ConcurrentDictionary<string, Lazy<Schema>> _schemas =
            new ConcurrentDictionary<string, Lazy<Schema>>(StringComparer.Ordinal);

        /// <summary>Gets the parsed schema for a schema ID, parsing the JSON on first use.</summary>
        public Schema GetSchema(string schemaId, string schemaJson)
        {
            if (schemaId == null)
            {
                throw new ArgumentNullException(nameof(schemaId));
            }

            var entry = _schemas.GetOrAdd(
                schemaId,
                _ => new Lazy<Schema>(() => Schema.Parse(schemaJson), LazyThreadSafetyMode.ExecutionAndPublication));
            try
            {
                return entry.Value;
            }
            catch
            {
                // Do not cache a failed parse.
                _schemas.TryRemove(schemaId, out _);
                throw;
            }
        }

        /// <summary>Decodes an Avro binary record payload.</summary>
        public IReadOnlyDictionary<string, object> Decode(string schemaId, string schemaJson, ReadOnlyMemory<byte> payload)
        {
            var schema = GetRecordSchema(schemaId, schemaJson);
            if (!MemoryMarshal.TryGetArray(payload, out var segment) || segment.Array == null)
            {
                segment = new ArraySegment<byte>(payload.ToArray());
            }

            using var stream = new MemoryStream(segment.Array, segment.Offset, segment.Count, writable: false);
            var reader = new GenericDatumReader<GenericRecord>(schema, schema);
            var record = reader.Read(null, new BinaryDecoder(stream));
            return (IReadOnlyDictionary<string, object>)ToClr(record);
        }

        /// <summary>
        /// Encodes a record as Avro binary. Missing nullable fields are written as null. Keys that are not
        /// in the schema are ignored.
        /// </summary>
        /// <exception cref="ArgumentException">A required field is missing, or a value does not fit its type.</exception>
        public byte[] Encode(string schemaId, string schemaJson, IReadOnlyDictionary<string, object> fields)
        {
            if (fields == null)
            {
                throw new ArgumentNullException(nameof(fields));
            }

            var schema = GetRecordSchema(schemaId, schemaJson);
            var record = ToRecord(schema, fields, null);
            using var stream = new MemoryStream();
            var writer = new GenericDatumWriter<GenericRecord>(schema);
            writer.Write(record, new BinaryEncoder(stream));
            return stream.ToArray();
        }

        /// <summary>Decodes a consumed event, including the change data capture bitmap fields.</summary>
        public PubSubEvent CreateEvent(string topic, Proto.ConsumerEvent consumerEvent, string schemaJson)
        {
            if (consumerEvent?.Event == null)
            {
                throw new ArgumentNullException(nameof(consumerEvent));
            }

            var producer = consumerEvent.Event;
            var payload = producer.Payload.Memory;
            var fields = Decode(producer.SchemaId, schemaJson, payload);
            var schema = GetRecordSchema(producer.SchemaId, schemaJson);

            IReadOnlyDictionary<string, object> header = null;
            if (fields.TryGetValue(ChangeEventHeader, out var value))
            {
                header = value as IReadOnlyDictionary<string, object>;
            }

            return new PubSubEvent(
                topic,
                producer.Id,
                consumerEvent.ReplayId.Memory,
                producer.SchemaId,
                payload,
                fields,
                DecodeBitmap(schema, header, "changedFields"),
                DecodeBitmap(schema, header, "nulledFields"),
                DecodeBitmap(schema, header, "diffFields"));
        }

        private static IReadOnlyList<string> DecodeBitmap(RecordSchema schema, IReadOnlyDictionary<string, object> header, string name)
        {
            if (header != null && header.TryGetValue(name, out var value) && value is IReadOnlyList<object> entries)
            {
                return CdcBitmapDecoder.Decode(schema, entries);
            }

            return Array.Empty<string>();
        }

        private static object ToClr(object value)
        {
            switch (value)
            {
                case GenericRecord record:
                    var result = new Dictionary<string, object>(StringComparer.Ordinal);
                    foreach (var field in record.Schema.Fields)
                    {
                        record.TryGetValue(field.Name, out var item);
                        result[field.Name] = ToClr(item);
                    }

                    return result;
                case GenericEnum symbol:
                    return symbol.Value;
                case GenericFixed bytes:
                    return bytes.Value;
                case IDictionary<string, object> map:
                    var copy = new Dictionary<string, object>(map.Count, StringComparer.Ordinal);
                    foreach (var pair in map)
                    {
                        copy[pair.Key] = ToClr(pair.Value);
                    }

                    return copy;
                case object[] array:
                    var items = new object[array.Length];
                    for (var i = 0; i < array.Length; i++)
                    {
                        items[i] = ToClr(array[i]);
                    }

                    return items;
                default:
                    return value;
            }
        }

        private static GenericRecord ToRecord(RecordSchema schema, IReadOnlyDictionary<string, object> fields, string path)
        {
            var record = new GenericRecord(schema);
            foreach (var field in schema.Fields)
            {
                var name = path == null ? field.Name : path + "." + field.Name;
                if (!fields.TryGetValue(field.Name, out var value) && !IsNullable(field.Schema))
                {
                    throw new ArgumentException($"Required field '{name}' is missing.", nameof(fields));
                }

                record.Add(field.Name, ToAvro(field.Schema, value, name));
            }

            return record;
        }

        private static bool IsNullable(Schema schema)
        {
            if (schema is UnionSchema union)
            {
                foreach (var branch in union.Schemas)
                {
                    if (branch.Tag == Schema.Type.Null)
                    {
                        return true;
                    }
                }

                return false;
            }

            return schema.Tag == Schema.Type.Null;
        }

        private static object ToAvro(Schema schema, object value, string path)
        {
            if (value == null)
            {
                return IsNullable(schema) ? null : throw new ArgumentException($"Required field '{path}' is null.");
            }

            switch (schema.Tag)
            {
                case Schema.Type.Union:
                    return ToUnion((UnionSchema)schema, value, path);
                case Schema.Type.Boolean when value is bool:
                case Schema.Type.String when value is string:
                case Schema.Type.Bytes when value is byte[]:
                case Schema.Type.Logical when ((LogicalSchema)schema).LogicalType.IsInstanceOfLogicalType(value):
                    return value;
                case Schema.Type.Int:
                    return ToNumber(value, typeof(int), path);
                case Schema.Type.Long:
                    return ToNumber(value, typeof(long), path);
                case Schema.Type.Float:
                    return ToNumber(value, typeof(float), path);
                case Schema.Type.Double:
                    return ToNumber(value, typeof(double), path);
                case Schema.Type.Record:
                case Schema.Type.Error:
                    if (value is IReadOnlyDictionary<string, object> nested)
                    {
                        return ToRecord((RecordSchema)schema, nested, path);
                    }

                    break;
                case Schema.Type.Enumeration:
                    var enumeration = (EnumSchema)schema;
                    if (value is string symbol && enumeration.Contains(symbol))
                    {
                        return new GenericEnum(enumeration, symbol);
                    }

                    break;
                case Schema.Type.Fixed:
                    var fixedSchema = (FixedSchema)schema;
                    if (value is byte[] bytes && bytes.Length == fixedSchema.Size)
                    {
                        return new GenericFixed(fixedSchema, bytes);
                    }

                    break;
                case Schema.Type.Array:
                    if (value is System.Collections.IEnumerable sequence && !(value is string) && !(value is byte[]))
                    {
                        var itemSchema = ((ArraySchema)schema).ItemSchema;
                        var items = new List<object>();
                        foreach (var item in sequence)
                        {
                            items.Add(ToAvro(itemSchema, item, $"{path}[{items.Count}]"));
                        }

                        return items.ToArray();
                    }

                    break;
                case Schema.Type.Map:
                    if (value is IEnumerable<KeyValuePair<string, object>> pairs)
                    {
                        var valueSchema = ((MapSchema)schema).ValueSchema;
                        var map = new Dictionary<string, object>(StringComparer.Ordinal);
                        foreach (var pair in pairs)
                        {
                            map[pair.Key] = ToAvro(valueSchema, pair.Value, $"{path}.{pair.Key}");
                        }

                        return map;
                    }

                    break;
            }

            throw Mismatch(schema, value, path);
        }

        private static object ToUnion(UnionSchema union, object value, string path)
        {
            var candidates = new List<Schema>();
            foreach (var branch in union.Schemas)
            {
                if (branch.Tag == Schema.Type.Null)
                {
                    continue;
                }

                // A branch with the value's own type wins over one that needs a numeric coercion.
                if (IsExactNumber(branch.Tag, value))
                {
                    return value;
                }

                candidates.Add(branch);
            }

            // With one possible branch, let its error (e.g. a missing nested field) surface.
            if (candidates.Count == 1)
            {
                return ToAvro(candidates[0], value, path);
            }

            foreach (var branch in candidates)
            {
                try
                {
                    return ToAvro(branch, value, path);
                }
                catch (ArgumentException)
                {
                    // Try the next branch.
                }
            }

            throw Mismatch(union, value, path);
        }

        private static bool IsExactNumber(Schema.Type tag, object value)
        {
            return (tag == Schema.Type.Int && value is int)
                || (tag == Schema.Type.Long && value is long)
                || (tag == Schema.Type.Float && value is float)
                || (tag == Schema.Type.Double && value is double);
        }

        private static object ToNumber(object value, System.Type target, string path)
        {
            if (value is sbyte || value is byte || value is short || value is ushort || value is int || value is uint
                || value is long || value is ulong || value is float || value is double || value is decimal)
            {
                try
                {
                    // Lossless only: the converted value must convert back to the original.
                    var converted = Convert.ChangeType(value, target, System.Globalization.CultureInfo.InvariantCulture);
                    var back = Convert.ChangeType(converted, value.GetType(), System.Globalization.CultureInfo.InvariantCulture);
                    if (back.Equals(value))
                    {
                        return converted;
                    }
                }
                catch (OverflowException)
                {
                    // Out of range: reported below.
                }
            }

            throw new ArgumentException(
                $"Field '{path}': a {value.GetType().Name} value cannot be converted to {target.Name} without loss.");
        }

        private static ArgumentException Mismatch(Schema schema, object value, string path)
        {
            return new ArgumentException($"Field '{path}': a {value.GetType().Name} value does not fit Avro type {schema.Tag}.");
        }

        private RecordSchema GetRecordSchema(string schemaId, string schemaJson)
        {
            return GetSchema(schemaId, schemaJson) as RecordSchema
                ?? throw new ArgumentException($"Schema '{schemaId}' is not a record schema.", nameof(schemaJson));
        }
    }
}
