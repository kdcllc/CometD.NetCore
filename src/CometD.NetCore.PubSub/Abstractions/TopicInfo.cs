namespace CometD.NetCore.PubSub
{
    /// <summary>
    /// Information about a topic.
    /// </summary>
    public class TopicInfo
    {
        /// <summary>Initializes a new instance of the <see cref="TopicInfo"/> class.</summary>
        /// <param name="topicName">The topic name.</param>
        /// <param name="schemaId">The current schema ID.</param>
        /// <param name="canPublish">Whether publishing is allowed.</param>
        /// <param name="canSubscribe">Whether subscribing is allowed.</param>
        public TopicInfo(string topicName, string schemaId, bool canPublish, bool canSubscribe)
        {
            TopicName = topicName;
            SchemaId = schemaId;
            CanPublish = canPublish;
            CanSubscribe = canSubscribe;
        }

        /// <summary>Gets the topic name.</summary>
        public string TopicName { get; }

        /// <summary>Gets the current schema ID.</summary>
        public string SchemaId { get; }

        /// <summary>Gets a value indicating whether publishing is allowed.</summary>
        public bool CanPublish { get; }

        /// <summary>Gets a value indicating whether subscribing is allowed.</summary>
        public bool CanSubscribe { get; }
    }
}
