# CometD.NetCore2

CometD.NetCore2 is a [CometD](https://cometd.org) Bayeux long-polling client for .NET, ported from the Java client. It is built for the Salesforce Streaming API, and a second package covers the Salesforce Pub/Sub API over gRPC.

[![ci](https://github.com/kdcllc/CometD.NetCore/actions/workflows/ci.yml/badge.svg)](https://github.com/kdcllc/CometD.NetCore/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/CometD.NetCore2.svg)](https://www.nuget.org/packages?q=CometD.NetCore2)
![Downloads](https://img.shields.io/nuget/dt/CometD.NetCore2)
[![license](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/kdcllc/CometD.NetCore/blob/master/LICENSE)

## Features

- Bayeux/CometD long-polling client for .NET (`netstandard2.0`, `net8.0`, `net10.0`).
- Salesforce Streaming API support: replay IDs, access token refresh and resubscribe on rehandshake.
- Async listeners (`IAsyncMessageListener`) and `HandshakeAsync` (2.2.0).
- Salesforce Pub/Sub API gRPC client (`CometD.NetCore2.PubSub`).

## Install

```bash
dotnet add package CometD.NetCore2
dotnet add package CometD.NetCore2.PubSub
```

## Quick start

```csharp
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CometD.NetCore.Bayeux;
using CometD.NetCore.Bayeux.Client;
using CometD.NetCore.Client;
using CometD.NetCore.Client.Transport;

public class Printer : IMessageListener, IAsyncMessageListener
{
    // Sync listener.
    public void OnMessage(IClientSessionChannel channel, IMessage message) =>
        System.Console.WriteLine(message.Json);

    // Async listener (2.2.0).
    public Task OnMessageAsync(IClientSessionChannel channel, IMessage message, CancellationToken cancellationToken)
    {
        System.Console.WriteLine(message.Json);
        return Task.CompletedTask;
    }
}

public static class Demo
{
    public static async Task RunAsync(string url, CancellationToken ct)
    {
        using var transport = new LongPollingTransport(new Dictionary<string, object>(), null);
        using var client = new BayeuxClient(url, transport);

        await client.HandshakeAsync(10000, ct);

        var printer = new Printer();
        client.GetChannel("/event/My_Event__e").Subscribe((IMessageListener)printer);   // sync
        client.GetChannel("/event/Other_Event__e").Subscribe((IAsyncMessageListener)printer); // async

        // ... later
        client.Disconnect();
    }
}
```

## Learn more

- [Getting started](articles/getting-started.md)
- [Salesforce Streaming API](articles/salesforce-streaming.md)
- [Async API](articles/async-api.md)
- [Pub/Sub API](articles/pubsub.md)
- [API reference](api/index.md)
- [GitHub repository](https://github.com/kdcllc/CometD.NetCore)
