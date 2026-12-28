using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;

namespace CometD.NetCore.PubSub
{
    /// <summary>
    /// A thread-safe, process-local <see cref="IReplayIdStore"/>.
    /// </summary>
    public sealed class InMemoryReplayIdStore : IReplayIdStore
    {
        private readonly ConcurrentDictionary<string, byte[]> _replayIds =
            new ConcurrentDictionary<string, byte[]>(StringComparer.Ordinal);

        /// <inheritdoc/>
        public ValueTask<ReadOnlyMemory<byte>?> GetAsync(string topic, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(topic);

            if (cancellationToken.IsCancellationRequested)
            {
                return ValueTask.FromCanceled<ReadOnlyMemory<byte>?>(cancellationToken);
            }

            // A null byte[] would convert to an empty, non-null memory, so the miss is explicit.
            return new ValueTask<ReadOnlyMemory<byte>?>(
                _replayIds.TryGetValue(topic, out var replayId)
                    ? new ReadOnlyMemory<byte>(replayId)
                    : (ReadOnlyMemory<byte>?)null);
        }

        /// <inheritdoc/>
        public ValueTask SetAsync(string topic, ReadOnlyMemory<byte> replayId, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(topic);

            if (cancellationToken.IsCancellationRequested)
            {
                return ValueTask.FromCanceled(cancellationToken);
            }

            // Copy: the caller may reuse its buffer.
            _replayIds[topic] = replayId.ToArray();
            return ValueTask.CompletedTask;
        }
    }
}
