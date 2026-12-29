# CometD for Salesforce Platform events

[![GitHub license](https://img.shields.io/badge/license-MIT-blue.svg?style=flat-square)](https://raw.githubusercontent.com/kdcllc/cometd-netcore/master/LICENSE)
[![ci](https://github.com/kdcllc/CometD.NetCore/actions/workflows/ci.yml/badge.svg)](https://github.com/kdcllc/CometD.NetCore/actions/workflows/ci.yml)
[![NuGet](https://img.shields.io/nuget/v/CometD.NetCore2.svg)](https://www.nuget.org/packages?q=CometD.NetCore2)
![Nuget](https://img.shields.io/nuget/dt/CometD.NetCore2)

_Note: stable packages are published to [nuget.org](https://www.nuget.org/packages?q=CometD.NetCore2) from `master`._

## Summary

This repo contains the CometD .NET Core implementation of the Java ported code.

| Package | Targets | Description |
| --- | --- | --- |
| `CometD.NetCore2` | `netstandard2.0`, `net8.0`, `net10.0` | [CometD.org](https://cometd.org) Bayeux client, supports replay id. |
| `CometD.NetCore2.PubSub` | `net8.0`, `net10.0` | Salesforce Pub/Sub API (gRPC) client. See [its README](https://github.com/kdcllc/CometD.NetCore/blob/master/src/CometD.NetCore.PubSub/README.md). |

- [Documentation site](https://kdcllc.github.io/CometD.NetCore/) - guides.
- [CometD.NetCore.Salesforce project](https://github.com/kdcllc/CometD.NetCore.Salesforce) - provides with implementation of this library.

[![buymeacoffee](https://www.buymeacoffee.com/assets/img/custom_images/orange_img.png)](https://www.buymeacoffee.com/vyve0og)

## Paid help

Need to move hosted services from the blocking `Handshake` to `HandshakeAsync`, or sort out Salesforce token refresh and replay IDs? The maintainer, an engineer with more than 25 years of experience, does this work at King David Consulting LLC. See [how to get in touch](https://kingdavidconsulting.com/contact?utm_source=nuget&utm_medium=readme&utm_campaign=cometd.netcore) and [what is offered](https://github.com/kdcllc/CometD.NetCore/blob/master/SUPPORT.md).

## Give a Star! :star:

If you like or are using this project to learn or start your solution, please give it a star. Thanks!

## Install

```bash
    dotnet add package CometD.NetCore2
```

The package targets `netstandard2.0`, `net8.0` and `net10.0`.

## Usage

### Access token refresh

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

### Replay tokens

Replay IDs are opaque. Pass a `ReplayToken` when you first get a channel; an existing channel keeps the token it has. The replay ID is sent through `ReplayExtension`.

```csharp
client.AddExtension(new ReplayExtension());

var channel = client.GetChannel("/event/My_Event__e", new ReplayToken("12345"));
// or ReplayToken.NewEvents (-1, only new events), ReplayToken.AllRetained (-2, all retained events)
channel.Subscribe(listener); // your IMessageListener
```

### Resubscribe after a rehandshake

By default, subscriptions are dropped when the client handshakes again. Opt in to keep the listeners and subscribe again, resuming from the last received replay ID:

```csharp
client.ResubscribeOnRehandshake = true;
```

> **Warning:** with this on, do not also subscribe again in a handshake listener. Listeners are not de-duplicated, so the same listener is added twice and receives each event twice.

### Async listeners and HandshakeAsync (2.2.0)

Implement `IAsyncMessageListener` and subscribe it with the `Subscribe` extension method (`using CometD.NetCore.Bayeux.Client;`):

```csharp
public class OrderListener : IAsyncMessageListener
{
    public async Task OnMessageAsync(IClientSessionChannel channel, IMessage message, CancellationToken cancellationToken)
    {
        await SaveAsync(message, cancellationToken); // SaveAsync is your code
    }
}

channel.Subscribe(new OrderListener());

BayeuxClient.State state = await client.HandshakeAsync(10000, cancellationToken);
```

- Listeners run one at a time, in arrival order, and the next `/meta/connect` waits for them. There is no parallel mode, so a slow listener slows the connect loop; it must finish within the server's `maxInterval`.
- The cancellation token is cancelled on `Disconnect`, `Abort` and `Dispose`.
- Async listeners are for the exact channel; wildcard channels are not supported.
- `HandshakeAsync` completes when the client reaches `CONNECTING` or `DISCONNECTED`, and returns `BayeuxClient.State.INVALID` on timeout. Prefer it, and `WaitForAsync`, to the blocking `Handshake(int)` and `WaitFor` in hosted services: they do not block thread-pool threads, whose starvation is the likely cause of the handshake hangs in #36.

See the [async API guide](https://kdcllc.github.io/CometD.NetCore/async.html).

## Salesforce Pub/Sub API

`CometD.NetCore2.PubSub` is a separate package for the Salesforce Pub/Sub API: subscribe with `await foreach`, publish, replay ID storage and ManagedSubscribe (beta).

```bash
    dotnet add package CometD.NetCore2.PubSub
```

See the [package README](https://github.com/kdcllc/CometD.NetCore/blob/master/src/CometD.NetCore.PubSub/README.md).

## Running tests and coverage

The xUnit tests are in `tests/CometD.NetCore.Tests` and target `net10.0`, so you need the .NET 10 SDK. They run against an in-process fake Bayeux server on `127.0.0.1` and need no Salesforce account or external network access.

```bash
    dotnet test CometD.NetCore.sln
```

An unfiltered run collects coverage of the `CometD.NetCore` assembly and fails below 80% line or 70% branch coverage. Filtered runs (`dotnet test --filter ...`) are not gated. The reports (`coverage.cobertura.xml` and `coverage.json`) are written to `tests/CometD.NetCore.Tests/TestResults/coverage/`.

## CI and releases

The [ci workflow](https://github.com/kdcllc/CometD.NetCore/blob/master/.github/workflows/ci.yml) builds, tests and packs:

- Versions come from [GitVersion](https://github.com/kdcllc/CometD.NetCore/blob/master/GitVersion.yml); every package gets the same version.
- A merge to `master` publishes a stable release: the patch is bumped, or the minor or major when a commit message says `+semver: minor` or `+semver: major`. The workflow tags `v<version>` and creates a GitHub Release whose notes are that version's section of [CHANGELOG.md](https://github.com/kdcllc/CometD.NetCore/blob/master/CHANGELOG.md).
- On a `feat/*` or `fix/*` branch, run the workflow manually (`workflow_dispatch`, "Run workflow") to publish a preview version.
- Pull requests are built and tested, never published.
- Every PR must add a finalized `Version <next>` section (no `(unreleased)`) to CHANGELOG.md. The PR check prints the version it expects.
- To start a new release line, set `next-version` in `GitVersion.yml` and `VersionPrefix` in `build/settings.props` to the same version.

The [pages workflow](https://github.com/kdcllc/CometD.NetCore/blob/master/.github/workflows/pages.yml) deploys the static HTML site in `docs/` to GitHub Pages when a push to `master` changes `docs/` or the workflow.

Publishing uses nuget.org Trusted Publishing and needs a one-time setup: a nuget.org policy for this repository and `ci.yml`, and the `NUGET_USER` repository variable. See the header of [ci.yml](https://github.com/kdcllc/CometD.NetCore/blob/master/.github/workflows/ci.yml).

## Projects that utilize this library

- [CometD.NetCore.Salesforce](https://github.com/kdcllc/CometD.NetCore.Salesforce) - contais Saleforce Auth utility and implementation for relay id.
- [Bet.BuildingBlocks.SalesforceEventBus](https://github.com/kdcllc/Bet.BuildingBlocks.SalesforceEventBus) - reusable EvenBus for Salesforce.

## Configure Salesforce Developer instance

[Watch: Salesforce Platform Events - Video](https://www.youtube.com/watch?v=L6OWyCfQD6U)

1. Sing up for development sandbox with Saleforce: [https://developer.salesforce.com/signup](https://developer.salesforce.com/signup).
2. Create Connected App in Salesforce.
3. Create a Platform Event.

### Create Connected App in Salesforce

1. Setup -> Quick Find -> manage -> App Manager -> New Connected App.
2. Basic Info:

![info](https://raw.githubusercontent.com/kdcllc/CometD.NetCore/master/img/new-app-basic-info.jpg)

3. API (Enable OAuth Settings):

![settings](https://raw.githubusercontent.com/kdcllc/CometD.NetCore/master/img/new-app-api-auth.jpg)

4. Retrieve `Consumer Key` and `Consumer Secret` to be used within the Test App

### Create a Platform Event

1. Setup -> Quick Find -> Events -> Platform Events -> New Platform Event:

![event](https://raw.githubusercontent.com/kdcllc/CometD.NetCore/master/img/new-platform-event.jpg)

2. Add Custom Field

![event](https://raw.githubusercontent.com/kdcllc/CometD.NetCore/master/img/new-platform-event-field.jpg)

(note: use sandbox custom domain for the login to workbench in order to install this app within your production)

Use workbench to test the Event [workbench](https://workbench.developerforce.com/login.php?startUrl=%2Finsert.php)

## OAuth Apps

[Use login instead of test](https://github.com/developerforce/Force.com-Toolkit-for-NET/wiki/Web-Server-OAuth-Flow-Sample#am-i-using-the-test-environment)

## Special thanks to our contributors

- [Martin Podlubny](https://github.com/martin-podlubny)
- [jesbacon](https://github.com/jesbacon)
- [Chris Woolum](https://github.com/cwoolum)

## Related projects

- [Oyatel/CometD.NET](https://github.com/Oyatel/CometD.NET)
- [nthachus/CometD.NET](https://github.com/nthachus/CometD.NET)
- [tdawgy/CometD.NetCore](https://github.com/tdawgy/CometD.NetCore)
- [anthonyreilly/NetCoreForce](https://github.com/anthonyreilly/NetCoreForce)
- [eShopOnContainers](https://github.com/dotnet-architecture/eShopOnContainers)
