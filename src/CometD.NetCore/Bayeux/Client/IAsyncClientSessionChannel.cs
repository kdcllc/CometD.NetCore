namespace CometD.NetCore.Bayeux.Client
{
    /// <summary>
    /// A <see cref="IClientSessionChannel"/> that also supports <see cref="IAsyncMessageListener"/> subscriptions.
    /// </summary>
    public interface IAsyncClientSessionChannel : IClientSessionChannel
    {
        /// <summary>
        /// Subscribes an asynchronous listener. Sync and async listeners share one subscription count:
        /// the first listener of either kind sends <c>/meta/subscribe</c>.
        /// </summary>
        /// <param name="listener">The listener to subscribe.</param>
        void Subscribe(IAsyncMessageListener listener);

        /// <summary>
        /// Unsubscribes an asynchronous listener. Sync and async listeners share one subscription count:
        /// removing the last listener of either kind sends <c>/meta/unsubscribe</c>.
        /// </summary>
        /// <param name="listener">The listener to unsubscribe.</param>
        void Unsubscribe(IAsyncMessageListener listener);
    }
}
