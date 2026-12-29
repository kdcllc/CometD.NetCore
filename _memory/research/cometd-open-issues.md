---
title: "CometD.NetCore2 open issues: WebSocket transport (#21), async listeners (#24/#23), async handshake (#36), local test server (#31)"
topic: cometd-open-issues
date: 2026-12-28
status: adopted
recheck_by: 2027-06-30
goals: [async-api]
supersedes: []
memory: [20261228T220541Z-867351d9]
---

# CometD.NetCore2 open issues: WebSocket transport, async listeners, async handshake, local test server

## Question

The five open `needs-research` issues (#21, #23, #24, #31, #36) after 2.1.1: is a Bayeux WebSocket transport worth building (#21, which points to the Java `cometd-java-client-websocket` module)? How should async listeners look (#24/#23)? Why does a handshake hang after an awaited call (#36)? Which local CometD server should we test against (#31)?

## Load-bearing conclusions

- **Salesforce is still long-polling only.** The Streaming API guide (v64.0, Summer '25) and the error-code page say a WebSocket request gets `400 Invalid connection type`. The earlier decision "no WebSocket for Salesforce" stands [5][21][22].
- **Bayeux over WebSocket is mature in CometD itself** (Java 8.x/9.x, JS, Jetty servers). The wire name is `websocket`. Each text frame carries one JSON array. `/meta/connect` is still held as a heartbeat, with `advice.timeout:0` on the first connect and a server `timeout` of 30000 ms by default. The client URL keeps http(s) and is upgraded to ws(s) [2][3][7][8][10].
- **The Java module design is the template.** `AbstractWebSocketTransport` plus a nested `Delegate` (single reader; serialized sends); options `connectTimeout` 30 s, `idleTimeout` 60 s, `maxMessageSize`, `stickyReconnect` (default true), `permessageDeflate`, `protocol`. Always list WebSocket before long-polling, with long-polling kept as the fallback [1][3][8][14].
- **.NET primitive:** `System.Net.WebSockets.ClientWebSocket` (works on netstandard2.0 via the System.Net.WebSockets.Client package). It allows only one send and one receive in parallel, so the transport needs one receive loop and a send lock [24].
- **Demand for a .NET WS transport is thin.** No one has volunteered since 2020, the Node.js CometD server has no WebSocket support, and only generic Jetty/vendor servers would benefit [12][23][33].
- **CometD has no async client `onMessage` API** (Promise exists only on the server side since 4.0). So an additive `IAsyncMessageListener` with `Task OnMessageAsync(channel, message, CancellationToken)` is the idiomatic .NET answer. It must not use default interface methods (not available on netstandard2.0), and listeners should be awaited serially by default [4]. #23 is probably the same request.
- **#36 is most likely sync-over-async thread-pool starvation**: a `WaitFor` blocked on an `AutoResetEvent`, plus the old `HttpWebRequest` callbacks, in Azure Functions. The class-level fix is `HandshakeAsync`/`WaitForAsync` on a `TaskCompletionSource`, plus "don't block pool threads" guidance. The 2.1.0 HttpClient transport reduces the risk but does not remove it.
- **#31:** no official CometD Docker image exists. The robust choice is an in-repo image (temurin-17 + `cometd-demo` 8.0.x: long-polling, websocket, callback-polling) and optionally `cometd-nodejs-server` (long-polling only) scripted with Salesforce-like replay/401/403 behavior [32][33].

## Per-question findings

Confidence: **high** = documented by an official source · **medium** = several independent sources agree · **low** = inferred or single community source.

### A. WebSocket (#21), Q1–Q6
Wire format, the Java module, the server landscape, the .NET options, no existing .NET client, and a recommendation to defer until a real target server exists. If built, about 8–13 dev-days: transport, negotiation, fallback/stickyReconnect, a Kestrel/TestServer fake and docs. Confidence: high on the wire format and API shape; medium on Java internals.

### B. Async listeners (#24/#23), Q7–Q9
A separate `IAsyncMessageListener`, an adapter for sync listeners, serial await before the next `/meta/connect`, a CancellationToken tied to Disconnect/Abort, exceptions logged and swallowed (which matches the code today), and an optional `IAsyncEnumerable`/bounded `Channel<T>` API. Comparable clients (MQTTnet, NATS v2, Azure SDK) back this design. Confidence: medium-high.

### C. Handshake hang (#36), Q10–Q11
Ranked causes: thread-pool starvation, then `ServicePointManager` limits, then consumption-plan limits. Diagnose with `ThreadPool.GetAvailableThreads`, a dump, or by checking whether `SetMinThreads` fixes it. Fix: Task-based `HandshakeAsync`/`WaitForAsync`. Confidence: medium-high, unconfirmed by a repro.

### D. Local test server (#31), Q12–Q14
A docker-compose with `cometd-jetty` and `cometd-node`, health checks and pinned tags, and an integration test category. Effort about 2–4 dev-days. Risks: flakiness, startup races and version drift. Confidence: medium.

## Decisions

- **Adopted (from earlier research, re-confirmed):** no WebSocket for Salesforce.
- **Adopted (Phase 3, 2026-12-28, user):** #21 is closed as not planned (no WebSocket transport; reopen only if a real target server appears).
- **Adopted:** the next goal is `async-api`, minor release 2.2.0, covering #24/#23 (additive `IAsyncMessageListener`) and #36 (`HandshakeAsync`/`WaitForAsync`).
- **Adopted:** async listeners are awaited strictly serially in arrival order, and the next `/meta/connect` waits for them without blocking a thread. There is no parallel opt-in; per-channel parallelism goes to the backlog.
- **Adopted:** #31 is a later goal with local/on-demand integration tests only (docker-compose plus a separate integration test project); PR CI and the coverage gate stay unchanged.
- **Ingestion corrections** (see `_memory/work/research/cometd-open-issues/review.md`):
  - The report's sketches don't match our APIs: synchronous `ClientTransport.Send`, no `StateChanged` event, and serialization must use `BayeuxJson`.
  - The claim that `HttpListener` WebSockets are Windows-only is unverified for .NET Core on Linux.
  - Filtering out integration tests would disable the coverage gate, so they need a separate project or an env-var skip.

## Open questions

- Does a real WebSocket CometD server exist among our users? Without one, #21 stays deferred.
- Has the #36 reporter retested on 2.1.x?
- Is HTTP/2 WebSocket relevant to any target server?
- Do users need per-channel parallelism for async listeners?

## Sources

Citation numbers follow the full report's inline `## Sources` list (`_memory/work/research/cometd-open-issues/report.md`, end of file), not its summary-level "Numbered Sources" list:
[1] CometD Java 8.0.11 API class hierarchy · [2] CometD JS 3.1.1 source · [3] CometD Reference Book 9.0.1 · [4] "CometD 4.0.0 Released" (webtide) · [5] Salesforce Streaming API Error Codes · [7] aiocometd docs · [8] CometD Java 7.0.17 constant values · [10] CometD Reference Book 2.9.1 · [12] cometd/cometd issue #603 · [14] CometD Java 3.1.14 constant values · [21] Streaming API Developer Guide v64.0 (third-party mirror) · [22] Streaming API Developer Guide (latest PDF) · [23] IBM Netcool/OMNIbus CometD transport config · [24] Microsoft ClientWebSocket class docs · [32] CometD Reference Book 8.0.12 · [33] cometd-nodejs-server README.
