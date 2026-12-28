# Bayeux protocol: what the client does today

This is the ground truth for the CometD.NetCore2 client's wire behavior, as implemented in `src/CometD.NetCore` and pinned by `tests/CometD.NetCore.Tests`. It records current behavior, including bugs. It does not describe the CometD specification or any server.

Path abbreviations used in citations:

- `BC` = `src/CometD.NetCore/Client/BayeuxClient.cs`
- `LPT` = `src/CometD.NetCore/Client/Transport/LongPollingTransport.cs`
- `Ext/` = `src/CometD.NetCore/Client/Extension/`
- `Common/`, `Bayeux/`, `Transport/` = folders under `src/CometD.NetCore` (`Transport/` under `Client`)
- `T/` = `tests/CometD.NetCore.Tests`

## Overview

- The client speaks Bayeux version `1.0` (BC:40, BC:306).
- The one concrete transport in the library is `long-polling` (LPT:19-33). A `BayeuxClient` takes one or more `ClientTransport` instances and throws if none or a null one is given (BC:42-67).
- The handshake uses the first transport added (BC:113-115).
- The client URL and one shared cookie collection are assigned to every HTTP transport (BC:69-77).

## Meta channels and client messages

Channels are `/meta/handshake`, `/meta/connect`, `/meta/subscribe`, `/meta/unsubscribe` and `/meta/disconnect` (Bayeux/ChannelFields.cs:5-10).

Every outgoing message gets a string `id` from a per-client counter if it has none, and `clientId` once the state holds one. Send extensions then run (BC:994-1018, Common/AbstractClientSession.cs:240-243).

| Message | Fields set by the client | Source |
| --- | --- | --- |
| handshake | `channel`, `supportedConnectionTypes` (names of all added transports), `version: "1.0"`, `id`, plus caller-supplied fields | BC:295-317 |
| connect | `channel`, `connectionType` (transport name), `id`, `clientId`; `advice: {"timeout": 0}` when sent from CONNECTING or UNCONNECTED | BC:462-471 |
| subscribe | `channel`, `subscription`, `replayId` (top-level field), `id`, `clientId` | BC:902-908 |
| unsubscribe | same fields as subscribe | BC:911-917 |
| publish | `channel` (the target channel), `data`, `id` (caller's, if given), `clientId` | BC:925-935 |
| disconnect | `channel`, `id`, `clientId` | BC:1245-1249 |

- `minimumVersion` is never sent (BC:304-306, T/Client/BayeuxClientTests/HandshakeTests.cs:58). The constant exists (Bayeux/MessageFields.cs:25).
- Handshake template fields cannot override `channel`, `supportedConnectionTypes` or `version`, which are assigned after the template (BC:296-306).
- `GetChannel(name)` uses replayId `-1`. An existing channel keeps the replayId it was created with (Common/AbstractClientSession.cs:35-65).
- Subscribe is sent when a channel's listener count becomes 1. Unsubscribe is sent when a removal leaves the count at 0 (Common/AbstractSessionChannel.cs:53-80).

### Queueing, batching and failures

- Subscribe, unsubscribe and publish messages are queued while the client is disconnected, batching or (re)handshaking (BC:668-690).
- Otherwise they are sent in CONNECTING or CONNECTED and failed locally in any other state (BC:478-490).
- The queue is sent on entering CONNECTING, or when the outermost batch ends (BC:157-169, BC:1159-1164, Common/AbstractClientSession.cs:91-99).
- Entering DISCONNECTED fails the queued messages (BC:657-661, BC:1053-1057).
- A local or transport failure delivers a synthetic message per sent message: `id`, `channel`, `successful: false`, `message` (the sent list) and, if any, `exception` (BC:250-266).

### Incoming messages

- Each listener routes its own meta reply (handshake, connect, disconnect) to state processing; other messages go to `Receive` (BC:769-888).
- `Receive` requires a channel, runs extensions, then notifies the channel and matching wildcard channels (Common/AbstractClientSession.cs:147-173).
- Listeners added with `AddListener` that are message listeners get every message. Subscribers get only messages with non-null `data` (Common/AbstractSessionChannel.cs:127-161).

## Handshake reply and transport negotiation

- On success, `supportedConnectionTypes` is read as a JSON array and intersected with the added transports, in client order. The first match is used (BC:341-345, Transport/TransportRegistry.cs:55-74).
- With no match the client disconnects. Listeners run first; the reply is then marked unsuccessful with a `405:...:no transport` error (BC:346-357, T/Client/BayeuxClientTests/HandshakeTests.cs:179).

## Advice handling

`advice.reconnect` selects the next state. A missing value takes the default shown (BC:616-624).

| Reply | Default | `retry` | `handshake` | `none` | Source |
| --- | --- | --- | --- | --- | --- |
| handshake success | `retry` | CONNECTING | no branch | DISCONNECTED | BC:361-387 |
| handshake failure | `handshake` | REHANDSHAKING | REHANDSHAKING | DISCONNECTED | BC:392-408 |
| connect success | `retry` | CONNECTED | no branch | DISCONNECTING (sends disconnect) | BC:569-581 |
| connect failure | `retry` | UNCONNECTED | REHANDSHAKING, backoff 0 | DISCONNECTED | BC:583-596 |

- "No branch" and unknown values make the state factory return null, which throws `SystemException` (BC:599, BC:706-712).
- A connect reply without `advice` reuses the current state's advice (BC:563-567).
- `advice.interval` (ms, default 0) plus the backoff is the delay before the next connect or rehandshake; a total of 0 or less becomes 1 ms (BC:971-982, BC:632-647).
- The REHANDSHAKING state holds no advice, so a rehandshake waits only for the backoff (BC:1105-1135).
- `advice.timeout`: in CONNECTED, a non-zero value is passed as the next connect's client timeout; 0 or null uses 120000 ms. The advice and its `timeout` key are indexed without checks (BC:1188-1202, Transport/ClientTransport.cs:10). See deviations.

### Backoff

- Each failure adds `backoffIncrement` (default 1000 ms), capped at `maxBackoff` (default 30000 ms) (BC:650-655, BC:1020-1023).
- Both are client options (`SetOption`) read at each explicit `Handshake` (BC:107-109, BC:192-195).
- Backoff is reset to 0 by CONNECTING and CONNECTED (BC:1146, BC:1175).
- Transport failures: handshake goes to REHANDSHAKING, connect to UNCONNECTED, disconnect to DISCONNECTED (BC:817-875).

## Client states

| State | Meaning / entry action | Allowed next states | Source |
| --- | --- | --- | --- |
| DISCONNECTED | initial; resets transport, fails queue | HANDSHAKING | BC:1041-1057 |
| HANDSHAKING | resets subscriptions, sends handshake | REHANDSHAKING, CONNECTING, DISCONNECTED | BC:1074-1100 |
| REHANDSHAKING | schedules handshake; resets subscriptions unless coming from HANDSHAKING | CONNECTING, REHANDSHAKING, DISCONNECTED | BC:1103-1135 |
| CONNECTING | sends queue, schedules connect | CONNECTED, UNCONNECTED, REHANDSHAKING, DISCONNECTING, DISCONNECTED | BC:1138-1164 |
| CONNECTED | schedules next connect | CONNECTED, UNCONNECTED, REHANDSHAKING, DISCONNECTING, DISCONNECTED | BC:1167-1203 |
| UNCONNECTED | schedules connect | CONNECTED, UNCONNECTED, REHANDSHAKING, DISCONNECTED | BC:1206-1230 |
| DISCONNECTING | sends disconnect | DISCONNECTED | BC:1233-1249 |

- A transition not listed is ignored with a debug log (BC:714-718).
- `Disconnect()` sends `/meta/disconnect` only from CONNECTED; from other states it moves to DISCONNECTED without sending (BC:129-142).
- `Abort()` aborts the transport, then behaves as DISCONNECTED (BC:536-539, BC:1060-1071).
- `Connected` is true only in CONNECTED. `Handshook` covers CONNECTING, CONNECTED and UNCONNECTED (BC:123-125, BC:330-335).

## Transport (long-polling)

- Each send is an HTTP `POST` whose body is a JSON array of messages, with `Content-Type: application/json;charset=UTF-8` (LPT:180-192; T/Client/Transport/LongPollingTransportTests.cs:25).
- URL suffix: after `Init`, if the URL has nothing after its path (no query or fragment), a send of exactly one meta message appends the channel without `/meta` (for example `/handshake`), dropping one trailing `/` first. Batches and publishes use the base URL (LPT:56-61, LPT:165-178; T/Client/Transport/LongPollingTransportTests.cs:54-89).
- Headers: the constructor's `NameValueCollection` is added to every request (Transport/HttpClientTransport.cs:12-17, LPT:186).
- Cookies: the client's collection is added to each request, and response cookies are stored back into it (LPT:184, LPT:290-295; T/Client/Transport/LongPollingTransportTests.cs:198).
- At most two requests are in flight; others wait in a FIFO queue (LPT:119-148).
- Response timer: 120000 ms, after which the request is aborted (LPT:96-102, LPT:196, LPT:258-259, LPT:322-332).
- A shorter requested timeout only sets `HttpWebRequest.Timeout` to it plus `maxNetworkDelay` (default 5000 ms) (LPT:187-190).
- Request errors, including non-success HTTP status, are reported through `OnException` (LPT:313-317; T/Client/Transport/LongPollingTransportTests.cs:121-150). The transport calls neither `OnExpire` nor `OnConnectException` (LPT:237-318).
- An empty reply body yields no messages (Common/DictionaryMessage.cs:154-164; T/Client/Transport/LongPollingTransportTests.cs:167).

## Extensions

None are added by default; callers use `AddExtension`. Meta messages go through `SendMeta`/`ReceiveMeta`, others through `Send`/`Receive`, in the order added. Returning false stops processing (Common/AbstractClientSession.cs:21-24, 184-234).

### Replay (`Ext/ReplayExtension.cs`)

- On subscribe **and** unsubscribe it sets `ext.replay = {"<channel>": <replayId>}`, keeping other `ext` keys. The key is the message's `subscription` (Ext/ReplayExtension.cs:38-51; T/Client/Extension/ReplayExtensionTests.cs:60-103).
- The top-level `replayId` field is still sent (BC:907, BC:916).
- `ReplayId` must be a boxed `long` (Common/DictionaryMessage.cs:62-70).
- On a handshake reply it records `ext.replay == true`, but nothing reads the flag (Ext/ReplayExtension.cs:22-31).
- Events are not inspected for replay ids (Ext/ReplayExtension.cs:14-20).

### Ack (`Ext/AckExtension.cs`)

- Handshake: sends `ext.ack = true` and resets the ack id to -1 (Ext/AckExtension.cs:68-72).
- If the handshake reply has `ext.ack == true`, each connect sends `ext.ack = <last id>`, updated from successful connect replies (Ext/AckExtension.cs:41-56, 73-76).

### Timesync (`Ext/TimesyncClientExtension.cs`)

- Every outgoing meta message gets `ext.timesync`, a **JSON string** `{"tc":..,"l":..,"o":..}` built from local time (Ext/TimesyncClientExtension.cs:54-62).
- Incoming meta `ext.timesync` values `tc`, `ts`, `p` update `Lag` and `Offset`, averaged with the previous sample (Ext/TimesyncClientExtension.cs:23-46).
- `ServerTime` is local-time epoch milliseconds plus `Offset` (Ext/TimesyncClientExtension.cs:16).

### Error (`Ext/ErrorExtension.cs`)

- Observes incoming meta messages and changes nothing on the wire. Raises `ConnectionMessage` when successful, `ConnectionException` for an `exception` entry and `ConnectionError` for an `error` entry (Ext/ErrorExtension.cs:57-95).

## Known deviations and suspected bugs

Items with a `T/` citation are pinned by a `CHARACTERIZATION: suspected bug` test. A fix must update that test.

State and connect loop:

- Subscriptions are lost on a server-forced rehandshake; nothing resubscribes (T/Client/BayeuxClientTests/ChannelTests.cs:83).
- A connect success with no advice available throws and ends the connect loop, leaving the client CONNECTED (T/Client/BayeuxClientTests/ConnectLoopTests.cs:177). The same indexer also lacks a check for a missing `timeout` key (BC:1190; not pinned).
- `Dispose` leaves the connect loop running; later state changes throw `ObjectDisposedException` (T/Client/BayeuxClientTests/LifecycleTests.cs:166).
- A rejected transition leaks the update counter, so `WaitFor` returns only at timeout (T/Client/BayeuxClientTests/HandshakeTests.cs:208).
- A timed-out `WaitFor` returns INVALID, not the current state (T/Client/BayeuxClientTests/HandshakeTests.cs:191).

Wire and transport:

- The request body is written using the char count, not the UTF-8 byte count, truncating non-ASCII bodies (T/Client/Transport/LongPollingTransportTests.cs:111).
- An unparsable reply passes the sent messages to `OnMessages` (T/Client/Transport/LongPollingTransportTests.cs:161).
- `Send` requires `SetCookieCollection` to have been called (T/Client/Transport/HttpClientTransportTests.cs:99).
- A cookie set by name has no domain, and the handshake is rejected by the transport (T/Client/BayeuxClientTests/EndToEndTests.cs:83).
- A null `headers` argument makes the transport constructor throw (T/Client/Transport/HttpClientTransportTests.cs:33).
- `Abort` with a pending request throws, and later pending requests stay pending (T/Client/Transport/LongPollingTransportTests.cs:222, 242).
- `IsSending` is false while a response is outstanding (T/Client/Transport/LongPollingTransportTests.cs:300).
- The requested timeout is not passed to the response timer (LPT:196; read from code, not pinned).

Extensions:

- The replay ext is added whether or not the server supports it (T/Client/Extension/ReplayExtensionTests.cs:84).
- Subscribe without a replayId, or with a non-`long` one, throws (T/Client/Extension/ReplayExtensionTests.cs:122, 132).
- A handshake reply whose `ext` lacks `replay` or `ack` throws (T/Client/Extension/ReplayExtensionTests.cs:43, T/Client/Extension/AckExtensionTests.cs:65).
- Timesync throws on any incoming `ext` lacking `timesync` (T/Client/Extension/TimesyncClientExtensionTests.cs:107) and on a parsed JSON object value (same file:120).
- Timesync is sent as a string and uses local time, not UTC (T/Client/Extension/TimesyncClientExtensionTests.cs:27, 31).
- The error extension throws on a non-`Exception` `exception` value or a null `error` (T/Client/Extension/ErrorExtensionTests.cs:87, 98).
- An extension that rejects a send causes `InvalidOperationException` (T/Client/BayeuxClientTests/ChannelTests.cs:225).
