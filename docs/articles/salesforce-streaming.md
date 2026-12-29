# Salesforce Streaming API

## Access token refresh

Send the first token as a transport header. To have the client replace a rejected token, implement `IAccessTokenProvider` and set `client.AccessTokenProvider`. Return the bare token, without the `Bearer ` prefix.

```csharp
public class TokenProvider : IAccessTokenProvider
{
    public Task<string> GetAccessTokenAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        // FetchTokenAsync is your code; get a new token when forceRefresh is true
        return FetchTokenAsync(forceRefresh, cancellationToken);
    }
}

var headers = new NameValueCollection { { "Authorization", "Bearer " + token } };
using var transport = new LongPollingTransport(new Dictionary<string, object>(), headers);
using var client = new BayeuxClient(url, transport);

client.AccessTokenProvider = new TokenProvider();
client.Handshake();
```

The provider is called when a handshake, connect or subscribe reply has a `401::` error. The client then sets the `Authorization` header and handshakes again. It disconnects after `maxAuthRefreshAttempts` attempts (default 3; change it with `client.SetOption(BayeuxClient.MAX_AUTH_REFRESH_ATTEMPTS_OPTION, 5)` before the handshake).

## Replay tokens

Replay IDs are opaque. Pass a `ReplayToken` when you first get a channel; an existing channel keeps the token it has. The replay ID is sent through `ReplayExtension`.

```csharp
client.AddExtension(new ReplayExtension());

var channel = client.GetChannel("/event/My_Event__e", new ReplayToken("12345"));
// or ReplayToken.NewEvents (-1, only new events), ReplayToken.AllRetained (-2, all retained events)
channel.Subscribe(listener); // your IMessageListener
```

## Resubscribe after a rehandshake

By default, subscriptions are dropped when the client handshakes again. Opt in to keep the listeners and subscribe again, resuming from the last received replay ID:

```csharp
client.ResubscribeOnRehandshake = true;
```

> [!WARNING]
> With this on, do not also subscribe again in a handshake listener. Listeners are not de-duplicated, so the same listener is added twice and receives each event twice.

## Salesforce setup

To try the client you need a Salesforce org with a Connected App (OAuth enabled; keep the Consumer Key and Secret) and a Platform Event. The [README](https://github.com/kdcllc/CometD.NetCore#configure-salesforce-developer-instance) has the step-by-step setup. Use your sandbox custom domain for the login.

For the gRPC alternative, see the [Pub/Sub API](pubsub.md) package.
