using System.Threading;
using System.Threading.Tasks;

namespace CometD.NetCore.PubSub
{
    /// <summary>
    /// Supplies the Salesforce session values sent with every Pub/Sub API call.
    /// </summary>
    public interface IPubSubAuthProvider
    {
        /// <summary>Gets the authentication values.</summary>
        /// <param name="forceRefresh">True to discard any cached token, for example after it was rejected.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        /// <returns>The authentication values.</returns>
        ValueTask<PubSubAuth> GetAuthAsync(bool forceRefresh, CancellationToken cancellationToken);
    }
}
