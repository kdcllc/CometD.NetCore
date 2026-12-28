using System;

using Newtonsoft.Json;
using Newtonsoft.Json.Converters;
using Newtonsoft.Json.Serialization;

using Xunit;

namespace CometD.NetCore.Tests.TestInfrastructure
{
    /// <summary>Non-parallel collection for tests that mutate the process-wide <see cref="JsonConvert.DefaultSettings"/>.</summary>
    [CollectionDefinition(Name, DisableParallelization = true)]
    public sealed class GlobalJsonSettingsCollection
    {
        public const string Name = "GlobalJsonSettings";
    }

    /// <summary>Installs hostile global Newtonsoft defaults and restores the previous value on dispose.</summary>
    public sealed class HostileJsonDefaults : IDisposable
    {
        private readonly Func<JsonSerializerSettings> _saved;

        public HostileJsonDefaults()
        {
            _saved = JsonConvert.DefaultSettings;
            JsonConvert.DefaultSettings = () => new JsonSerializerSettings
            {
                TypeNameHandling = TypeNameHandling.All,
                ContractResolver = new CamelCasePropertyNamesContractResolver(),
                Formatting = Formatting.Indented,
                Converters = { new StringEnumConverter() },
            };
        }

        public void Dispose() => JsonConvert.DefaultSettings = _saved;
    }
}
