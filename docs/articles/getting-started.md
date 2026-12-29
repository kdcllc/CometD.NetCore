# Getting started

## Install

```bash
dotnet add package CometD.NetCore2
```

The package targets `netstandard2.0`, `net8.0` and `net10.0`.

## Create a client, subscribe and disconnect

```csharp
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CometD.NetCore.Bayeux;
using CometD.NetCore.Bayeux.Client;
using CometD.NetCore.Client;
using CometD.NetCore.Client.Transport;

public static class GettingStarted
{
    public static async Task RunAsync(string url)
    {
        using var transport = new LongPollingTransport(new Dictionary<string, object>(), null);
        using var client = new BayeuxClient(url, transport);

        BayeuxClient.State state = await client.HandshakeAsync(10000);
        if (state != BayeuxClient.State.CONNECTING)
        {
            throw new InvalidOperationException("Handshake failed: " + state);
        }

        var channel = client.GetChannel("/topic/Updates");
        channel.Subscribe((IMessageListener)new MyListener());

        // ... receive messages

        client.Disconnect();
    }
}

public class MyListener : IMessageListener
{
    public void OnMessage(IClientSessionChannel channel, IMessage message) =>
        Console.WriteLine(message.Json);
}
```

`Handshake()` is the synchronous start; `HandshakeAsync` is covered in [Async API](async-api.md). To send an `Authorization` header with the first request, pass a `NameValueCollection` as the second `LongPollingTransport` argument; see [Salesforce Streaming API](salesforce-streaming.md).

For what the client sends and how it reacts to advice and failures, see the [Bayeux protocol notes](../bayeux-protocol.md).
