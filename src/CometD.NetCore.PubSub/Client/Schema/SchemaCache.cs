using System;
using System.Collections.Concurrent;

namespace CometD.NetCore.PubSub.Internal
{
    /// <summary>
    /// A thread-safe cache of schema JSON by schema ID. A schema ID never changes its schema, so entries do not expire.
    /// </summary>
    internal sealed class SchemaCache
    {
        private readonly ConcurrentDictionary<string, string> _schemas =
            new ConcurrentDictionary<string, string>(StringComparer.Ordinal);

        public bool TryGet(string schemaId, out string schemaJson) => _schemas.TryGetValue(schemaId, out schemaJson);

        public string Add(string schemaId, string schemaJson) => _schemas.GetOrAdd(schemaId, schemaJson);
    }
}
