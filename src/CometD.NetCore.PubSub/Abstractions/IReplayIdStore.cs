using System;
using System.Threading;
using System.Threading.Tasks;

namespace CometD.NetCore.PubSub
{
    /// <summary>
    /// Persists the last replay ID of each topic.
    /// </summary>
    public interface IReplayIdStore
    {
        /// <summary>Gets the stored replay ID of a topic.</summary>
        /// <param name="topic">The topic name.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The replay ID, or null when none is stored.</returns>
        ValueTask<ReadOnlyMemory<byte>?> GetAsync(string topic, CancellationToken cancellationToken);

        /// <summary>Stores the replay ID of a topic.</summary>
        /// <param name="topic">The topic name.</param>
        /// <param name="replayId">The replay ID.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>A task.</returns>
        ValueTask SetAsync(string topic, ReadOnlyMemory<byte> replayId, CancellationToken cancellationToken);
    }
}
