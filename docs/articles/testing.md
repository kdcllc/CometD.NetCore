# Running tests and coverage

The xUnit tests are in `tests/CometD.NetCore.Tests` and target `net10.0`, so you need the .NET 10 SDK. They run against an in-process fake Bayeux server on `127.0.0.1` and need no Salesforce account or external network access.

```bash
dotnet test CometD.NetCore.sln
```

An unfiltered run collects coverage of the `CometD.NetCore` assembly and fails below 80% line or 70% branch coverage. Filtered runs (`dotnet test --filter ...`) are not gated. The reports (`coverage.cobertura.xml` and `coverage.json`) are written to `tests/CometD.NetCore.Tests/TestResults/coverage/`.

## Building this site

```bash
dotnet tool restore && dotnet docfx docs/docfx.json
```

The site is written to `docs/_site/`.
