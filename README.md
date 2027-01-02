# Candle Forge

[![CI — develop](https://github.com/christian-hofmeister/candle-forge/actions/workflows/ci.yml/badge.svg?branch=develop)](https://github.com/christian-hofmeister/candle-forge/actions/workflows/ci.yml)
[![Latest release tag](https://img.shields.io/github/v/tag/christian-hofmeister/candle-forge?sort=semver&label=release)](https://github.com/christian-hofmeister/candle-forge/tags)

**A .NET and PostgreSQL platform for historical cryptocurrency market data and reproducible trading strategy research.**

Candle Forge is an engineering and quantitative research learning project. It imports,
validates and maintains Coinbase and Binance Spot market data, runs persisted strategy
simulations, and deploys a React authentication foundation to separate staging and
production environments. Simulation management screens and further strategy features
are planned. All trading is simulated.

[Getting started](#setup-and-first-import) · [Architecture](docs/architecture.md) ·
[Performance](#production-performance) · [Simulation showcase](#strategy-simulations) ·
[Development workflow](#development-workflow)

## Project highlights

- **Market data engineering** — idempotent imports, archive checksums, transactional
  checkpoints, resumable processing, REST synchronization and audited gap repair.
- **Data quality and performance** — provider-specific candle identity, documented
  trading coverage, monthly verification cache with transactional invalidation.
- **Reproducible research** — versioned strategy configurations, run-owned candle
  snapshots, decisions, simulated orders and fills, equity and drawdown metrics.
- **Platform engineering** — hexagonal boundaries, PostgreSQL and Flyway, automated
  backend/frontend checks, Jenkins deployments and systemd scheduling.
- **Web foundation** — React, ASP.NET Core, OpenID Connect and administrator authorization.

## Production performance

BTCUSDT production measurements from December 31, 2026 and the V12 rollout on January 1, 2027 (release `v0.2.5`).

| Metric | Observed result |
| --- | ---: |
| Historical dataset | ~4.9 million one-minute candles since August 2017 |
| Previous full status | 984 s |
| Optimized full status | 14.093 s (69.8× faster) |
| Incremental status | 3.226 s (305.0× faster) |
| Additional verification storage | 120 KiB |
| Historical missing expected intervals | 318 |
| Invalid candles / provenance conflicts | 0 / 0 |
| Scheduled REST synchronization | Every five minutes |

![Production verification wall times: 984 seconds before optimization, 14.093 seconds for full status and 3.226 seconds for incremental status](docs/images/verification-performance.svg)

These are operator-observed elapsed wall times from production reports across the
V12 deployment. The incremental report reused 113 historical months. The measurements
reflect that workload and environment. See the [production measurement record](docs/verification-performance.md#production-measurements-2027-01-01)
and [incremental verification ADR](docs/decisions/ADR009-incremental-verification.md).

## System overview

![Candle Forge system context](docs/diagrams/system-context.svg)

Explore the [application architecture](docs/architecture.md), [database schema](docs/database-schema.md),
[market data pipeline](docs/architecture.md#market-data-pipeline) and [deployment architecture](docs/architecture.md#deployment-architecture).

## Web application showcase

The current React workspace demonstrates Microsoft sign-in, session state,
administrator authorization and API liveness. Simulation and research screens
are planned in the [admin frontend roadmap](docs/admin-frontend.md).

| Signed-out workspace | Signed-in administrator |
| --- | --- |
| [![Signed-out React workspace with Microsoft sign-in and a responding API](docs/images/dashboard-user.png)](docs/images/dashboard-user.png) | [![Signed-in React workspace showing administrator access granted and API liveness](docs/images/dashboard-admin.png)](docs/images/dashboard-admin.png) |

## Market data series management

Flyway V13 introduces a PostgreSQL-backed Binance Spot series registry. The CLI
supports registration, configuration, archive/REST onboarding, verification-based
activation and disabling. See the [series onboarding guide](docs/market-series-onboarding.md)
for existing-history adoption and safe initialization of new pairs. Centralized
maintenance is available through `sync-all`, `verify-all`, `repair-all` and `status-all`.
See the [batch maintenance guide](docs/market-series-maintenance.md#batch-commands)
for configuration, scopes and exit codes. The central systemd services and timers
are included in release artifacts for both environments; see the
[installation, staging cutover and rollback procedure](docs/linux-market-data.md).

## Current development direction

The next phase prioritizes reliable historical market data infrastructure, adding
Binance Spot beside the existing Coinbase importer. Resumable monthly/daily archive
imports, atomic checkpoints, completed-tail REST synchronization and shared writer
and traffic protection are implemented alongside historical verification, repair,
incremental status reporting and Linux scheduling. Existing simulations, reports
and web authentication are retained.

See the [roadmap](docs/ROADMAP.md), [implementation roadmap](docs/IMPLEMENTATION-ROADMAP.md),
[current status](docs/STATUS.md) and
[prioritized Binance backlog](docs/binance-backlog.md) before starting new work.

## Stack and structure

- .NET 11 (stable), pinned by `global.json`; install the .NET 11 SDK to develop.
- PostgreSQL 19 in Docker Compose, locally and on the VPS. The image is pinned to 19.0.
- Node.js 26 LTS and npm 11 for the React admin frontend, selected by its `.nvmrc`.
- Npgsql 11 for parameterized SQL; Flyway CLI for versioned SQL migrations.
- Built-in hosting, configuration, dependency injection and structured logging.
- Import and simulation need no Azure services or Coinbase credentials. Optional web
  sign-in uses a Microsoft Entra app registration.

The console project currently contains the `Domain`, `Application` and `Infrastructure`
namespaces: market/simulation rules, use cases/ports, and HTTP/PostgreSQL adapters.
The separate API host composes web/authentication concerns; React has separate build
tooling. Hosts own their configuration and composition roots. Future business endpoints
should reuse Application use cases, extracting libraries when the host boundary needs them.

Application is organized into `Ports`, `UseCases`, `Contracts`, `Configuration` and
`Exceptions`. Infrastructure implementations live under `Adapters/Binance`,
`Adapters/Coinbase` and `Adapters/PostgreSql`, with namespaces matching those folders.
Top-level types have matching file names, including `ArchiveImportOptions.cs`.
See [source layout and dependency rules](docs/architecture.md).
The [Architecture Decision Records](docs/decisions/README.md) document the design
rationale, alternatives and consequences for the implemented system.

The planned browser workflow and shared architecture are described in the
[admin frontend plan](docs/admin-frontend.md). Authentication is implemented; business
screens remain future work and the console is the entry point for imports/simulations.

Shared import, simulation configuration and report contracts are documented in
[Application contracts](docs/application-contracts.md). Simulation JSON supports an optional
`schemaVersion` (currently 1) and `strategyVersion` to reject unintended strategy changes.

## API host

A separate ASP.NET Core host provides a local liveness endpoint at
`http://localhost:5080/api/health`. Run it with
`dotnet run --project src/CandleForge.Api`. See the [API host guide](docs/api.md)
for configuration, verification, and current scope. Business endpoints and the
admin features are not implemented yet. A React and TypeScript stub checks API
connectivity. See [local admin frontend development](docs/admin-development.md)
for prerequisites, start commands, routing, and frontend build verification.
The generated OpenAPI document is available at `/api/openapi/v1.json`; see the
[API host guide](docs/api.md#openapi) for the documented contract and proxy routing.
HTTP JSON uses exact decimal strings and explicit UTC instants; the
[serialization rules](docs/api.md#http-json-serialization-rules) define accepted input,
precision and output formats. Console configuration files keep their existing format.

The API supports Microsoft personal-account login, secure cookie sessions, explicit
administrator approval and CSRF protection. Authentication is disabled until configured;
protected endpoints remain denied. See [authentication setup](docs/authentication.md)
for Entra, Nginx, persistent keys and the first staging login. The React frontend
shows sign-in and administrator status and provides Microsoft sign-in and protected
sign-out controls. Health and OpenAPI remain public.
For login/logout development without deploying a feature branch, follow the
[local HTTPS and Microsoft authentication setup](docs/local-authentication.md).

## Development workflow

- [Git branch flow and release management](docs/git-flow.md)
- [Pull request workflow](docs/git-pr.md)
- [Dependabot workflow](docs/git-dependabot.md)

## Continuous integration

The [GitHub Actions workflow](docs/github-actions.md) validates pull requests and
pushes to `develop` and `main` with backend builds, unit and PostgreSQL integration
tests, Flyway migration validation, and frontend tests and builds.

[Dependabot](docs/git-dependabot.md) proposes weekly NuGet, npm and GitHub Actions
dependency updates for `develop` and raises security update pull requests.

The [Jenkins pipeline](docs/jenkins.md) builds the application, runs unit and isolated
PostgreSQL integration tests, and archives a release package. See the guide for agent
prerequisites, Multibranch Pipeline setup, and verification. After successful checks,
`develop` deploys the web application to staging; version tags on `main` deploy to
production. See the guide for the required VPS services, permissions and HTTPS setup.

![Staging and production deployment architecture](docs/diagrams/deployment-architecture.svg)

### Delivery showcase

**Jenkins staging pipeline** — successful `develop` builds, automated checks,
release artifacts and deployment stages.

[![Successful Jenkins develop pipeline with green build, test and deployment stages](docs/images/jenkins-develop-pipeline.png)](docs/images/jenkins-develop-pipeline.png)

<details>
<summary>GitHub Actions and Dependabot screenshots</summary>

**GitHub Actions** — successful Backend and Frontend checks, including
PostgreSQL integration tests and Flyway validation.

[![GitHub Actions run showing successful Backend and Frontend jobs and backend test steps](docs/images/github-actions-ci.png)](docs/images/github-actions-ci.png)

**Dependabot** — a merged grouped update covering five .NET packages.

[![Merged Dependabot pull request showing five grouped Microsoft package updates](docs/images/dependabot-pull-requests.png)](docs/images/dependabot-pull-requests.png)

</details>

## Strategy simulations

### Simulation showcase

The equity series below comes from the persisted `MR-H1-5` mean-reversion
experiment, evaluated on Coinbase BTC-EUR hourly candles in January–June 2025.
The run recorded 4,344 hourly mark-to-market observations, with fees and slippage
included in the simulation. Initial capital was EUR 10,000 and final equity was
EUR 10,233.80 (+2.34%), with maximum close-to-close drawdown of 2.14%.

![Persisted hourly simulated BTC-EUR equity curve from January through June 2025, starting at EUR 10,000 and ending at EUR 10,233.80](docs/images/equity-btc-eur-h1-2025.svg)

The run is a development experiment with 22 closed positions. See its
[parameters, provenance and interpretation](docs/experiments/2025-mean-reversion.md)
and the [chart source and regeneration instructions](docs/images/README.md).
Past simulated results do not establish future profitability.

### Running simulations

Recorded development results: [BTC-EUR H1 2025 experiment log](docs/experiments/2025-h1.md).
Mean-reversion variants: [5% and 4% thresholds, H1 and Q3 results](docs/experiments/2025-mean-reversion.md).
ETH threshold experiments: [reported results for 6%, 5%, 4% and 3%](docs/experiments/eth-mean-reversion.md).
BTC interval comparison: [hourly versus 15-minute candles with a 24-hour lookback](docs/experiments/2025-btc-intervals.md).

Apply Flyway V3, then run a simulation with a separate allocation of capital:

```powershell
flyway migrate
flyway validate
dotnet run --project src/CandleForge -- simulate simulation.example.json
```

The example uses the January 2025 BTC-EUR hourly candles, EUR 10,000 initial capital,
a 24-candle breakout lookback, a 24-candle holding period, and a strategy-selected budget
of 20% of available cash per entry. Fees and slippage are explicit assumptions. No live
trading takes place. Each run retains its own market-data snapshot, decisions, simulated
orders/fills, equity curve and results. Complete time ranges are required; data gaps fail
the run. See [simulation rules, schema, queries and indexes](docs/simulations.md) before
interpreting results or changing assumptions. Existing data is not migrated automatically
by the application; run Flyway before using this command.

Read an existing completed simulation without running it again:

```powershell
dotnet run --project src/CandleForge -- report 63d1061c-5fbf-4caa-8879-8077611b62de
```

Replace the UUID with your run ID. The report lists closed trades, decision reasons,
holding periods, entry/exit fees and net profit, followed by remaining open positions,
win rate, portfolio drawdown and a buy-and-hold comparison.
The report also includes gross MFE/MAE per closed trade and open lot from its saved candle
snapshot, with exit-candle boundary handling documented in the simulation guide.
No new migration is required; existing V3 simulations are supported. See [trade report semantics](docs/simulations.md#trade-report).

Reports also compare a fixed 20% buy-and-hold allocation with 80% uninvested cash,
alongside the existing 100% benchmark. Both buy once at the first eligible open after
warm-up using the recorded entry fees and slippage, with no rebalancing or cash interest.
Both show maximum close-to-close drawdown from the saved candle snapshot, starting
with initial capital as the peak and excluding warm-up candles. Final valuations do not
deduct hypothetical exit costs. Re-run `report RUN_ID` for existing completed runs;
no new simulation or migration is needed.

To test profit/loss exits at candle close instead of only a fixed holding period:

```powershell
dotnet run --project src/CandleForge -- simulate simulation.exit-rules.example.json
```

The example selects breakout v2 with 2% estimated net take profit, 2% estimated net stop
loss, and a 24-candle maximum holding period. Execution still occurs at the next open,
so targets are not guaranteed fill prices. Existing files without target parameters keep
breakout v1 behavior. See [exit-rule definitions](docs/simulations.md#close-time-exit-rules-breakout-v2).

To test one bounded averaging-down entry, use breakout v3:

```powershell
dotnet run --project src/CandleForge -- simulate simulation.scale-in.example.json
```

The example buys once more at a 2% estimated net loss using 20% of remaining cash. Both
entries share a 2% profit target, a 4% loss limit and a 24-candle limit from the first buy.
These are experiment settings; additional exposure can increase losses. Reports group the
entries into one position phase and retain separate lot details. No migration is required.

To compare an entry after a decline instead of a breakout:

```powershell
dotnet run --project src/CandleForge -- simulate simulation.mean-reversion.example.json
```

`mean-reversion v1` buys after a close-to-close drop of at least 5% over 24 candles. The
example retains the v2 stop-4 comparison's 20% allocation, 2% profit target, 4% stop,
24-candle maximum holding, 0.1% fee and 0.1% slippage, with no scale-ins. The threshold
is an experiment hypothesis. Existing files without `strategy` continue using breakout.
See [mean-reversion semantics](docs/simulations.md#mean-reversion-v1).

To test a pause after an executed stop-loss exit, add
`"cooldownAfterStopLossBars": 24` to a mean-reversion configuration. This selects
mean-reversion v2; omitting it or setting it to zero retains v1 behavior. Negative
values and nonzero cooldowns for breakout are rejected. At a one-hour interval,
24 bars means 24 hours; at 15 minutes use 96 bars for the same duration.
The pause starts at the executed stop-loss sell that closes the position, not at
the signal. A new buy may execute exactly at the end of the pause, based on the
preceding completed candle. Take-profit and maximum-holding exits do not start a
pause. Decisions suppressed by the pause are recorded as `StopLossCooldownActive`.
The setting is retained in the run configuration and existing reports support v2;
no migration is required. Use a separate configuration file to compare with v1.

## Setup and first import

Install the .NET 11 SDK, Docker Engine with Compose (Docker Desktop on Windows), and the [Flyway CLI](https://documentation.red-gate.com/flyway/reference/usage/command-line)
(Community commands are sufficient). Add Flyway to `PATH` on Windows/Linux and in Jenkins.
Copy `.env.example` to `.env` and replace its password with a long random value.
The `.env` file is ignored by Git. On Linux, restrict it with `chmod 600 .env`.
From the repository root:

```bash
docker compose up -d --wait postgres
docker compose ps
docker compose exec postgres psql -U candleforge -d candleforge -c 'SELECT version();'
```

Compose initializes `candleforge` as the database and bootstrap administrator on the first
start of an empty volume. Use that account for initial setup and Flyway; provision a separate
application login with only required data privileges before deploying the importer on the VPS.
Changing `.env` later does not change an existing database user's password; use PostgreSQL's
password management for rotations. Compose reads `.env`, but does not export it to your shell.

PowerShell configuration (use the password configured in `.env`):

```powershell
$env:Database__ConnectionString = 'Host=127.0.0.1;Port=5434;GSS Encryption Mode=Disable;Database=candleforge;Username=candleforge;Password=your-local-password'
$env:FLYWAY_URL = 'jdbc:postgresql://127.0.0.1:5434/candleforge'
$env:FLYWAY_USER = 'candleforge'
$env:FLYWAY_PASSWORD = 'your-local-password'
```

On Linux, configure the same database for Flyway using environment variables:

```bash
export POSTGRES_PASSWORD='the-password-configured-in-your-env-file'
export Database__ConnectionString="Host=127.0.0.1;Port=5434;GSS Encryption Mode=Disable;Database=candleforge;Username=candleforge;Password=$POSTGRES_PASSWORD"
export FLYWAY_URL='jdbc:postgresql://127.0.0.1:5434/candleforge'
export FLYWAY_USER='candleforge'
export FLYWAY_PASSWORD="$POSTGRES_PASSWORD"
```

Flyway uses a JDBC URL plus separate credentials; the application uses an Npgsql connection
string. Both must point to the same database and schema. Credentials belong in local
environment variables or Jenkins credentials, never in committed configuration.

The loopback Docker connection examples disable GSS session encryption because this setup
uses password authentication without Kerberos. Npgsql's default GSS mode is `Prefer`,
which can fail with Windows credentials against the Linux container. This setting
does not disable TLS; configure TLS separately if the database is accessed over a network.

Then, from the repository root:

```bash
dotnet build CandleForge.slnx
dotnet run --project src/CandleForge -- check-db
flyway info
flyway migrate
flyway validate
dotnet run --project src/CandleForge -- import BTC-EUR 3600 2025-01-01T00:00:00Z 2025-02-01T00:00:00Z
```

Flyway reads `flyway.conf` and the versioned SQL files in `database/migrations`. It records versions
and checksums in `flyway_schema_history`. Add future changes as `V2__Description.sql`, etc.;
never edit an applied migration. Naming validation is enabled, `clean` is disabled and
automatic baselining is disabled. Run `flyway migrate` before each deployment/import after
schema changes. The application no longer accepts the `migrate` command or changes schemas.

`--help` works without a database. Application exit codes: 0 success,
1 failure, 130 cancellation. Ctrl+C cancels supported HTTP/database operations.

Use `check-db` to test the application's configured connection without calling Coinbase or
writing market data. Failures report exception types, PostgreSQL SQLSTATE and socket error
codes without printing exception messages, passwords or connection strings. Shell environment
changes apply only to that shell and child processes; an IDE or another terminal may use
different connection settings. Passwords containing semicolons must be quoted correctly in
Npgsql connection strings; use a connection-string builder when constructing them dynamically.

## Import contract

The source is Coinbase **Advanced Trade public market candles**:
`GET https://api.coinbase.com/api/v3/brokerage/market/products/{product_id}/candles`.
The endpoint returns at most 350 buckets. The importer requests at most 300 intervals per
window, sequentially, with a delay between requests. HTTP 429, server errors and connection
or timeout failures have bounded retries. `Retry-After` is respected; delays over one minute
stop the import so the operator can retry later. No account, key or trading permission is used.

- Supply a product ID such as `BTC-EUR` or `BTC-USD`.
- Intervals in seconds: `60`, `300`, `900`, `1800`, `3600`, `7200`, `14400`, `21600`, `86400`.
- Ranges are **[start inclusive, end exclusive)**, in ISO 8601 UTC with a trailing `Z`.
  Both boundaries must align with the interval. The end must be at or before the current
  time; unfinished candles are rejected.
- Prices and volume use `decimal` / PostgreSQL `numeric`. Unix timestamps are converted
  explicitly to UTC and stored as `timestamptz`.
- Overlapping buckets outside the window are ignored. Buckets are sorted; identical
  duplicates collapse, conflicting duplicates or invalid values fail the page.
- Missing intervals are counted in logs and `import_pages`. They are not replaced by
  zero-price candles. Valid zero-volume candles are retained. Provider history does not
  guarantee complete coverage; later simulations must account for missing data.
- Candle identity is `(provider_id, instrument, interval_seconds, open_time)`, enforced by
  the primary key. Coinbase reimports upsert provider corrections; source-backed Binance
  imports accept identical values and reject unexplained conflicts.
- Each page's candles and audit record commit in one transaction. Coinbase executions
  retain the existing whole-range replay/new-run behavior after interruption. Binance
  archive commands resume from committed source offsets under the B06 writer protocol.
  Neither path infers complete coverage from the latest stored timestamp.

Inspect imported data and actual storage:

```sql
SELECT p.code AS provider, c.instrument, c.interval_seconds, count(*), min(c.open_time), max(c.open_time)
FROM candles AS c JOIN providers AS p ON p.id = c.provider_id
GROUP BY p.code, c.instrument, c.interval_seconds;

SELECT run_id, start_time, end_time, candle_count, missing_intervals
FROM import_pages ORDER BY imported_at DESC LIMIT 20;

SELECT r.id, p.code AS provider, r.instrument, r.interval_seconds, r.requested_start, r.requested_end
FROM import_runs AS r JOIN providers AS p ON p.id = r.provider_id
ORDER BY r.created_at DESC LIMIT 20;

SELECT pg_size_pretty(pg_database_size(current_database()));
SELECT pg_size_pretty(pg_total_relation_size('candles'));
```

## Verification

```bash
dotnet test CandleForge.slnx
```

Simulation unit tests additionally cover no look-ahead, next-open fills, strategy-selected
budgets, fee-inclusive affordability, rejected short sales, end-of-data cancellation,
mark-to-market equity, drawdown, deterministic replay, cancellation and missing data.
The PostgreSQL simulation test checks V3, snapshot independence from imported corrections,
configuration reuse, complete order/fill/decision persistence and atomic result rollback.

Unit tests do not call live Coinbase APIs. They cover boundaries, pagination, missing
intervals, ordering, duplicates, unfinished candles, replay after failure, decimal parsing
and HTTP request mapping. The PostgreSQL integration test is skipped unless configured:

```bash
export CANDLE_FORGE_TEST_DATABASE='Host=127.0.0.1;Port=5434;GSS Encryption Mode=Disable;Database=candleforge_test;Username=candleforge;Password=your-local-password'
export FLYWAY_URL='jdbc:postgresql://127.0.0.1:5434/candleforge_test'
export FLYWAY_USER='candleforge'
export FLYWAY_PASSWORD='your-local-password'
dotnet test CandleForge.slnx
```

Use a dedicated disposable test database. The tests create and drop isolated schemas
and invoke the real Flyway CLI to check fresh installation, migration replay and V1-to-V2
data preservation, then check candle uniqueness, immutable run metadata, foreign keys and
transaction rollback of providers, runs, candles and pages when an audit insert fails. Flyway must be on
`PATH`; both connection settings must address the same test database. The test overrides
Flyway's default schema to its isolated schema. Without both database settings it is skipped.

Create the test database once with:

```bash
docker compose exec postgres createdb -U candleforge candleforge_test
```

## Transition from the original migration runner

For an empty database, run `flyway migrate` normally. For a database already initialized
by the old `CandleForge migrate` command, back up the database and verify that `candles`
and `import_pages` exactly match `V1__Initial.sql`, and that `schema_migrations` contains
version 1. Only for that verified schema, register the existing version without rerunning DDL:

```bash
flyway -baselineVersion=1 -baselineDescription=Legacy_initial_schema baseline
flyway migrate
flyway validate
```

Do not baseline an empty or mismatched schema: baselining marks V1 as already present
without checking its contents. Keep the legacy `schema_migrations` table as an unused
historical record; Flyway does not read it. No candle or import audit data needs deletion.
Future migrations start at V2 for both fresh and baselined databases.

## Normalized schema (V2)

`V2__Introduce_providers_and_import_runs.sql` separates provider identity and run metadata
from individual candles and page audit records. V1 remains unchanged. The tables follow 3NF:
provider codes depend on provider identity, run configuration depends on run identity, and
page attributes depend on `(run_id, start_time)`. Instrument strings remain provider-specific
identifiers; no instrument catalog is required by the current import use case.

```mermaid
erDiagram
    providers ||--o{ candles : provides
    providers ||--o{ import_runs : supplies
    import_runs ||--o{ import_pages : contains
    providers {
        integer id PK
        text code UK
    }
    candles {
        integer provider_id PK,FK
        text instrument PK
        integer interval_seconds PK
        timestamptz open_time PK
        numeric open
        numeric high
        numeric low
        numeric close
        numeric volume
    }
    import_runs {
        uuid id PK
        integer provider_id FK
        text instrument
        integer interval_seconds
        timestamptz requested_start
        timestamptz requested_end
        timestamptz created_at
    }
    import_pages {
        uuid run_id PK,FK
        timestamptz start_time PK
        timestamptz end_time
        integer candle_count
        integer missing_intervals
        timestamptz imported_at
    }
```

Before applying V2 to an existing database, stop imports and take a backup. Run `flyway migrate`
and `flyway validate`, then deploy the matching application version. V1 code cannot write V2.
Flyway runs V2 transactionally on PostgreSQL. Existing prices, timestamps, volumes, page
audit records and run IDs are retained. Providers are collected from both legacy tables.
Runs with conflicting legacy market metadata cause the migration to fail rather than lose data.
Legacy requested time ranges remain NULL because saved pages cannot establish the original
request boundaries. New runs store both boundaries. A run is first persisted with its first
committed page; a failure before that page leaves no run record. Reusing a run ID with different
configuration is rejected. A new execution still gets a new run ID and safely replays candles.

## VPS deployment and storage

The intended host is the existing Ubuntu x64 VPS, with no Azure dependency. The decision
is to run Candle Forge's PostgreSQL 19 in Docker, independently of the native PostgreSQL 18
mail cluster. Port `127.0.0.1:5434` avoids its port 5432 and the old 16 cluster's port 5433.
Confirm 5434 is free before starting. Native mail clusters and their APT sources need no
changes. The importer can run natively, on demand or later through a `systemd` timer.

Keep `compose.yaml` and the protected `.env` in a stable directory on the VPS, separate
from versioned application release directories. Use the same Compose project name across
releases so the `candle-forge_postgres-data` volume is reused. PostgreSQL data is stored in
that volume at `/var/lib/postgresql`; it survives container recreation and `docker compose down`.
Do not use `down --volumes` for a database whose data must be retained.

For updates, deliberately update the image tag, pull and recreate the container. Minor
updates require a brief restart; major updates need a planned database migration, not just
an image tag change. A volume is not a backup: schedule PostgreSQL-aware backups such as
`pg_dump -Fc`, copy them off the VPS and verify restores. Container logs are rotated by
Compose; database, WAL and backup storage still need monitoring.

Publish on a development machine or CI runner, then copy the output to a versioned release
directory on the VPS:

```bash
dotnet publish src/CandleForge -c Release -r linux-x64 --self-contained true -o publish
```

Run the published `CandleForge` executable with the arguments above. Supply the connection
string through a protected environment file or service configuration. Use an unprivileged
application account, keep PostgreSQL bound to localhost, and verify native Linux runtime
prerequisites before execution. Console deployment remains manual; Jenkins can deploy
the separate API and frontend as described in the [Jenkins guide](docs/jenkins.md).

Published output includes `flyway.conf` and `database/migrations`. Install the Flyway CLI
on the deployment host (or Jenkins agent), configure its database credentials, and run
`flyway migrate` from the release directory before starting the console application.
The Jenkins web deployment runs `migrate` and `validate` automatically before installing
and starting the new API version on staging and production. Configure the two environment
credentials as described in the [Jenkins deployment guide](docs/jenkins.md#deployment-database-credentials).
Migration or validation failure stops deployment and leaves the API stopped.
Flyway is a deployment dependency;
the console importer does not launch Java or Flyway during normal execution.

With approximately 32 GB free disk and 3.8 GiB available RAM reported initially, begin
with one or two products and hourly candles. One non-leap year is 8,760 hourly rows per
product versus 525,600 minute rows (60 times as many). Storage also includes indexes,
audit pages, PostgreSQL WAL, logs and backups; measure the first import rather than
assuming a fixed bytes-per-candle estimate. Reserve disk headroom and put backups on a
different machine. Avoid importing all products or retaining raw API responses. Add
retention and log rotation before scheduling continuous imports.

Storage can be expanded when measurements justify it. The owner reported an optional
20 GB expansion for EUR 1.36/month on November 24, 2026; this is a planning input, not a
verified provider price. Disk capacity is therefore not a permanent limit on the data model.

## References

- [.NET 11 release](https://devblogs.microsoft.com/dotnet/announcing-dotnet-11/)
- [Coinbase public candles](https://docs.cdp.coinbase.com/api-reference/advanced-trade-api/rest-api/public/get-public-product-candles)
- [PostgreSQL releases](https://www.postgresql.org/docs/release/)
- [Flyway CLI](https://documentation.red-gate.com/flyway/reference/usage/command-line)

### Explicit market data providers (B01)

Import requests and simulation configurations identify their provider explicitly:
`coinbase-advanced` or `binance-spot`. Omitting the provider retains the legacy
Coinbase behavior, including existing schema-version-1 simulation JSON files.

The console accepts an optional trailing provider selection:

```sh
dotnet run --project src/CandleForge -- import BTC-EUR 3600 2025-01-01T00:00:00Z 2025-02-01T00:00:00Z --provider coinbase-advanced
```

Simulation JSON accepts an optional `provider` property. For Binance datasets, use
`"provider": "binance-spot"` and an instrument such as `"BTCUSDT"`. Provider codes
and instruments are case-sensitive. Coinbase uses separated product IDs (`BTC-EUR`);
Binance uses alphanumeric symbols (`BTCUSDT`). Validation checks syntax, not exchange
listing availability, and never infers or converts quote currencies.

Binance one-minute archive imports compose the parser, download and bulk-persistence
components (B03–B06). The Coinbase HTTP adapter rejects other
providers. B01 required no schema migration or modification of existing data.

### Import provenance and recovery storage (B02)

Run `flyway migrate` to apply the additive V4 migration before using the updated
application. It records archive URL/content identity, published-checksum availability,
work lifecycle, source-record offsets and page provenance. Existing candles, audits
and simulation snapshots are preserved; legacy imports do not acquire inferred checkpoints.

The Application recovery port commits candles, page audits and progress atomically.
B04/B06 compose it with verified archive downloads and resumable console orchestration.
See [import recovery](docs/import-recovery.md) for identity, states, restart behavior,
conflict handling and the distinction between processing progress and verified coverage.

### Streaming Binance archive parser (B03)

`BinanceArchiveParser` reads local, seekable single-CSV ZIP archives in bounded
batches. It validates one-minute Spot records, explicit milliseconds/microseconds,
exact decimal values, ordering, duplicates and ZIP length/CRC. Batches retain
source-record offsets, including filtered records, without writing checkpoints.

Run the local deterministic fixtures with:

```sh
dotnet test CandleForge.slnx --configuration Release --filter FullyQualifiedName~BinanceArchiveParserTests
```

See [parser inputs, limits and recovery semantics](docs/binance-archive-parser.md).
No additional configuration or migration is required. Binance CLI imports are
available through B06's explicit archive/provider import paths described below.

### Binance archive downloads (B04)

`BinanceArchivePlanner` selects monthly history and a daily tail from a configurable
instrument and UTC range. `IArchiveDownloader` streams canonical Binance archive URLs
to bounded temporary storage, verifies adjacent published SHA-256 checksums and returns
read-only, seekable artifacts compatible with B03. Callers must dispose artifacts.
Missing files remain unresolved availability outcomes and never prove candle coverage.

Console-host settings bind to `BinanceArchives` and validate at startup. Defaults
require a published checksum, allow 256 MiB per archive / 512 MiB per-process storage,
and use four attempts with bounded retries and a two-minute attempt timeout. Set an
absolute `BinanceArchives__TemporaryDirectory` when a service needs a dedicated path.
No additional dependency or migration is required; these registrations do not activate
a Binance import command.

```sh
dotnet test CandleForge.slnx --configuration Release --filter FullyQualifiedName~BinanceArchiveDownloadTests
```

See [archive planning, integrity policy and cleanup](docs/binance-archive-downloads.md)
for publication windows, checksum unavailability opt-in, ownership and all settings.

### Bounded atomic bulk persistence (B05)

Source-backed recovery pages now use PostgreSQL binary COPY into transaction-local
staging and a conflict-checking merge. Candles, page provenance and source progress
commit atomically; conflicting stored values reject the whole page. Legacy Coinbase
writes and V1–V4 migrations retain their existing behavior.

`SourcePageAssembler` maps bounded parser batches to consecutive persistence time
pages, retaining filtered/duplicate source offsets and explicit source exhaustion.
`PersistArchivePages` binds the actual source revision before committing those pages.
Recovery reads return both the committed source offset and `NextPageStart`.

The console host validates `ArchivePersistence__MaxCandlesPerPage` and
`ArchivePersistence__MaxSourceBatchRecords` (both default to 1,000; range 1–100,000).
Keep the parser batch size within both limits. No additional database migration or
dependency is required. B06 supplies the resumable Binance console import command.

```sh
dotnet test CandleForge.slnx --configuration Release --filter FullyQualifiedName~SourcePageAssemblerTests
```

See [bulk persistence, recovery and repeatable measurements](docs/bulk-import-persistence.md)
for the page/transaction contract and the development-only benchmark tool. The
recorded 10,000/50,000-candle local measurements are not production throughput targets.

### Resumable Binance archive import (B06)

After configuring `Database__ConnectionString` and applying Flyway migrations:

```sh
dotnet run --project src/CandleForge -- import-archive BTCUSDT 2025-01-01T00:00:00Z 2025-02-01T00:00:00Z
```

The provider-specific `import BTCUSDT 60 START_UTC END_UTC --provider binance-spot`
form also works. `import-archive ETHUSDT` without boundaries defaults to the previous
complete UTC calendar month. Configure optional boundaries/resource limits under
`ArchiveImport`; the default maximum is 64 archives per invocation. Parser batch
size automatically fits both B05 limits unless explicitly configured.

Verified source identity, committed offsets and time boundaries drive restart.
Re-running the same command validates fresh archive identity, resumes interrupted
work or skips Completed work. CSV prefixes are validated again and counted by data
record, preserving duplicates and supporting changed parser batch sizes.

Both Binance and Coinbase imports acquire a bounded PostgreSQL session-level lock
per provider/instrument/interval. Writes use the owning session and cannot reopen
after ownership loss. Use direct/session-affine PostgreSQL connections. External
transaction-mode poolers are unsupported. Npgsql 11 removed multiplexing; remove
the connection-string options `Multiplexing` (even when false) and
`Write Coalescing Buffer Threshold Bytes` before deploying the upgrade.
See the [Npgsql 11 release notes](https://www.npgsql.org/doc/release-notes/11.0.html).

Binance exit codes: `0` processed/unchanged without unresolved outcomes, `1` failure,
`3` missing/unpublished archives or audited gaps, `4` lock wait timeout, `130` cancellation.
Successful source processing does not certify complete historical coverage.

See [archive import commands, settings and recovery](docs/archive-import.md) for
defaults, cleanup, source changes, locking and test details. No live Binance smoke
test or full-history production import has been performed for this implementation.

### Completed Binance REST synchronization and shared throttle (B07)

Apply Flyway V6, then select an explicit aligned UTC baseline for the first run:

```sh
dotnet run --project src/CandleForge -- sync BTCUSDT 2025-02-01T00:00:00Z
dotnet run --project src/CandleForge -- sync BTCUSDT
```

The first start can also be configured as `RestSync__BootstrapStart`. Later runs
reload committed progress and replay `RestSync__OverlapMinutes` (default 5, max 1440).
Each invocation captures one completed-minute cutoff, catches up in bounded pages
(`RestSync__PageMinutes`, default/max 1000), and atomically saves candles, REST
observations and cursor. Conflicting stored values fail; missing ranges stay visible.
Bootstrap is never guessed from the latest stored candle. Existing archive gaps
remain recorded. Scheduling and per-run execution budgets stay in B10.

Binance REST, archives/checksums and Coinbase HTTP attempts share configurable
`Throttle:Policies` through PostgreSQL. Separate defaults are `BinanceRest` (cost 2,
1200 weight/minute), `BinanceArchives` and `Coinbase`; all use 250 ms minimum spacing
and one concurrent response. `MinimumInterval`, `MaxConcurrency`, `Windows`,
`RequestCost`, `Scope` and bounded `MaxWait` are configurable per policy. For example,
`Throttle__Policies__BinanceRest__MinimumInterval=00:00:00.500` sets 500 ms pacing.
Retry-After/cooldowns are shared across participating processes and never shortened.
Use the same database/schema, policy settings and scope for workers sharing a quota;
other programs on the same public IP are outside this coordination. Keep host clocks
synchronized. Policy changes require the documented stopped-worker rebind procedure.

Sync exit codes: `0` processed without new gaps, `2` no new completed range, `3`
unresolved intervals, `4` writer-lock timeout, `130` cancelled, `1` failure.
Processing success does not certify complete historical coverage. See
[REST synchronization, configuration, throttle guarantees and recovery](docs/rest-sync.md).

### Metadata audit timestamps (V5)

Run `flyway migrate` and `flyway validate` before using the updated application.
V5 adds database-maintained `created_at`/`updated_at` to selected metadata/workflow
tables: `providers`, `strategy_versions`, `strategy_configurations`, `simulation_runs`
and `import_work`, preserving existing timestamp columns and values where present.

New rows initialize both timestamps; actual non-audit value changes update
`updated_at` using the PostgreSQL clock. Identical upserts and timestamp-only writes
retain both values, and `created_at` cannot be changed through ordinary updates.
Unknown legacy timestamps remain NULL. Candles, snapshots and immutable audit/event
tables retain their current schemas and domain timestamps.

See [database audit timestamp semantics and upgrade tests](docs/database-audit-timestamps.md).

### Read-only historical verification (B08)

After applying Flyway V7, use the verify command to inspect a completed UTC range.
With V10, `status PROVIDER INSTRUMENT INTERVAL_SECONDS [START_UTC END_UTC]`
produces an on-demand quality and synchronization report. See
[market data quality status](docs/market-data-status.md) for the scope, JSON
fields, exit codes and daily timer setup.
Coverage requires documented listing and exception records. V11 extends an existing
documented coverage boundary on committed REST pages and records audited changes.
See [historical verification](docs/historical-verification.md) and
[REST synchronization](docs/rest-sync.md#automatic-extension-of-documented-coverage-v11).

V12 reuses compact monthly verification facts for status reports, with transactional
invalidation on candle changes. Explicit `verify` forces a fresh scan. See
[verification performance and storage](docs/verification-performance.md).

### Explicit historical repair (B09)

Apply Flyway V8 and see [historical repair](docs/historical-repair.md) for bounded CLI usage, conflict policy and recovery.

### Linux scheduling (B10)

See [Linux market data scheduling](docs/linux-market-data.md) for the central
staging and production units, timer configuration, verification and rollback.
