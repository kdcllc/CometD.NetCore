namespace CometD.NetCore.PubSub
{
    /// <summary>
    /// What to do when the server rejects a replay ID as invalid or expired.
    /// </summary>
    public enum InvalidReplayIdPolicy
    {
        /// <summary>Resubscribe at the tip of the stream.</summary>
        FallbackToLatest = 0,

        /// <summary>Resubscribe at the earliest retained event.</summary>
        FallbackToEarliest = 1,

        /// <summary>Throw a <see cref="PubSubException"/>.</summary>
        Throw = 2,
    }
}
