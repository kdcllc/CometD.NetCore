using System;
using System.Collections.Generic;
using System.Globalization;
using Avro;

namespace CometD.NetCore.PubSub.Internal
{
    /// <summary>
    /// Maps Salesforce change data capture bitmap fields to field names.
    /// </summary>
    /// <remarks>
    /// Source: Salesforce Pub/Sub API Developer Guide, "Event Deserialization Considerations", and the official
    /// samples in github.com/forcedotcom/pub-sub-api (Java <c>utility/EventParser.java</c>, <c>expandBitmap</c>; Python
    /// <c>util/ChangeEventHeaderUtility.py</c>). Each bitmap is a hex number whose least significant bit is the
    /// field at position 0 of the schema. An entry <c>0x…</c> covers the top-level fields. An entry <c>N-0x…</c>
    /// covers the fields of the compound field at top-level position N; they are named <c>Parent.Child</c>.
    /// </remarks>
    internal static class CdcBitmapDecoder
    {
        /// <summary>Decodes bitmap entries to field names. Bits beyond the last schema field are ignored.</summary>
        /// <exception cref="FormatException">An entry is not a bitmap.</exception>
        public static IReadOnlyList<string> Decode(RecordSchema schema, IReadOnlyList<object> entries)
        {
            var names = new List<string>();
            foreach (var item in entries)
            {
                var entry = item as string ?? throw new FormatException("A CDC bitmap entry is not a string.");
                var dash = entry.IndexOf('-');
                if (dash < 0)
                {
                    AddNames(names, schema, entry, null);
                    continue;
                }

                var parentPosition = int.Parse(entry.Substring(0, dash), NumberStyles.None, CultureInfo.InvariantCulture);
                if (parentPosition >= schema.Fields.Count)
                {
                    continue;
                }

                var parent = schema.Fields[parentPosition];
                var child = AsRecord(parent.Schema);
                if (child != null)
                {
                    var start = names.Count;
                    AddNames(names, child, entry.Substring(dash + 1), parent.Name);

                    // Like the Java sample: when every nested field is set, report only the parent.
                    if (names.Count > start && names.Count - start == child.Fields.Count)
                    {
                        names.RemoveRange(start, names.Count - start);
                        names.Add(parent.Name);
                    }
                }
            }

            return names;
        }

        private static RecordSchema AsRecord(Schema schema)
        {
            if (schema is UnionSchema union)
            {
                foreach (var branch in union.Schemas)
                {
                    if (branch is RecordSchema record)
                    {
                        return record;
                    }
                }

                return null;
            }

            return schema as RecordSchema;
        }

        private static void AddNames(List<string> names, RecordSchema schema, string bitmap, string parent)
        {
            if (!bitmap.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                throw new FormatException("A CDC bitmap does not start with '0x'.");
            }

            // Walk from the rightmost (least significant) hex digit.
            var offset = 0;
            for (var i = bitmap.Length - 1; i >= 2; i--, offset += 4)
            {
                var nibble = int.Parse(bitmap.Substring(i, 1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
                for (var b = 0; b < 4; b++)
                {
                    var position = offset + b;
                    if ((nibble & (1 << b)) != 0 && position < schema.Fields.Count)
                    {
                        var name = schema.Fields[position].Name;
                        names.Add(parent == null ? name : parent + "." + name);
                    }
                }
            }
        }
    }
}
