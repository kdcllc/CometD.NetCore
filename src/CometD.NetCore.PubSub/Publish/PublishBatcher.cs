using System;
using System.Collections.Generic;
using Google.Protobuf;
using Proto = Eventbus.V1;

namespace CometD.NetCore.PubSub.Internal
{
    /// <summary>
    /// The publish size limits.
    /// </summary>
    internal static class PublishBatcher
    {
        /// <summary>The largest encoded event payload.</summary>
        public const int MaxEventBytes = 1024 * 1024;

        /// <summary>The largest serialized publish request.</summary>
        public const int MaxRequestBytes = 3 * 1024 * 1024;

        /// <summary>The largest recommended number of events in one call.</summary>
        public const int RecommendedMaxEvents = 200;

        /// <summary>
        /// Splits events, in order, into requests of at most <see cref="MaxRequestBytes"/> bytes each.
        /// </summary>
        public static IReadOnlyList<Proto.PublishRequest> Split(string topic, IReadOnlyList<Proto.ProducerEvent> events)
        {
            var requests = new List<Proto.PublishRequest>();
            Proto.PublishRequest current = null;
            var size = 0;

            foreach (var producerEvent in events)
            {
                // One tag byte for the events field, then the length-prefixed event.
                var eventSize = 1 + CodedOutputStream.ComputeMessageSize(producerEvent);
                if (current == null || (current.Events.Count > 0 && size + eventSize > MaxRequestBytes))
                {
                    current = new Proto.PublishRequest { TopicName = topic };
                    size = current.CalculateSize();
                    requests.Add(current);
                }

                current.Events.Add(producerEvent);
                size += eventSize;
            }

            return requests;
        }
    }
}
