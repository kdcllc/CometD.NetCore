using System.Threading;
using System.Threading.Tasks;

namespace CometD.NetCore.Bayeux.Client
{
    /// <summary>
    /// An asynchronous listener for messages on a <see cref="IClientSessionChannel"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This interface intentionally does not derive from <see cref="IClientSessionChannelListener"/>,
    /// so it cannot be passed to <c>AddListener</c>; register it with <c>Subscribe</c>.
    /// </para>
    /// <para>
    /// Invocations are serialized client-wide in arrival order, and the next <c>/meta/connect</c>
    /// waits for the returned task to complete. The cancellation token is cancelled on
    /// Disconnect, Abort and Dispose. Exceptions thrown by the listener are logged and swallowed.
    /// Wildcard channels are not supported.
    /// </para>
    /// <para>
    /// Deadlock warning: a listener must not await anything that needs the next <c>/meta/connect</c>
    /// (for example a reply on another channel), and must finish within the server's
    /// <c>maxInterval</c>, otherwise the session expires.
    /// </para>
    /// <para>
    /// A type implementing both <see cref="IMessageListener"/> and <see cref="IAsyncMessageListener"/>
    /// binds to the synchronous instance <c>Subscribe</c> on <see cref="IClientSessionChannel"/>, and the
    /// call is ambiguous (CS0121) when made on <c>AbstractSessionChannel</c>. To subscribe it as
    /// asynchronous, cast it to <see cref="IAsyncMessageListener"/>.
    /// </para>
    /// </remarks>
    public interface IAsyncMessageListener
    {
        /// <summary>Callback invoked when a message is received on the given channel.</summary>
        /// <param name="channel">The channel that received the message.</param>
        /// <param name="message">The message received.</param>
        /// <param name="cancellationToken">Cancelled on Disconnect, Abort or Dispose.</param>
        /// <returns>A task that completes when the message has been processed.</returns>
        Task OnMessageAsync(IClientSessionChannel channel, IMessage message, CancellationToken cancellationToken);
    }
}
