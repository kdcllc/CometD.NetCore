using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;

namespace CometD.NetCore.PubSub
{
    /// <summary>
    /// Beta: an event received through a managed event subscription. Salesforce offers ManagedSubscribe as an open beta.
    /// </summary>
    [Experimental("COMETDPUBSUB001")]
    public class ManagedPubSubEvent : PubSubEvent
    {
        private readonly Func<CancellationToken, Task> _commit;

        internal ManagedPubSubEvent(
            string topic,
            string eventId,
            ReadOnlyMemory<byte> replayId,
            string schemaId,
            ReadOnlyMemory<byte> payload,
            IReadOnlyDictionary<string, object> fields,
            IReadOnlyList<string> changedFields,
            IReadOnlyList<string> nulledFields,
            IReadOnlyList<string> diffFields,
            Func<CancellationToken, Task> commit)
            : base(topic, eventId, replayId, schemaId, payload, fields, changedFields, nulledFields, diffFields)
        {
            _commit = commit ?? throw new ArgumentNullException(nameof(commit));
        }

        /// <summary>Commits the replay ID of this event.</summary>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A task.</returns>
        public Task CommitAsync(CancellationToken cancellationToken)
        {
            return _commit(cancellationToken);
        }
    }
}
