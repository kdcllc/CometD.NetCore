namespace CometD.NetCore.PubSub
{
    /// <summary>
    /// Where a subscription starts.
    /// </summary>
    public enum ReplayPreset
    {
        /// <summary>At the tip of the stream.</summary>
        Latest = 0,

        /// <summary>At the earliest retained event.</summary>
        Earliest = 1,

        /// <summary>After a given replay ID.</summary>
        Custom = 2,
    }
}
