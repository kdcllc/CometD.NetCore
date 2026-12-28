using System.Threading;
using System.Threading.Tasks;

namespace CometD.NetCore.Bayeux.Client
{
    /// <summary>
    /// Supplies access tokens so the client can refresh authentication.
    /// </summary>
    public interface IAccessTokenProvider
    {
        /// <summary>
        /// Gets an access token.
        /// </summary>
        /// <param name="forceRefresh">
        /// <c>true</c> when the current token was rejected (401), so a new one must be obtained.
        /// </param>
        /// <param name="cancellationToken">Cancels the request.</param>
        /// <returns>The bare access token, without the "Bearer " prefix.</returns>
        Task<string> GetAccessTokenAsync(bool forceRefresh, CancellationToken cancellationToken);
    }
}
