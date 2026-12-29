Change Log
===============================================================================

Version 2.2.1
---------------------------
* Add SUPPORT.md and a Paid help section to both READMEs
* CometD.NetCore2 now includes its README on nuget.org
* Add a contact link to the issue template chooser
* Rebuild the docs site as static HTML pages; DocFX and the API reference are removed
* Fix XML doc crefs and param tags in code comments; the build now reports broken crefs and param tags (CS1574, CS1572)
* Version 2.2.1 (`VersionPrefix`)

Version 2.2.0
---------------------------
* Add async message listeners: `IAsyncMessageListener` and `channel.Subscribe(IAsyncMessageListener)`; listeners are awaited in arrival order, the next `/meta/connect` waits for them, and they are cancelled on `Disconnect`/`Abort` (#24, #23)
* Add `BayeuxClient.HandshakeAsync` and `WaitForAsync`, which await instead of blocking a thread-pool thread (#36)
* Exceptions thrown by sync and async message listeners are now logged at Error level to the logger passed to `BayeuxClient` (sync listener errors used to be dropped silently)
* Add a documentation site on GitHub Pages (DocFX: guides and API reference), deployed on each release
* Version 2.2.0 (GitVersion `next-version` and `VersionPrefix`)

Version 2.1.1
---------------------------
Fixes

* Calling `Disconnect()` or sending from inside an extension callback no longer throws `LockRecursionException`; the extension list is enumerated from a snapshot (#25, #37)
* Messages are serialized and parsed with library-owned JSON settings, so an app's `JsonConvert.DefaultSettings` (e.g. `TypeNameHandling`) no longer adds `$type` to Bayeux messages (#42)
* `VersionPrefix` set to 2.1.1

Version 2.1.0
---------------------------
* Add the `CometD.NetCore2.PubSub` package for the Salesforce Pub/Sub API (gRPC), targeting `net8.0` and `net10.0`
    * `GetTopicAsync` and `GetSchemaJsonAsync`
    * `SubscribeAsync` with credit flow, replay ID storage and resume after the server closes the stream
    * `PublishAsync`, split into requests of at most 3 MB
    * `ManagedSubscribeAsync` (beta, `[Experimental("COMETDPUBSUB001")]`)
* Version with GitVersion (`GitVersion.yml`)
* New release workflow: a merge to `master` publishes a stable release with a `v<version>` tag and a GitHub Release; previews are published manually from `feat/*` and `fix/*`; PRs must add a finalized CHANGELOG.md section
* Add an xUnit test suite: 305 characterization tests at first, extended with tests for the changes below
* Add a coverage gate: 80% line and 70% branch
* Replace AppVeyor with GitHub Actions CI, publishing to nuget.org with Trusted Publishing (OIDC)
* Set `VersionPrefix` to 2.1.0
* Target `netstandard2.0`, `net8.0` and `net10.0`; `net7.0` and `netstandard2.1` are dropped
* Update Newtonsoft.Json to 13.0.4
* Raise the minimum Microsoft.Extensions.Logging.Abstractions version to 8.0.x (10.0.x on `net10.0`); `netstandard2.0` consumers were on 3.1.x
* Add `ReplayToken` for opaque replay IDs: canonical decimal text is numeric and is sent as a JSON number, anything else as a string
* Mark the `long` `ReplayId` members and `GetChannel(string, long)` of the interfaces `[Obsolete]`; reading `ReplayId` for a non-numeric ID throws `InvalidOperationException`
* Add `IAccessTokenProvider` and `BayeuxClient.AccessTokenProvider` to refresh the token on a `401::` handshake, connect or subscribe reply, limited by the `maxAuthRefreshAttempts` option (default 3)
* Add opt-in `BayeuxClient.ResubscribeOnRehandshake`, which resumes from the last received replay ID
* Replace `HttpWebRequest` with `HttpClient` in `LongPollingTransport`
    * New constructor that takes an `HttpMessageHandler`
    * `LongPollingTransport` implements `IDisposable`
    * New `HttpClientTransport.SetHeader`
    * Redirects are followed by the transport, up to 5 hops: 301, 302 and 303 re-POST the body, `Authorization` and `Cookie` headers are dropped on a host change, and https to http is not followed

Breaking changes

* The nested types of `LongPollingTransport` are no longer public, and `AddRequest`/`RemoveRequest` are removed
* The transport's `WebException.Response` is `null`; the HTTP status is in `Data["StatusCode"]`
* `OnSending` is now also called when the connection is refused
* `ErrorExtension` wraps a `null` or non-`Exception` `exception` value in an `Exception`; `TimesyncClientExtension` ignores a `timesync` that is not an object

Fixes

* Client: a connect reply without advice or advice timeout no longer breaks the connect loop; `Dispose` stops the client
* Transport: request body sent as UTF-8 with its byte length; the request timeout is honored; `Abort` cancels in-flight and queued requests without throwing; sending works without a cookie collection; cookies without a domain are sent; `null` headers are accepted; each instance keeps its own logger
* Messages: a `null` source throws `ArgumentNullException`; a missing `replayId` reads as `-1`; `ReplayId` accepts `int` and `JValue` values; `DataAsDictionary` reads parsed JSON
* Extensions: ack, replay and timesync tolerate a missing `ext` entry; replay sends the replay token; a parsed `timesync` is read; `ErrorExtension` handles a `null` `error`

Known limits

* Builds for `net8.0` and `net10.0` report SYSLIB0051 warnings for the serialization constructors
* Tests run on `net10.0` only; the `netstandard2.0` and `net8.0` builds are not tested

Version 2.0.7 (2021-04-06)
* update dependencies

Version 2.0.6 (2020-11-17)
---------------------------
* Removed several logging nuget packages are referenced, but are unused #16
* Honor the timeout advice given by the server #13
* Update StateUpdateInProgressMutex to use lock #14

Version 2.0.5 (2020-05-03)
---------------------------
* Fix issue with the locking on the exceptions

Version 2.0.0 (2019-02-20)
---------------------------
* Add support for `netcoreapp2.2` and `netcoreapp3.0`

Version 1.0.3 (2018-10-12)
----------------------------
 * Injecting debug logger instead of hard-coding it (Issue #1)

Version 1.0.2
----------------------------
 * Intial port of the library
