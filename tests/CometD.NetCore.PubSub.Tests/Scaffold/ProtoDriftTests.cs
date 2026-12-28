using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Xunit;

namespace CometD.NetCore.PubSub.Tests.Scaffold
{
    public class ProtoDriftTests
    {
        [Fact]
        public void Vendored_Proto_Matches_The_Recorded_Sha256()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null && !File.Exists(Path.Combine(directory.FullName, "CometD.NetCore.sln")))
            {
                directory = directory.Parent;
            }

            Assert.NotNull(directory);
            var protos = Path.Combine(directory.FullName, "src", "CometD.NetCore.PubSub", "Protos");

            var recorded = Regex.Match(File.ReadAllText(Path.Combine(protos, "PROVENANCE.md")), "sha256: ([0-9a-f]{64})");
            Assert.True(recorded.Success);

            var actual = SHA256.HashData(File.ReadAllBytes(Path.Combine(protos, "pubsub_api.proto")));
            Assert.Equal(recorded.Groups[1].Value, Convert.ToHexString(actual).ToLowerInvariant());
        }
    }
}
