# Pub/Sub API

`CometD.NetCore2.PubSub` is a community .NET client for the [Salesforce Pub/Sub API](https://developer.salesforce.com/docs/platform/pub-sub-api/overview) (gRPC with Avro payloads). It subscribes to and publishes platform events and Change Data Capture events. It targets `net8.0` and `net10.0`.

```bash
dotnet add package CometD.NetCore2.PubSub
```

Highlights:

- `await foreach` subscribe and batched publish.
- Replay ID storage through `IReplayIdStore`, and a re-open of the stream that resumes from the stored ID.
- Token refresh through `IPubSubAuthProvider`.
- ManagedSubscribe (beta, marked experimental).

The package README has the full guide: authentication, replay, delivery semantics, publish limits and Change Data Capture. See the [package README](https://github.com/kdcllc/CometD.NetCore/blob/master/src/CometD.NetCore.PubSub/README.md). The types are in the [API reference](../api/index.md) under `CometD.NetCore.PubSub`.
