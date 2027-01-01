# Ports, use cases and adapters

Candle Forge uses lightweight hexagonal boundaries inside the existing console
project. Domain contains market/strategy rules. Application defines use cases and
the external capabilities they need. Infrastructure implements those capabilities.
The console and ASP.NET Core hosts own configuration, dependency injection and
entry points. React uses the HTTP boundary.

See [ADR001 – Hexagonal architecture](decisions/ADR001-hexagonal-architecture.md)
and the [architecture decision index](decisions/README.md) for the rationale
and consequences of the architectural choices.

## System context

![System context](diagrams/system-context.svg)

[Mermaid source](diagrams/system-context.mmd)

The CLI operates the market-data and simulation workflows. React and the API
provide the current web authentication foundation, with market-data business
endpoints planned for later development.

## Application architecture

![Application layers and dependency direction](diagrams/application-architecture.svg)

[Mermaid source](diagrams/application-architecture.mmd)

Solid arrows describe current dependencies or calls. The dashed API arrow marks
the planned application integration. Domain, Application and Infrastructure
are namespaces within the console project. See also the [database schema](database-schema.md).

## Market data pipeline

![Historical archive import, REST sync, verification and repair](diagrams/market-data-pipeline.svg)

[Mermaid source](diagrams/market-data-pipeline.mmd)

Archive rejections and affected intervals are committed with processing progress.
Automatic anomaly recovery and the scheduled repair workflow both use the same
bounded repair use case. Verification reports findings and the repair workflow
selects eligible intervals. See [archive import](archive-import.md), [REST sync](rest-sync.md),
[historical repair](historical-repair.md) and [ADR007](decisions/ADR007-verification-coverage-and-repair.md).

For individual archive recovery, synchronization, repair and incremental verification
flows, see the [detailed market data workflows](architecture/workflows.md).

## Deployment architecture

![Deployment architecture for staging and production](diagrams/deployment-architecture.svg)

[Mermaid source](diagrams/deployment-architecture.mmd)

GitHub Actions runs CI. Jenkins deploys develop to staging and eligible release
tags on main to production. Each environment has separate deployment artifacts,
service configuration, credentials and database. PostgreSQL runs in one Docker
container on the VPS. See [Jenkins deployment](jenkins.md), [Linux scheduling](linux-market-data.md)
and [ADR008](decisions/ADR008-ci-cd-and-environment-separation.md).

All diagrams are editable Mermaid sources with generated SVGs. Follow the
[diagram rendering guide](diagrams/README.md) to regenerate them.

## Source layout

```text
src/CandleForge/
  Domain/
  Application/
    Ports/
      IArchivePlanner.cs
      IArchiveDownloader.cs
      IArchiveCandleParser.cs
      IArchiveArtifact.cs
      ICandleSource.cs
      ICandleStore.cs
      IImportRecoveryStore.cs
      IMarketWriterLock.cs
      IMarketWriterLease.cs
      IRestCandleSource.cs
      ISyncProgressStore.cs
      IRequestThrottle.cs
      IRequestPermit.cs
      ISimulationStore.cs
      ITradeReportReader.cs
    UseCases/
      ImportCandles.cs
      ImportBinanceArchives.cs
      SynchronizeRestTail.cs
      PersistArchivePages.cs
      SourcePageAssembler.cs
      SimulateStrategy.cs
      BuildTradeReport.cs
    Contracts/
    Configuration/
    Exceptions/
  Infrastructure/
    Adapters/
      Binance/
      Coinbase/
      PostgreSql/
  Program.cs
```

Paths match namespaces, for example:

- `Application/Ports` → `CandleForge.Application.Ports`
- `Application/UseCases` → `CandleForge.Application.UseCases`
- `Application/Contracts` → `CandleForge.Application.Contracts`
- `Application/Configuration` → `CandleForge.Application.Configuration`
- `Application/Exceptions` → `CandleForge.Application.Exceptions`
- `Infrastructure/Adapters/Binance` → `CandleForge.Infrastructure.Adapters.Binance`
- `Infrastructure/Adapters/Coinbase` → `CandleForge.Infrastructure.Adapters.Coinbase`
- `Infrastructure/Adapters/PostgreSql` → `CandleForge.Infrastructure.Adapters.PostgreSql`

Each top-level Application/Infrastructure type has a matching file name, including
`ArchiveImportOptions.cs`, `IMarketWriterLease.cs` and `ImportWorkState.cs`. Private
implementation helpers can remain nested in their owning adapter. The existing
Domain organization is retained.

## Responsibilities and dependency direction

**Ports** describe external capabilities in Application terminology. They contain
no HTTP client or Npgsql implementation. The outbound interfaces,
including the writer lease and disposable archive artifact contracts, live here.
Not every interface needs to be a port, and use cases do not require additional
inbound interfaces merely to fit a directory scheme.

**UseCases** contains orchestration and its supporting page-assembly policy. It
depends on Ports, Contracts, Configuration, Exceptions and Domain. `SourcePageAssembler`
supports import use cases without introducing a generic service/repository layer.

**Contracts** contains Application request/result/state types and shared provider
identifiers. These remain separate from Domain rules and provider transport details.
An archive download result can carry the abstract disposable artifact capability;
its concrete file lifetime implementation stays in the Binance adapter.

**Configuration** contains typed Application options. Provider-specific HTTP/download
options stay with their owning adapter. **Exceptions** contains the Application-level
writer ownership/timeout errors used across the boundary.

**Adapters** groups related provider/persistence implementations. The Binance group
includes its parser, planner, downloader, timestamp unit and temporary-file helper.
The PostgreSql group includes its stores, reports, lock implementation and connection
ownership helper. Adapters implement Application ports and may use Domain types.
Application and Domain never import Infrastructure. Domain does not import Application.

**Hosts** remain the inbound adapters: CLI parsing/composition stays in the console
root, HTTP/authentication stays in the API project. Register concrete implementations
in the host composition root using constructor injection. B07 synchronization uses
the existing writer-lease protocol and its session-bound `ISyncProgressStore`.
`IRestCandleSource` returns bounded mutable REST observations, separately from archive
offsets. `IRequestThrottle` / `IRequestPermit` describe admission and normalized feedback;
the HTTP handler translates headers and owns response-lifetime permits. Its PostgreSQL
adapter shares traffic budgets across processes using a separate lock namespace.
See [REST sync and throttle contracts](rest-sync.md).

## Compatibility and verification

This organization changes C# namespace imports; consumers of the former flat
`CandleForge.Application` / `CandleForge.Infrastructure` namespaces must update their
`using` directives. It introduces no new assembly, dependency or database migration.
Fully qualified CLR type names and typed-logger categories follow the new namespaces;
custom reflection consumers or category-specific logging filters must account for that.
CLI syntax, configuration section names, stored data, SQL, JSON formats, source
identity, bulk writes and writer-lock semantics retain their existing behavior.

The console/API hosts, tests, process worker and development benchmark use the new
namespaces. Existing contract, HTTP, recovery, migration and PostgreSQL workflow tests
verify the behavior. No folder-name-only tests are required for this structural change.
