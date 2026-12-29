using System;
using System.Collections.Generic;

namespace CometD.NetCore.Bayeux
{
    /// <summary> The mutable version of a <see cref="IMessage"/>.</summary>
    public interface IMutableMessage : IMessage
    {
        /// <summary>
        /// Channel.
        /// </summary>
        /// <value>the channel of this message.</value>
        new string Channel { get; set; }

        /// <summary>
        /// Subscription.
        /// </summary>
        /// <value>the subscription of this message.</value>
        new string Subscription { get; set; }

        /// <summary>
        /// ReplayId.
        /// </summary>
        /// <value>the replayid of this message.</value>
        [Obsolete("Replay IDs are opaque. Use ReplayToken (DictionaryMessage.ReplayToken, AbstractSessionChannel.ReplayToken, AbstractClientSession.GetChannel(string, ReplayToken)).")]
        new long ReplayId { get; set; }

        /// <summary>
        /// ClientId.
        /// </summary>
        /// <value>the client id of this message.</value>
        new string ClientId { get; set; }

        /// <summary>
        /// Data.
        /// </summary>
        /// <value>the data of this message.</value>
        new object Data { get; set; }

        /// <summary>
        /// Id.
        /// </summary>
        /// <value>the id of this message.</value>
        new string Id { get; set; }

        /// <summary>
        /// The successfulness of this message.
        /// </summary>
        new bool Successful { get; set; }

        /// <summary> Convenience method to retrieve the advice field and create it if it does not exist.</summary>
        /// <param name="create">whether to create the advice field if it does not exist.
        /// </param>
        /// <returns> the advice of the message.
        /// </returns>
        IDictionary<string, object> GetAdvice(bool create);

        /// <summary> Convenience method to retrieve the data field and create it if it does not exist.</summary>
        /// <param name="create">whether to create the data field if it does not exist.
        /// </param>
        /// <returns> the data of the message.
        /// </returns>
        IDictionary<string, object> GetDataAsDictionary(bool create);

        /// <summary> Convenience method to retrieve the ext field and create it if it does not exist.</summary>
        /// <param name="create">whether to create the ext field if it does not exist.
        /// </param>
        /// <returns> the ext of the message.
        /// </returns>
        IDictionary<string, object> GetExt(bool create);
    }
}
