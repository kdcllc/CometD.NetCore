using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace CometD.NetCore.PubSub.Internal
{
    /// <summary>
    /// Caches the credentials and refreshes them single-flight, keyed on their generation number.
    /// </summary>
    internal sealed class AuthCredentialCache
    {
        // Not disposed: calls still in flight when the client is disposed may release it.
        private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);
        private readonly IPubSubAuthProvider _provider;
        private readonly ILogger _logger;
        private AuthCredentials _current;

        public AuthCredentialCache(IPubSubAuthProvider provider, ILogger logger)
        {
            _provider = provider;
            _logger = logger;
        }

        /// <summary>Gets the cached credentials, asking the provider only the first time.</summary>
        public async Task<AuthCredentials> GetAsync(CancellationToken cancellationToken)
        {
            var current = Volatile.Read(ref _current);
            if (current != null)
            {
                return current;
            }

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_current == null)
                {
                    await LoadAsync(false, 1, cancellationToken).ConfigureAwait(false);
                }

                return _current;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Refreshes the credentials if they are still the ones that were rejected; otherwise returns the newer ones.
        /// </summary>
        /// <param name="rejected">The credentials the failed call used, as returned by this cache.</param>
        /// <param name="cancellationToken">The cancellation token.</param>
        public async Task<AuthCredentials> RefreshAsync(AuthCredentials rejected, CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_current.Generation == rejected.Generation)
                {
                    _logger.LogInformation("refreshing credentials");
                    await LoadAsync(true, rejected.Generation + 1, cancellationToken).ConfigureAwait(false);
                }

                return _current;
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task LoadAsync(bool forceRefresh, long generation, CancellationToken cancellationToken)
        {
            var auth = await _provider.GetAuthAsync(forceRefresh, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException("The auth provider returned no credentials.");
            Volatile.Write(ref _current, new AuthCredentials(auth, generation));
        }
    }
}
