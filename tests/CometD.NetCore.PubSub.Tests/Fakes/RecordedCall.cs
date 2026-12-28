using System.Collections.Generic;

namespace CometD.NetCore.PubSub.Tests.Fakes
{
    internal sealed class RecordedCall
    {
        public RecordedCall(FakeRpc rpc, IReadOnlyDictionary<string, string> headers)
        {
            Rpc = rpc;
            Headers = headers;
        }

        public FakeRpc Rpc { get; }

        public IReadOnlyDictionary<string, string> Headers { get; }
    }
}
