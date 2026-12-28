---
title: "Salesforce event streaming in late 2026: CometD Streaming API vs Pub/Sub API"
topic: salesforce-streaming-current-state
date: 2026-12-27
status: shipped
recheck_by: 2027-06-30
shipped_in: []
goals: [cometd-maintenance]
supersedes: []
memory: [20261227T233420Z-254eba5f]
---

# Salesforce event streaming in late 2026: CometD Streaming API vs Pub/Sub API

## Question

CometD.NetCore2 has barely changed since about 2022. What does Salesforce's event bus
support today (CometD/Bayeux vs gRPC Pub/Sub API), which parts of our implementation are out
of date, and should the library be modernized, extended with Pub/Sub, or replaced?

## Load-bearing conclusions

- The CometD Streaming API is **supported but frozen**: versions 37.0–68.0 are supported, and 23.0–36.0 are retired (requests to them go to the latest version). No retirement date exists for `/cometd`.
- The Salesforce server still speaks **Bayeux 1.0 over long-polling only**, so our protocol core is current. WebSocket support would bring no benefit.
- **replayIds are documented as opaque** ("store them as bytes"), so our `long` ReplayId contradicts current guidance. `-1`/`-2` remain sentinels.
- `401::Authentication invalid` needs a re-handshake with a refreshed token. We have no hook for that.
- PushTopic and generic events are **legacy** (CometD-only, limited support). Pub/Sub API is Salesforce's **recommended** path for platform events and CDC.
- **Pub/Sub API** (GA June 2022): gRPC at `api.pubsub.salesforce.com:443|7443`, Avro payloads plus a `schema_id`, `num_requested` ≤ 100, `bytes replay_id` (LATEST/EARLIEST/CUSTOM), and `accesstoken`/`instanceurl`/`tenantid` metadata. `ManagedSubscribe` is still beta.
- **There is no official .NET Pub/Sub client.** The proto repo was archived on Aug 8, 2026, so vendor and pin `pubsub_api.proto`. Use `Grpc.Net.Client`; `Grpc.Core` is deprecated.
- Recommended direction (from the report, not yet decided): **option (b)**. Ship a small CometD maintenance release, then a new Pub/Sub package as the main investment.

## Per-question findings

Confidence: **high** = documented by an official source · **medium** = several
independent sources agree · **low** = inferred or single community source.

### Q1: Streaming API status
Supported; v37–68; v23–36 retired in Winter '25; PushTopic/generic events legacy; standard-volume platform events retired Dec 15, 2026 (the PE guide still says Summer '27); EMP Connector deprecated and its repo archived on Jul 21, 2025 [1][2][4][5][7][8][16] — confidence: high (exact Winter '25 date: low).

### Q2: What Salesforce's server speaks
Bayeux 1.0, long-polling only (WebSocket and callback-polling are not documented); use the My Domain URL and `/cometd/68.0`; 110 s hold, 40 s reconnect window, advice `timeout: 110000`; retention 3 days for PE/CDC and 1 day for PushTopic/generic; replayId opaque, non-contiguous, not unique across org migrations; re-handshake on 401 [2][3][17][18][19] — confidence: high (long-polling-only: medium).

### Q3: Pub/Sub API
Endpoints, RPCs (Subscribe, Publish, PublishStream, GetTopic, GetSchema, ManagedSubscribe), Avro plus CDC bitmap fields, pull flow control ≤ 100, bytes replay IDs, `INVALID_ARGUMENT` on an expired replay ID (do not loop, see CAMEL-21740), limits (1 MB per event, 4 MB per request, ≤ 200 events per publish recommended, 1,000 streams per channel, 200 managed subscriptions per org); not available on Gov Cloud or non-Hyperforce public cloud [23][26][27][29][32][34][35][38] — confidence: high.

### Q4: Managed subscriptions and newer features
`ManagedEventSubscription` (API 60.0+, beta since Spring '24, no GA found) commits replay IDs server-side; it is not a consumer group. Event Relays are server-side only [26][42][45][46] — confidence: high.

### Q5: .NET ecosystem
No official client; community: the Meyce fork and Wolverine transport (net10). Use `Grpc.Net.Client` + `Grpc.Tools`; on .NET Framework, HTTP/2 needs WinHttpHandler on Windows 10 build 19622+. Avro: Apache.Avro generic reader (runtime schemas), AvroConvert, Chr.Avro [29][47][49][50] — confidence: high (the "market gap" claim: low).

### Q6: Upstream CometD
8.0.x stable, 9.0.x docs exist, still Bayeux 1.0; nothing since 3.x matters against Salesforce [53][55] — confidence: medium.

### Q7: Migration guidance
No official CometD→Pub/Sub replay-ID conversion (the 29-byte layout is reverse-engineered). Cut over with LATEST/EARLIEST plus deduplication on `EventUuid`. Allocations are shared across both APIs [13][32][34][58] — confidence: medium.

### Q8: Options
(a) modernize CometD only, (b) add Pub/Sub alongside, (c) replace. The evidence favors (b) [report §8] — confidence: medium (it is a judgment).

## Decisions

- **Adopted (Phase 3, 2026-12-27, user):** option (b), phased. Goal 1 is a CometD maintenance release; goal 2 is a new Pub/Sub gRPC package.
- **Adopted:** the ReplayId change is additive (an opaque token alongside `long`, with `long` marked [Obsolete]) and ships as a minor version.
- **Adopted:** target netstandard2.0 + net8.0 + net10.0, dropping net7.0 and netstandard2.1.
- **Adopted:** keep Newtonsoft.Json; no System.Text.Json migration.
- **Adopted:** no WebSocket transport, because Salesforce offers long-polling only.
- **Sequencing:** goal 1 is planned only after goal `test-coverage-safety-net` (another session) lands. That goal creates tests/CometD.NetCore.Tests (a characterization suite with an HttpListener fake server), replaces AppVeyor with GitHub Actions, sets VersionPrefix 2.1.0 and writes docs/bayeux-protocol.md. Goal 1 must build on it and avoid those files.
- **Open planner decision:** LongPollingTransport's public nested types (`LongPollingRequest`, `TransportExchange`) expose `HttpWebRequest`. The HttpClient rewrite would make them internal (technically breaking). Confirm with the user when goal 1 is planned.
- **Rejected:** (a) CometD-only and (c) replace-CometD; see report §8.

## Open questions

- New canonical home for `pubsub_api.proto` after the archive? This decides where the proto is vendored from.
- When does ManagedSubscribe go GA? Keep it opt-in and beta-flagged until then.
- Is there an end-of-life date for PushTopic, generic events or `/cometd`? Watch the Retirements article.
- Any v66–68 changes to `BAYEUX_BROWSER`, `ext.sfdc` or advice values? Needs an empirical handshake against a real org.
- Status of PE channel filters, parallel subscriptions and CDC enrichment (unverified).
- OAuth username-password flow ends Feb 20, 2027: check our docs and samples.

## Sources

1. [Getting Started with Streaming API](https://developer.salesforce.com/docs/platform/api-streaming/guide/intro-stream.html) — Salesforce, accessed via report 2026-12
2. [Streaming API Developer Guide (latest PDF)](https://resources.docs.salesforce.com/latest/latest/en-us/sfdc/pdf/api_streaming.pdf) — Salesforce
3. [Streaming API Developer Guide v64.0 (re-hosted copy)](https://blog.bessereau.eu/assets/pdfs/api_streaming.pdf) — third-party mirror
4. [Streaming API Versions 23.0–36.0 Are Being Retired](https://help.salesforce.com/s/articleView?id=release-notes.rn_messaging_streaming_api_versions_retired.htm&language=en_US&release=246&type=5) — Salesforce release notes
5. [API End-of-Life Policy](https://developer.salesforce.com/docs/platform/api-streaming/guide/api-streaming-eol.html) — Salesforce
7. [Streaming Event Features](https://developer.salesforce.com/docs/platform/api-streaming/guide/event-comparison.html) — Salesforce
8. [Active Product & Feature Retirements](https://help.salesforce.com/s/articleView?id=000267987&type=1&language=en_US) — Salesforce Help, Oct 2026
13. [Platform Events Developer Guide](https://resources.docs.salesforce.com/latest/latest/en-us/sfdc/pdf/platform_events.pdf) — Salesforce
16. [forcedotcom/EMP-Connector](https://github.com/forcedotcom/EMP-Connector) — GitHub
17. [The fun with Salesforce Streaming API](https://blog.matusewicz.dev/The-fun-with-Salesforce-Streaming-API/) — community
18. [Clients and Timeouts](https://developer.salesforce.com/docs/platform/api-streaming/guide/using-streaming-api-timeouts.html) — Salesforce
19. [Trailhead: API Basics, Streaming](https://trailhead.salesforce.com/content/learn/modules/api_basics/api_basics_streaming) — Salesforce
23. [Pub/Sub API Endpoints](https://developer.salesforce.com/docs/platform/pub-sub-api/guide/pub-sub-endpoints.html) — Salesforce
26. [Manage Your Event Subscriptions with Pub/Sub API (Beta)](https://help.salesforce.com/s/articleView?id=release-notes.rn_pubsub_managed_sub.htm&language=en_US&release=248&type=5) — Salesforce release notes
27. [MindBlaze: Salesforce Pub/Sub API](https://mindblaze.ai/blog/salesforce-pub-sub-api/) — community
29. [forcedotcom/pub-sub-api](https://github.com/forcedotcom/pub-sub-api) — GitHub, archived Aug 8, 2026 (verified 2026-12-27)
32. [CDC differences: Streaming API vs Pub/Sub API](https://developer.salesforce.com/docs/platform/api-streaming/guide/cdc-event-diff-pubsub-cometd.html) — Salesforce
34. [Pub/Sub API Allocations](https://developer.salesforce.com/docs/platform/pub-sub-api/guide/allocations.html) — Salesforce
35. [Pub/Sub API RPC Method Reference](https://developer.salesforce.com/docs/platform/pub-sub-api/references/methods/subscribe-rpc.html) — Salesforce
38. [CAMEL-21740](https://www.mail-archive.com/issues@camel.apache.org/msg114863.html) — Apache Camel Jira
42. [ManagedEventSubscription metadata type](https://developer.salesforce.com/docs/platform/api-metadata/references/meta-types/metadata-managedeventsubscription.html) — Salesforce
45. [ManagedEventSubscription (Tooling)](https://developer.salesforce.com/docs/platform/api-tooling/references/tooling-objects/tooling-managedeventsubscription.html) — Salesforce
46. [Managed Subscriptions (Open Beta)](https://developer.salesforce.com/blogs/2024/05/pub-sub-api-made-easy-via-managed-subscriptions) — Salesforce Developers blog, May 2024
47. [wolverinefxcontrib-salesforcepubsub](https://github.com/meyc-v1/wolverinefxcontrib-salesforcepubsub) — community
49. [The future of gRPC in C# belongs to grpc-dotnet](https://grpc.io/blog/grpc-csharp-future/) — gRPC.io
50. [dotnet/core #5713](https://github.com/dotnet/core/issues/5713) — GitHub
53. [CometD Reference Book 8.0.12](https://docs.cometd.org/current8/reference/) — cometd.org
55. [CometD Reference Book 9.0.1](https://docs.cometd.org/current/reference/) — cometd.org
58. [kafka-connect-salesforce-oss PR #38](https://github.com/osodevops/kafka-connect-salesforce-oss/pull/38) — community

Full numbered source list: `_memory/work/research/salesforce-streaming-current-state/report.md`.
