using System;

using CometD.NetCore.Common;

using Newtonsoft.Json;

using Xunit;

namespace CometD.NetCore.Tests.Common
{
    public class BayeuxJsonParityTests
    {
        [Fact]
        public void ParseMessages_Null_ThrowsArgumentNullException()
        {
            Assert.Throws<ArgumentNullException>(() => DictionaryMessage.ParseMessages(null));
        }

        [Fact]
        public void ParseMessages_TrailingGarbage_ThrowsJsonReaderException()
        {
            Assert.Throws<JsonReaderException>(() => DictionaryMessage.ParseMessages("[{\"channel\":\"/a\"}] garbage"));
        }

        [Fact]
        public void ParseMessages_EmptyString_ReturnsEmptyList_AsAtV2_1_0()
        {
            // At 1c34757 JsonConvert.DeserializeObject<T>("") returned null, which ParseMessages mapped to an empty list.
            var messages = DictionaryMessage.ParseMessages(string.Empty);

            Assert.NotNull(messages);
            Assert.Empty(messages);
        }
    }
}
