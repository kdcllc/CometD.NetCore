# Bayeux protocol: what the client does today

This is the ground truth for the CometD.NetCore2 client's wire behavior, as implemented in `src/CometD.NetCore` and pinned by `tests/CometD.NetCore.Tests`. It records current behavior, including bugs. It does not describe the CometD specification or any server.

Path abbreviations used in citations:

- `BC` = `src/CometD.NetCore/Client/BayeuxClient.cs`
- `LPT` = `src/CometD.NetCore/Client/Transport/LongPollingTransport.cs`
- `Ext/` = `src/CometD.NetCore/Client/Extension/`
- `Common/`, `Bayeux/`, `Transport/` = folders under `src/CometD.NetCore` (`Transport/` under `Client`)
- `T/` = `tests/CometD.NetCore.Tests`

## Overview

- The client speaks Bayeux version `1.0` (BC:60, BC:394).
- The one concrete transport in the library is `long-polling` (LPT:68-73). A `BayeuxClient` takes one or more `ClientTransport` instances and throws if none or a null one is given (BC:67-87).
- The handshake uses the first transport added (BC:160-164).
- The client URL and one shared cookie collection are assigned to every HTTP transport (BC:94-102).

## Meta channels and client messages

Channels are `/meta/handshake`, `/meta/connect`, `/meta/subscribe`, `/meta/unsubscribe` and `/meta/disconnect` (Bayeux/ChannelFields.cs:6-10).

Every outgoing message gets a string `id` from a per-client counter if it has none, and `clientId` once the state holds one. Send extensions then run (BC:1573-1591, Common/AbstractClientSession.cs:302-326).

| Message | Fields set by the client | Source |
| --- | --- | --- |
| handshake | `channel`, `supportedConnectionTypes` (names of all added transports), `version: "1.0"`, `id`, plus caller-supplied fields | BC:376-405 |
| connect | `channel`, `connectionType` (transport name), `id`, `clientId`; `advice: {"timeout": 0}` when sent from CONNECTING or UNCONNECTED | BC:642-656 |
| subscribe | `channel`, `subscription`, `replayId` (top-level field), `id`, `clientId` | BC:1504-1515 |
| unsubscribe | same fields as subscribe | BC:1498-1515 |
| publish | `channel` (the target channel), `data`, `id` (caller's, if given), `clientId` | BC:1450-1461 |
| disconnect | `channel`, `id`, `clientId` | BC:1848-1853 |

- `minimumVersion` is never sent (BC:392-394, T/Client/BayeuxClientTests/HandshakeTests.cs:58). The constant exists (Bayeux/MessageFields.cs:25).
- Handshake template fields cannot override `channel`, `supportedConnectionTypes` or `version`, which are assigned after the template (BC:384-394).
- `GetChannel(name)` uses `ReplayToken.NewEvents` (`-1`). An existing channel keeps the token it was created with until an event updates it (Common/AbstractClientSession.cs:39-82; see Replay).
- Subscribe is sent when a channel's listener count becomes 1. Unsubscribe is sent when a removal leaves the count at 0 (Common/AbstractSessionChannel.cs:83-110).

### Queueing, batching and failures

- Subscribe, unsubscribe and publish messages are queued while the client is disconnected, batching or (re)handshaking (BC:948-970).
- Otherwise they are sent in CONNECTING or CONNECTED and failed locally in any other state (BC:663-676).
- The queue is sent on entering CONNECTING, or when the outermost batch ends (BC:1755-1758, BC:212-225, Common/AbstractClientSession.cs:107-116).
- Entering DISCONNECTED fails the queued messages (BC:1632-1637, BC:937-941).
- A local or transport failure delivers a synthetic message per sent message: `id`, `channel`, `successful: false`, `message` (the sent list) and, if any, `exception` (BC:305-321).

### Incoming messages

- Each listener routes its own meta reply (handshake, connect, disconnect) to state processing; other messages go to `ProcessMessage`, which checks a `/meta/subscribe` reply for `401::`, records the event replay ID and calls `Receive` (BC:1356-1420, BC:809-828).
- `Receive` requires a channel, runs extensions, then notifies the channel and matching wildcard channels (Common/AbstractClientSession.cs:163-191).
- Listeners added with `AddListener` that are message listeners get every message. Subscribers get only messages with non-null `data` (Common/AbstractSessionChannel.cs:201-236).

### Async listeners and the connect gate (2.2.0)

- `Receive` also queues the channel's async listeners (`IAsyncMessageListener`, added with `channel.Subscribe(asyncListener)`), after the sync listeners of that channel ran inline. Only the exact channel is queued; wildcard channels notify sync listeners only (Common/AbstractClientSession.cs:176-190, Common/AbstractClientSession.cs:245-266).
- All async invocations of a client form one serial chain, in arrival order. Within a message the listeners run one after another, each awaited. A listener that throws is logged at Error to the client logger and the next listener still runs; a message with null `data` is skipped (Common/AbstractClientSession.cs:253-265, Common/AbstractSessionChannel.cs:269-302).
- Sync listener exceptions are logged the same way (Common/AbstractSessionChannel.cs:201-236).
- The token handed to listeners is cancelled on `Disconnect()`, `Abort()` and `Dispose()`; a cancelled token ends the remaining invocations quietly. It is renewed when the client sends a handshake (BC:135, BC:180, BC:723, BC:382, BC:157, Common/AbstractClientSession.cs:210-243).
- Connect gate: the next `/meta/connect` is not sent while a received batch is still being processed or an async listener is pending. The wait is a continuation, so no thread blocks (BC:849-882, BC:884-908, BC:1296-1307, Common/AbstractClientSession.cs:196-205).
- The gate captures the client state when the connect is scheduled. If the state is different when the timer fires (disconnect or rehandshake), the send is dropped (BC:841-868).
- Not pinned: a listener that never completes holds the connect loop, so the session can expire at the server.

### HandshakeAsync and WaitForAsync (2.2.0)

- `HandshakeAsync` calls `Handshake`, then `WaitForAsync` for CONNECTING or DISCONNECTED (BC:351-373).
- `WaitForAsync` returns the current state at once if it matches. Otherwise it registers a waiter, completed in `CompleteStateUpdate` when a state change matches. Entering `Dispose` completes every waiter, with the current state if it matches, else `INVALID` (BC:553-619, BC:622-640, BC:1038-1046, BC:145).
- On timeout it looks at the state once more, as `WaitFor` does, and returns that state if it matches, else `INVALID`. A cancelled token throws `TaskCanceledException`/`OperationCanceledException` (BC:594-607).

## Handshake reply and transport negotiation

- On success, `supportedConnectionTypes` is read as a JSON array and intersected with the added transports, in client order. The first match is used (BC:427-433, Transport/TransportRegistry.cs:55-74).
- With no match the client disconnects. Listeners run first; the reply is then marked unsuccessful with a `405:...:no transport` error (BC:434-445, T/Client/BayeuxClientTests/HandshakeTests.cs:166).

## Advice handling

`advice.reconnect` selects the next state. A missing value (or no advice) takes the default shown (BC:830-839).

| Reply | Default | `retry` | `handshake` | `none` | Source |
| --- | --- | --- | --- | --- | --- |
| handshake success | `retry` | CONNECTING | no branch | DISCONNECTED | BC:458-473 |
| handshake failure | `handshake` | REHANDSHAKING | REHANDSHAKING | DISCONNECTED | BC:480-496 |
| connect success | `retry` | CONNECTED | no branch | DISCONNECTING (sends disconnect) | BC:768-780 |
| connect failure | `retry` | UNCONNECTED | REHANDSHAKING, backoff 0 | DISCONNECTED | BC:781-795 |

- "No branch" and unknown values make the state factory return null, which throws `SystemException` (BC:797, BC:993-997).
- With an access token provider, a `401::` failure bypasses this table (see Token refresh).
- A connect reply without `advice` reuses the current state's advice (BC:761-765).
- `advice.interval` (ms, default 0) plus the backoff is the delay before the next connect or rehandshake; a total of 0 or less becomes 1 ms (BC:1550-1562, BC:910-926).
- The REHANDSHAKING state holds no advice, so a rehandshake waits only for the backoff (BC:1691-1698).
- `advice.timeout`: in CONNECTED, a non-zero value is passed as the next connect's request timeout. No advice, no `timeout` key, null or 0 use 120000 ms, and the connect loop goes on (BC:1790-1806, Transport/ClientTransport.cs:10; T/Client/BayeuxClientTests/ConnectLoopTests.cs:166-168).

### Backoff

- Each failure adds `backoffIncrement` (default 1000 ms), capped at `maxBackoff` (default 30000 ms) (BC:928-934, BC:1599-1602).
- Both are client options (`SetOption`) read at each explicit `Handshake` (BC:158, BC:247-250).
- CONNECTING and CONNECTED states carry backoff 0 (BC:1742, BC:1777).
- Transport failures: handshake goes to REHANDSHAKING, connect to UNCONNECTED, disconnect to DISCONNECTED (BC:1350-1408).

## Client states

| State | Meaning / entry action | Allowed next states | Source |
| --- | --- | --- | --- |
| DISCONNECTED | initial; cancels a token refresh, resets transport, fails queue | HANDSHAKING | BC:1620-1638 |
| HANDSHAKING | drops subscriptions, resets auth attempt counters, sends handshake | REHANDSHAKING, CONNECTING, DISCONNECTED | BC:1654-1687 |
| REHANDSHAKING | schedules handshake; unless coming from HANDSHAKING, drops subscriptions or marks them for resubscribe | CONNECTING, REHANDSHAKING, DISCONNECTED | BC:1689-1732 |
| CONNECTING | sends queue, resubscribes marked channels, schedules connect | CONNECTED, UNCONNECTED, REHANDSHAKING, DISCONNECTING, DISCONNECTED | BC:1734-1767 |
| CONNECTED | schedules next connect | CONNECTED, UNCONNECTED, REHANDSHAKING, DISCONNECTING, DISCONNECTED | BC:1769-1807 |
| UNCONNECTED | schedules connect | CONNECTED, UNCONNECTED, REHANDSHAKING, DISCONNECTED | BC:1809-1834 |
| DISCONNECTING | sends disconnect | DISCONNECTED | BC:1836-1854 |

- A transition not listed is ignored with a debug log (BC:1006-1010).
- `Disconnect()` sends `/meta/disconnect` only from CONNECTED; from other states it moves to DISCONNECTED without sending (BC:178-193).
- `Abort()` aborts the transport, then behaves as DISCONNECTED (BC:721-725, BC:1640-1652).
- `Connected` is true only in CONNECTED. `Handshook` covers CONNECTING, CONNECTED and UNCONNECTED (BC:172-174, BC:418-423, BC:734-737).
- `Dispose()` is idempotent and aborts the client if it is not DISCONNECTED. It does not dispose the transports, which belong to the caller (BC:124-148; T/Client/BayeuxClientTests/LifecycleTests.cs:161-177).

## Token refresh (`401::`)

Active only when `BayeuxClient.AccessTokenProvider` is set (BC:116, Bayeux/Client/IAccessTokenProvider.cs:11-20); without it, replies follow the advice table (T/Client/BayeuxClientTests/EndToEndTests.cs:141).

- Trigger: an unsuccessful handshake, connect or subscribe reply whose string `error` starts with `401::`. It is ignored when the client is disconnected, and for a subscribe reply while handshaking (BC:1056-1075, BC:478, BC:753, BC:820).
- Listeners get the reply, then the client calls `GetAccessTokenAsync(forceRefresh: true, ct)`, sets `Authorization: Bearer <token>` on its HTTP transports and rehandshakes with backoff (BC:1120-1145, BC:1155-1185).
- A provider exception or empty token still rehandshakes, so the next `401::` counts the next attempt (BC:1135-1154; T/Client/BayeuxClientTests/AuthRefreshTests.cs:50).
- Single-flight: a `401::` arriving while a refresh runs starts no second one (BC:1082-1089; AuthRefreshTests.cs:23 in the same folder).
- Bounded by the option `maxAuthRefreshAttempts` (default 3). Over the limit, the client moves to DISCONNECTED and listeners get the reply (BC:61-63, BC:934, BC:1090-1118; T/Client/BayeuxClientTests/EndToEndTests.cs:119).
- Handshake and connect share one counter, reset by a successful connect. Subscribe has its own, reset by a successful subscribe. A requested `Handshake()` resets both (BC:748-751, BC:813-818, BC:1673-1677).
- Reaching DISCONNECTED cancels the provider's token (BC:1188-1198, BC:1634).

## Resubscribe on rehandshake

- `ResubscribeOnRehandshake` defaults to `false`: a server-forced rehandshake drops subscriptions and sends nothing (BC:122, BC:1707-1725; T/Client/BayeuxClientTests/ChannelTests.cs:74).
- When `true`, channels that had subscribed keep their listeners, and `/meta/subscribe` is sent again on entering CONNECTING, with the channel's current replay token (BC:1477-1489, BC:1509-1512, BC:1760-1763; T/Client/BayeuxClientTests/ResubscribeTests.cs:22).
- A requested `Handshake()` never resubscribes (BC:1668-1671; ResubscribeTests.cs:66 in the same folder).

## Transport (long-polling)

- Each send is an HTTP `POST` (through `HttpClient`) whose body is a UTF-8 JSON array of messages, with `Content-Type: application/json;charset=UTF-8` (LPT:186-195, LPT:424-429; T/Client/Transport/LongPollingTransportTests.cs:25, 102).
- URL suffix: after `Init`, if the URL has nothing after its path (no query or fragment), a send of exactly one meta message appends the channel without `/meta` (for example `/handshake`), dropping one trailing `/` first. Batches and publishes use the base URL (LPT:110-121, LPT:163-176; T/Client/Transport/LongPollingTransportTests.cs:54-89).
- Headers: the constructor's `NameValueCollection` (may be null) is added to every request; `SetHeader` replaces a value for requests not yet transmitted (Transport/HttpClientTransport.cs:16-58, LPT:431-446).
- Cookies: built per request URI from the shared collection (domain, path, expiry and secure rules); a cookie with no domain belongs to the originally requested host. Response cookies from successful or followed responses are stored back (LPT:396-400, LPT:448-502; T/Client/Transport/HttpClientTransportTests.cs:164-188).
- At most two requests are in flight; others wait in a FIFO queue (LPT:295-312).
- Timeout: `HttpClient.Timeout` is infinite; each request has its own `CancellationTokenSource`, started at transmission. A requested value of 0 or less means 120000 ms; a value below 120000 ms gets `maxNetworkDelay` (default 5000 ms) added (LPT:84-88, LPT:180-184, LPT:322-323; T/Client/Transport/LongPollingHandlerTests.cs:54-73).
- Errors reach `OnException` as `WebException`: a non-success status is `ProtocolError` with the status code in `Data["StatusCode"]`; abort is `RequestCanceled`, timeout is `Timeout`, a socket failure is `ConnectFailure` (LPT:270-273, LPT:326-336, LPT:353-371; T/Client/Transport/LongPollingTransportTests.cs:120-138). The transport calls neither `OnExpire` nor `OnConnectException`.
- `Abort` cancels queued and in-flight requests; the transport stays usable (LPT:127-153; T/Client/Transport/LongPollingTransportTests.cs:213-234).
- An empty reply body yields no messages (Common/DictionaryMessage.cs:188-209; T/Client/Transport/LongPollingTransportTests.cs:167).
- A constructor accepts an `HttpMessageHandler`, which the caller keeps owning; the transport turns off its redirects and cookies where possible, and warns otherwise. A handler that still redirects gets no `Cookie` header (LPT:68-89, LPT:275-293).

### Redirects

- The transport follows 301, 302, 303, 307 and 308 itself, at most 5 hops. Every status keeps `POST` and the body (LPT:25, LPT:249-263, LPT:385-410; T/Client/Transport/LongPollingRedirectTests.cs:76, 103).
- https to http is not followed; an unfollowed redirect is reported as a non-success status (LPT:259-262, LPT:326-336; LongPollingRedirectTests.cs:118 in the same folder).
- When the host differs from the original request's, headers containing `Authorization`, plus `Cookie` and `Host`, are dropped; cookies are recomputed for the target URI (LPT:265-268, LPT:431-452; LongPollingRedirectTests.cs:31, 54).

## Extensions

None are added by default; callers use `AddExtension`. Meta messages go through `SendMeta`/`ReceiveMeta`, others through `Send`/`Receive`, in the order added. Returning false stops processing (Common/AbstractClientSession.cs:25-28, 276-326).

### Replay (`Ext/ReplayExtension.cs`)

- `ReplayToken` is an opaque replay ID. A string is numeric only if it is a canonical `long` (round-trips unchanged); `NewEvents` is `-1`, `AllRetained` is `-2` (Bayeux/ReplayToken.cs:24-64).
- Wire form (`ToWireValue`): a JSON number when numeric, otherwise a string (Bayeux/ReplayToken.cs:145-153, Common/DictionaryMessage.cs:86-92; T/Client/BayeuxClientTests/ChannelTests.cs:108).
- On subscribe **and** unsubscribe it sets `ext.replay = {"<channel>": <ToWireValue>}`, keeping other `ext` keys. The key is the message's `subscription`; a message without `replayId` sends `-1` (Ext/ReplayExtension.cs:44-64; T/Client/Extension/ReplayExtensionTests.cs:81-93, 146, 171).
- The top-level `replayId` field is still sent, in the same wire form (BC:1509-1514).
- `GetChannel(name, ReplayToken)` sets a non-numeric token (Common/AbstractClientSession.cs:57-82). The `long` `ReplayId` members are `[Obsolete]` and throw `InvalidOperationException` for a non-numeric token (Bayeux/IMessage.cs:25, Common/DictionaryMessage.cs:67-81).
- On an incoming non-meta event, the client records `data.event.replayId` on the channel, with or without resubscribe on; unusable values are ignored (BC:1200-1238; T/Client/BayeuxClientTests/ResubscribeTests.cs:90-110).
- On a handshake reply it records `ext.replay == true`, but nothing reads the flag (Ext/ReplayExtension.cs:14-16, 26-37).

### Ack (`Ext/AckExtension.cs`)

- Handshake: sends `ext.ack = true` and resets the ack id to -1 (Ext/AckExtension.cs:70-73).
- If the handshake reply has `ext.ack == true`, each connect sends `ext.ack = <last id>`, updated from successful connect replies (Ext/AckExtension.cs:41-58, 75-78). A reply without `ack` means unsupported (T/Client/Extension/AckExtensionTests.cs:65).

### Timesync (`Ext/TimesyncClientExtension.cs`)

- Every outgoing meta message gets `ext.timesync`, a **JSON string** `{"tc":..,"l":..,"o":..}` built from local time (Ext/TimesyncClientExtension.cs:59-68).
- Incoming meta `ext.timesync` values `tc`, `ts`, `p` update `Lag` and `Offset`, averaged with the previous sample. An `ext` without `timesync`, or a non-object value, is ignored (Ext/TimesyncClientExtension.cs:25-51; T/Client/Extension/TimesyncClientExtensionTests.cs:107, 125).
- `ServerTime` is local-time epoch milliseconds plus `Offset` (Ext/TimesyncClientExtension.cs:18).

### Error (`Ext/ErrorExtension.cs`)

- Observes incoming meta messages and changes nothing on the wire. Raises `ConnectionMessage` when successful, `ConnectionException` for an `exception` entry (wrapped in `Exception` if it is not one) and `ConnectionError` for an `error` entry (empty string if null) (Ext/ErrorExtension.cs:57-84; T/Client/Extension/ErrorExtensionTests.cs:90, 102).

## Known deviations and suspected bugs

Items with a `T/` citation are pinned by a test. A fix must update that test.

State and connect loop:

- By default, subscriptions are lost on a server-forced rehandshake (opt in with `ResubscribeOnRehandshake`) (T/Client/BayeuxClientTests/ChannelTests.cs:74-91).
- With resubscribe on, also subscribing the same listener again from a handshake listener adds it twice, so events arrive twice (Common/AbstractSessionChannel.cs:83-93; read from code, not pinned).
- A rejected transition leaks the update counter, so `WaitFor` returns only at timeout (BC:984, BC:1006-1010; T/Client/BayeuxClientTests/HandshakeTests.cs:198).
- A timed-out `WaitFor` returns INVALID, not the current state (T/Client/BayeuxClientTests/HandshakeTests.cs:186).
- `Abort()` followed at once by `Handshake()` can let a late connect reply from the old session start a second connect loop, and a rehandshake can then be lost; replies are not tied to a session (BC:721-725, BC:744-800; race, not pinned).
- If one subscription keeps getting `401::` while others succeed, each success resets the shared subscribe counter, so refreshes are not bounded, only slowed by backoff (BC:813-818, BC:1090; read from code, not pinned).
- An HTTP-status 401 does not refresh the token; only the Bayeux `401::` error does (LPT:326-336, BC:1056-1066; read from code).

Wire and transport:

- An unparsable reply passes the sent messages to `OnMessages` (T/Client/Transport/LongPollingTransportTests.cs:152-163).
- `IsSending` is false while a response is outstanding (T/Client/Transport/LongPollingTransportTests.cs:300).
- The redirect host check compares `Host`, not `Authority`, so a redirect to another port on the same host keeps `Authorization` (LPT:431; read from code, not pinned).

Extensions:

- The replay ext is added whether or not the server supports it, kept for compatibility (Ext/ReplayExtension.cs:14-16; T/Client/Extension/ReplayExtensionTests.cs:130).
- Timesync is sent as a string and uses local time, not UTC (T/Client/Extension/TimesyncClientExtensionTests.cs:27, 31).
- An extension that rejects a send causes `InvalidOperationException` (T/Client/BayeuxClientTests/ChannelTests.cs:258).
