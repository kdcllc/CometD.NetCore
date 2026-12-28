using Grpc.Core;

namespace CometD.NetCore.PubSub.Internal
{
    /// <summary>
    /// One set of credentials and the generation number it was issued with.
    /// </summary>
    internal sealed class AuthCredentials
    {
        public AuthCredentials(PubSubAuth auth, long generation)
        {
            Auth = auth;
            Generation = generation;
        }

        public PubSubAuth Auth { get; }

        public long Generation { get; }

        /// <summary>Creates the call metadata. A new instance per call, because gRPC may add to it.</summary>
        public Metadata CreateMetadata()
        {
            return new Metadata
            {
                { "accesstoken", Auth.AccessToken },
                { "instanceurl", Auth.InstanceUrl },
                { "tenantid", Auth.TenantId },
            };
        }
    }
}
