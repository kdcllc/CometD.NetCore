using System;
using System.Collections.Generic;
using Avro;

namespace CometD.NetCore.PubSub.Internal
{
    /// <summary>
    /// Fills in the fields that platform event schemas require and a caller may omit.
    /// </summary>
    internal static class PlatformEventDefaults
    {
        private const string CreatedDate = "CreatedDate";
        private const string CreatedById = "CreatedById";

        /// <summary>
        /// Returns <paramref name="fields"/>, or a copy of its schema fields with the omitted
        /// <c>CreatedDate</c> and <c>CreatedById</c> added. The caller's dictionary is not changed.
        /// </summary>
        public static IReadOnlyDictionary<string, object> Apply(
            RecordSchema schema,
            IReadOnlyDictionary<string, object> fields,
            DateTimeOffset now)
        {
            var addDate = schema.TryGetField(CreatedDate, out var date) && !fields.ContainsKey(CreatedDate);
            var addUser = schema.TryGetField(CreatedById, out _) && !fields.ContainsKey(CreatedById);
            if (!addDate && !addUser)
            {
                return fields;
            }

            // Look each field up in the caller's dictionary, so that its key comparer still applies.
            var copy = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var field in schema.Fields)
            {
                if (fields.TryGetValue(field.Name, out var value))
                {
                    copy[field.Name] = value;
                }
            }

            if (addDate)
            {
                // A timestamp logical type is written from a DateTime; a plain long holds epoch milliseconds.
                copy[CreatedDate] = IsLogical(date.Schema)
                    ? now.UtcDateTime
                    : (object)now.ToUnixTimeMilliseconds();
            }

            if (addUser)
            {
                copy[CreatedById] = string.Empty;
            }

            return copy;
        }

        private static bool IsLogical(Schema schema)
        {
            if (schema is UnionSchema union)
            {
                foreach (var branch in union.Schemas)
                {
                    if (branch.Tag == Schema.Type.Logical)
                    {
                        return true;
                    }
                }

                return false;
            }

            return schema.Tag == Schema.Type.Logical;
        }
    }
}
