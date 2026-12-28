using System;
using System.Collections.Generic;

namespace CometD.NetCore.PubSub
{
    /// <summary>
    /// An event received from a topic.
    /// </summary>
    public class PubSubEvent
    {
        internal PubSubEvent(
            string topic,
            string eventId,
            ReadOnlyMemory<byte> replayId,
            string schemaId,
            ReadOnlyMemory<byte> payload,
            IReadOnlyDictionary<string, object> fields,
            IReadOnlyList<string> changedFields,
            IReadOnlyList<string> nulledFields,
            IReadOnlyList<string> diffFields)
        {
            Topic = topic;
            EventId = eventId;
            ReplayId = replayId;
            SchemaId = schemaId;
            Payload = payload;
            Fields = fields;
            ChangedFields = changedFields ?? Array.Empty<string>();
            NulledFields = nulledFields ?? Array.Empty<string>();
            DiffFields = diffFields ?? Array.Empty<string>();
        }

        /// <summary>Gets the topic name.</summary>
        public string Topic { get; }

        /// <summary>Gets the event ID.</summary>
        public string EventId { get; }

        /// <summary>Gets the replay ID. It is opaque.</summary>
        public ReadOnlyMemory<byte> ReplayId { get; }

        /// <summary>Gets the schema ID of the payload.</summary>
        public string SchemaId { get; }

        /// <summary>Gets the raw Avro payload.</summary>
        public ReadOnlyMemory<byte> Payload { get; }

        /// <summary>Gets the decoded fields.</summary>
        public IReadOnlyDictionary<string, object> Fields { get; }

        /// <summary>Gets the changed field names; empty unless change data capture.</summary>
        public IReadOnlyList<string> ChangedFields { get; }

        /// <summary>Gets the nulled field names; empty unless change data capture.</summary>
        public IReadOnlyList<string> NulledFields { get; }

        /// <summary>Gets the diff field names; empty unless change data capture.</summary>
        public IReadOnlyList<string> DiffFields { get; }
    }
}
