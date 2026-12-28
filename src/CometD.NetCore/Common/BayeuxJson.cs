using System.Globalization;
using System.IO;

using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace CometD.NetCore.Common
{
    /// <summary>
    /// Library-owned JSON serialization for Bayeux messages. It deliberately ignores
    /// <see cref="JsonConvert.DefaultSettings"/> so an application's global Newtonsoft settings
    /// (TypeNameHandling, contract resolver, formatting, converters) cannot change the wire format
    /// or how replies are parsed (#42).
    /// </summary>
    internal static class BayeuxJson
    {
        // JsonSerializer.Create with explicit settings does NOT merge JsonConvert.DefaultSettings,
        // unlike the default-merging factory and the JsonConvert overloads. The instance is never
        // mutated after creation, so it is safe for concurrent use.
        private static readonly JsonSerializer Serializer = JsonSerializer.Create(new JsonSerializerSettings
        {
            TypeNameHandling = TypeNameHandling.None,
            Formatting = Formatting.None,
            ContractResolver = new DefaultContractResolver(),
            NullValueHandling = NullValueHandling.Include,
            DateParseHandling = DateParseHandling.DateTime,
            CheckAdditionalContent = true,
        });

        /// <summary>Serializes <paramref name="value"/> to compact JSON.</summary>
        /// <param name="value">The value to serialize.</param>
        /// <returns>The JSON text.</returns>
        public static string Serialize(object value)
        {
            var sw = new StringWriter(new System.Text.StringBuilder(256), CultureInfo.InvariantCulture);
            using (var writer = new JsonTextWriter(sw) { Formatting = Formatting.None })
            {
                Serializer.Serialize(writer, value);
            }

            return sw.ToString();
        }

        /// <summary>Deserializes JSON text to <typeparamref name="T"/>.</summary>
        /// <typeparam name="T">The target type.</typeparam>
        /// <param name="json">The JSON text; empty yields the default value; null throws.</param>
        /// <returns>The deserialized value.</returns>
        public static T Deserialize<T>(string json)
        {
            if (json == null)
            {
                throw new System.ArgumentNullException(nameof(json));
            }

            if (json.Length == 0)
            {
                return default;
            }

            using (var reader = new JsonTextReader(new StringReader(json)))
            {
                return Serializer.Deserialize<T>(reader);
            }
        }

        /// <summary>Converts a <see cref="JToken"/> to <typeparamref name="T"/> with the library serializer.</summary>
        /// <typeparam name="T">The target type.</typeparam>
        /// <param name="token">The token to convert.</param>
        /// <returns>The converted value.</returns>
        public static T ToObject<T>(JToken token) => token.ToObject<T>(Serializer);
    }
}
