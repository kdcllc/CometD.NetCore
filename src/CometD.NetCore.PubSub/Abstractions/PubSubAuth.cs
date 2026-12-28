using System;

namespace CometD.NetCore.PubSub
{
    /// <summary>
    /// The Salesforce session values for the Pub/Sub API.
    /// </summary>
    public sealed class PubSubAuth
    {
        /// <summary>Initializes a new instance of the <see cref="PubSubAuth"/> class.</summary>
        /// <param name="accessToken">The session access token.</param>
        /// <param name="instanceUrl">The Salesforce instance URL.</param>
        /// <param name="tenantId">The org (tenant) ID.</param>
        /// <exception cref="ArgumentException">A value is null or blank.</exception>
        public PubSubAuth(string accessToken, string instanceUrl, string tenantId)
        {
            AccessToken = Required(accessToken, nameof(accessToken));
            InstanceUrl = Required(instanceUrl, nameof(instanceUrl));
            TenantId = Required(tenantId, nameof(tenantId));
        }

        /// <summary>Gets the session access token.</summary>
        public string AccessToken { get; }

        /// <summary>Gets the Salesforce instance URL.</summary>
        public string InstanceUrl { get; }

        /// <summary>Gets the org (tenant) ID.</summary>
        public string TenantId { get; }

        /// <summary>Returns a description that does not include the access token.</summary>
        /// <returns>The description.</returns>
        public override string ToString()
        {
            return $"PubSubAuth {{ InstanceUrl = {InstanceUrl}, TenantId = {TenantId}, AccessToken = *** }}";
        }

        private static string Required(string value, string name)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new ArgumentException("A value is required.", name);
            }

            return value;
        }
    }
}
