# Market data series persistence

Issue #63 introduces a small PostgreSQL registry and latest-maintenance-state
model using EF Core, while the existing data-intensive market adapters retain
Npgsql. This document describes the persistence foundation. Step 2 adds [CLI registration and onboarding](market-series-onboarding.md). Step 3 adds [scheduled maintenance orchestration](market-series-maintenance.md). The operation adapters, batch CLI and VPS timer cutover are subsequent steps.

## Packages and configuration

The .NET 11 CLI references EF Core and EF Core Relational 11.0.1, the Npgsql EF
Core provider 11.0.0, and the existing Npgsql 11.0.0 package. These versions
restore together without dependency downgrades. The EF packages and Npgsql
are included in the existing Dependabot data-storage group for minor and patch
updates. Review compatibility when making major updates.

`MarketSeriesDbContext` and `IMarketSeriesRegistry` are scoped, using the existing
host singleton `NpgsqlDataSource` configured through `Database__ConnectionString`.
The context maps only the small provider lookup, registry and maintenance metadata
with explicit PostgreSQL table/column names, composite keys, concurrency tokens
and timestamp/JSON types. Registry reads use no tracking. Writes use short EF
transactions and detach rows after use. Scope ownership stays with the host.
Future maintenance workers must use their own scopes and release metadata
transactions before invoking ingestion and verification.

Flyway remains the sole schema migration mechanism. Apply V13 with the same
Flyway procedure as existing migrations. There are no EF migrations, `EnsureCreated`
or automatic schema changes at startup. Existing single-series import, sync, verification and repair commands continue using their existing persistence. The series CLI resolves the registry inside a scoped host operation.

## V13 schema

- `market_data_series`: one row per `(provider_id, instrument, interval_seconds)`.
  The key uses existing provider identities. A fixed `provider_code` of `binance-spot`
  and a composite foreign key to `providers(id, code)` enforce the supported
  provider without hard-coding the numeric ID or allowing inconsistent provider
  labels. The additional provider lookup unique index is small and independent of
  candle count. The interval is restricted to 60 seconds.
- New rows start Pending and disabled. A Ready row holds an accepted verification
  timestamp, assessed cutoff, counts of missing and unresolved anomaly intervals
  and an explicit acknowledgement note for unresolved findings. The registry port
  persists readiness supplied by the Application. The onboarding use case establishes readiness from persisted coverage, verification and cursor state before allowing activation.
- PostgreSQL maintains the registry revision and audit timestamps. Real changes
  advance revision and `updated_at`. No-op writes preserve both. The EF revision
  mapping detects concurrent configuration changes. The accepted historical baseline
  cannot be rewritten or readiness cleared by a routine update.
- `market_series_maintenance`: one row per series and operation, created on first dispatch by the operation scheduler. Stores attempt ID, timing, outcome,
  scope, exit code, bounded error/result metadata and last clean completion. Its
  attempt ID is mapped as a concurrency token to guard subsequent completion writes.
  Maintenance state grows by series and operation rather than by number of candles.

V13 does not register any existing symbols or regenerate historical data. Existing
candle identity indexes, import checkpoints, coverage metadata, sync progress and
simulation snapshots remain the authoritative data. State and audit constraints
use PostgreSQL and the existing V5 metadata timestamp trigger.

See the [implementation plan](architecture/market-data-series-management-plan.md)
and [proposed ADR010](decisions/ADR010-hybrid-persistence-and-centralized-maintenance.md)
for the remaining lifecycle and batch execution work.

## Local verification (2027-01-01)

- Release solution restore/build succeeded with zero warnings and errors.
- Fresh Flyway migrations through V13 and validation succeeded on disposable
  PostgreSQL 19.0, including a populated V12 upgrade and repeated migration.
- Four focused integration tests verified uniqueness, supported provider and
  interval checks, activation constraints, scoped EF Core, audit timestamps,
  optimistic revision protection, maintenance constraints and concurrent
  idempotent registration. Existing market data, import runs, sync progress,
  coverage and audit rows were preserved during upgrade and registration.
- All 411 .NET tests passed with no skips or failures. The disposable PostgreSQL
  container was removed. V13 and the EF assemblies were included in the Release
  build output. Staging and production deployments remain pending.
