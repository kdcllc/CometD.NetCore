using System;

namespace CometD.NetCore.Bayeux.Client
{
    /// <summary>
    /// Extension methods to subscribe <see cref="IAsyncMessageListener"/> instances on a
    /// <see cref="IClientSessionChannel"/>.
    /// </summary>
    public static class AsyncChannelExtensions
    {
        /// <summary>Subscribes an asynchronous listener on the channel.</summary>
        /// <param name="channel">The channel; must implement <see cref="IAsyncClientSessionChannel"/>.</param>
        /// <param name="listener">The listener to subscribe.</param>
        /// <exception cref="ArgumentNullException"><paramref name="channel"/> or <paramref name="listener"/> is null.</exception>
        /// <exception cref="NotSupportedException">The channel does not implement <see cref="IAsyncClientSessionChannel"/>.</exception>
        public static void Subscribe(this IClientSessionChannel channel, IAsyncMessageListener listener)
        {
            Resolve(channel, listener).Subscribe(listener);
        }

        /// <summary>Unsubscribes an asynchronous listener from the channel.</summary>
        /// <param name="channel">The channel; must implement <see cref="IAsyncClientSessionChannel"/>.</param>
        /// <param name="listener">The listener to unsubscribe.</param>
        /// <exception cref="ArgumentNullException"><paramref name="channel"/> or <paramref name="listener"/> is null.</exception>
        /// <exception cref="NotSupportedException">The channel does not implement <see cref="IAsyncClientSessionChannel"/>.</exception>
        public static void Unsubscribe(this IClientSessionChannel channel, IAsyncMessageListener listener)
        {
            Resolve(channel, listener).Unsubscribe(listener);
        }

        private static IAsyncClientSessionChannel Resolve(IClientSessionChannel channel, IAsyncMessageListener listener)
        {
            if (channel == null)
            {
                throw new ArgumentNullException(nameof(channel));
            }

            if (listener == null)
            {
                throw new ArgumentNullException(nameof(listener));
            }

            if (channel is IAsyncClientSessionChannel asyncChannel)
            {
                return asyncChannel;
            }

            throw new NotSupportedException(
                $"Channel type '{channel.GetType().FullName}' does not support asynchronous listeners (it does not implement {nameof(IAsyncClientSessionChannel)}).");
        }
    }
}
