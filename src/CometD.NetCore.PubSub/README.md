# CometD.NetCore2.PubSub

Community .NET client for the [Salesforce Pub/Sub API](https://developer.salesforce.com/docs/platform/pub-sub-api/overview) (gRPC with Avro payloads). It subscribes to and publishes platform events and Change Data Capture events. It is not an official Salesforce library.

## Paid help

Need help with replay ID storage and resuming a subscription, or with ManagedSubscribe? The maintainer, an engineer with more than 25 years of experience, does this work at King David Consulting LLC. See [how to get in touch](https://kingdavidconsulting.com/contact?utm_source=nuget&utm_medium=readme&utm_campaign=cometd.netcore) and [what is offered](https://github.com/kdcllc/CometD.NetCore/blob/master/SUPPORT.md).

## Install

```bash
dotnet add package CometD.NetCore2.PubSub
```

The package targets `net8.0` and `net10.0`.

## Authentication

Implement `IPubSubAuthProvider`. Return a `PubSubAuth` with the access token, the instance URL and the org (tenant) ID; the client sends them as the `accesstoken`, `instanceurl` and `tenantid` gRPC metadata. When the server rejects the token, the client calls the provider again with `forceRefresh: true`, up to `PubSubClientOptions.MaxAuthRefreshAttempts` times (default 3).

```csharp
public class AuthProvider : IPubSubAuthProvider
{
    public async ValueTask<PubSubAuth> GetAuthAsync(bool forceRefresh, CancellationToken cancellationToken)
    {
        // FetchTokenAsync is your code; get a new token when forceRefresh is true
        var token = await FetchTokenAsync(forceRefresh, cancellationToken);
        return new PubSubAuth(token.AccessToken, token.InstanceUrl, token.OrgId);
    }
}
```

## Quick start

```csharp
using CometD.NetCore.PubSub;

await using var client = new PubSubClient(new PubSubClientOptions(), new AuthProvider());

TopicInfo topic = await client.GetTopicAsync("/event/My_Event__e", ct);

// Subscribe: the stream ends only by cancellation or an error.
await foreach (PubSubEvent e in client.SubscribeAsync("/event/My_Event__e", ReplayPreset.Latest, null, ct))
{
    Console.WriteLine($"{e.EventId}: {e.Fields["Message__c"]}");
}

// Publish: one result per event, in input order.
var results = await client.PublishAsync(
    "/event/My_Event__e",
    new[] { new Dictionary<string, object> { ["Message__c"] = "hello" } },
    ct);
foreach (var r in results)
{
    if (!r.IsSuccess) Console.WriteLine(r.Error);
}
```

`GetSchemaJsonAsync(schemaId, ct)` returns the Avro schema JSON of a `TopicInfo.SchemaId` or `PubSubEvent.SchemaId`. `PubSubClientOptions` also has `BatchSize` (events requested at a time, 1 to 100, default 100), `HttpHandler` and `Logger`.

## Replay

- `ReplayPreset.Latest` or `ReplayPreset.Earliest` start at the end or the start of the retained stream; `ReplayPreset.Custom` starts after the replay ID you pass (`PubSubEvent.ReplayId`).
- Every event's replay ID is saved in `PubSubClientOptions.ReplayIdStore` (an `IReplayIdStore`; default `InMemoryReplayIdStore`). Implement `IReplayIdStore` to persist it.
- When the server closes the stream, the client re-opens it. Once the subscription has stored a replay ID, a re-open resumes from the stored ID for the topic. Subscriptions to the same topic share one store entry.
- `PubSubClientOptions.InvalidReplayIdPolicy` decides what happens when the server rejects a replay ID: `FallbackToLatest` (default), `FallbackToEarliest` or `Throw`. After a fallback, a re-open uses the fallback preset until a new ID is stored.

## Delivery

Delivery is at-most-once: the replay ID is stored before the event is yielded, so an event is not delivered again if your code crashes while handling it. An event that cannot be decoded ends the stream with a `PubSubException` (`StatusCode`, `Detail`).

## Publish limits

- An encoded event may be at most 1 MB; a larger one throws `ArgumentException`.
- Events are split, in order, into requests of at most 3 MB each. More than 200 events in one call logs a warning.
- The split requests are not atomic. When a later request fails, earlier requests may already be published, so retrying the whole batch can publish duplicates.
- When the schema has `CreatedDate` and `CreatedById` and an event omits them, `CreatedDate` is set to the current UTC time and `CreatedById` to an empty string (Salesforce sets the real value).
- Keys that are not in the schema are dropped.

## ManagedSubscribe (beta)

`ManagedSubscribeAsync` uses a managed event subscription, whose replay ID the server keeps; nothing is stored in `ReplayIdStore`. Salesforce offers it as an open beta, so the API is marked `[Experimental("COMETDPUBSUB001")]`. Suppress the diagnostic to use it:

```csharp
#pragma warning disable COMETDPUBSUB001
await foreach (ManagedPubSubEvent e in client.ManagedSubscribeAsync("My_Managed_Subscription", ct))
{
    // handle the event, then commit it
    await e.CommitAsync(ct);
}
#pragma warning restore COMETDPUBSUB001
```

or in the project file: `<NoWarn>$(NoWarn);COMETDPUBSUB001</NoWarn>`. The server does not name the topic, so `Topic` holds the subscription ID or name. Committing an event from a stream that has ended throws `InvalidOperationException`.

## Change Data Capture

For CDC events, `ChangedFields`, `NulledFields` and `DiffFields` are decoded from the change event header bitmaps. Nested fields are named `Parent.Child`.

## Endpoint

`PubSubClientOptions.Endpoint` defaults to `https://api.pubsub.salesforce.com:7443`.
