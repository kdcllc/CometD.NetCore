using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CometD.NetCore.PubSub.Tests.Client
{
    /// <summary>
    /// Returns token-1 first, and a new numbered token on every forced refresh.
    /// </summary>
    internal sealed class FakeAuthProvider : IPubSubAuthProvider
    {
        private readonly List<bool> _calls = new List<bool>();
        private int _version = 1;

        public TaskCompletionSource Release { get; set; }

        public IReadOnlyList<bool> Calls
        {
            get
            {
                lock (_calls)
                {
                    return _calls.ToArray();
                }
            }
        }

        public async ValueTask<PubSubAuth> GetAuthAsync(bool forceRefresh, CancellationToken cancellationToken)
        {
            int version;
            lock (_calls)
            {
                _calls.Add(forceRefresh);
                version = forceRefresh ? ++_version : _version;
            }

            if (Release != null)
            {
                await Release.Task.WaitAsync(cancellationToken);
            }

            return new PubSubAuth($"token-{version}", "https://instance.example", "org-1");
        }
    }
}
