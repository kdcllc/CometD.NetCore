# Async API (2.2.0)

Version 2.2.0 adds asynchronous message listeners and awaitable handshake methods.

## IAsyncMessageListener

Implement `IAsyncMessageListener` and subscribe it with the `Subscribe` extension method:

```csharp
using System;
using System.Threading;
using System.Threading.Tasks;
using CometD.NetCore.Bayeux;
using CometD.NetCore.Bayeux.Client;
using CometD.NetCore.Client;

public class OrderListener : IAsyncMessageListener
{
    public async Task OnMessageAsync(IClientSessionChannel channel, IMessage message, CancellationToken cancellationToken)
    {
        await Task.Delay(10, cancellationToken); // for example, save the event
        Console.WriteLine(message.Json);
    }
}

public static class AsyncExample
{
    public static void Subscribe(BayeuxClient client)
    {
        var listener = new OrderListener();
        var channel = client.GetChannel("/event/Order__e");

        channel.Subscribe(listener);   // AsyncChannelExtensions.Subscribe
        // ...
        channel.Unsubscribe(listener); // removes it again
    }
}
```

`IAsyncMessageListener` does not derive from `IClientSessionChannelListener`, so it cannot be passed to `AddListener`. Channels returned by `BayeuxClient` implement `IAsyncClientSessionChannel`; the extension throws `NotSupportedException` for a channel that does not.

Sync and async listeners share one subscription count: the first listener of either kind sends `/meta/subscribe`, and removing the last one sends `/meta/unsubscribe`.

## Ordering and the /meta/connect gate

- Invocations are serialized client-wide, in arrival order. The next listener call does not start until the previous task completes.
- The next `/meta/connect` waits for the returned task, so a slow listener slows the connect loop. There is no parallel mode.
- The cancellation token is cancelled on `Disconnect`, `Abort` and `Dispose`.
- Exceptions thrown by a listener are logged at Error level to the logger passed to `BayeuxClient` and swallowed; the next message is still delivered.
- Wildcard channels are not supported for async listeners; subscribe to the exact channel.

> [!WARNING]
> Deadlock and expiry: a listener must not await anything that needs the next `/meta/connect` (for example a reply on another channel), and it must finish within the server's `maxInterval`, otherwise the session expires.

## A type that is both sync and async

A type implementing both `IMessageListener` and `IAsyncMessageListener` binds to the sync `Subscribe` on an `IClientSessionChannel` receiver. On an `IAsyncClientSessionChannel` receiver it binds to the async overload. On an `AbstractSessionChannel` receiver the call is ambiguous (compiler error CS0121). Cast the listener to the interface you want:

```csharp
using CometD.NetCore.Bayeux.Client;

public static class DualExample
{
    public static void Subscribe(IClientSessionChannel channel, IMessageListener dual)
    {
        channel.Subscribe(dual);                          // sync
        channel.Subscribe((IAsyncMessageListener)dual);   // async (cast needed)
    }
}
```

## HandshakeAsync and WaitForAsync

`HandshakeAsync` and `WaitForAsync` return a `Task<BayeuxClient.State>` and accept a `CancellationToken`:

```csharp
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CometD.NetCore.Client;

public static class HandshakeExample
{
    public static async Task ConnectAsync(BayeuxClient client, CancellationToken ct)
    {
        BayeuxClient.State state = await client.HandshakeAsync(10000, ct);

        // or handshake with your own template fields
        var template = new Dictionary<string, object>();
        state = await client.HandshakeAsync(template, 10000, ct);

        // wait for a state
        state = await client.WaitForAsync(5000, new[] { BayeuxClient.State.CONNECTED }, ct);
    }
}
```

The blocking `Handshake(int)` and `WaitFor` methods block the calling thread until the state changes or the timeout passes. In ASP.NET Core, Azure Functions or any hosted service, prefer the async versions so you do not block thread-pool threads; thread-pool starvation is the most likely cause of the handshake hangs reported in #36. `HandshakeAsync` completes when the client reaches `CONNECTING` or `DISCONNECTED`, and both methods return `BayeuxClient.State.INVALID` on timeout.
