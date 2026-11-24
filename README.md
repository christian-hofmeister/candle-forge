# Candle Forge

Candle Forge imports historical cryptocurrency candles from Coinbase into PostgreSQL.
This is a learning project. Strategy simulations, decision records, result analysis and
an admin web interface are future work.

## Stack and structure

- .NET 11 (stable), pinned by `global.json`; install the .NET 11 SDK to develop.
- PostgreSQL; PostgreSQL 19 is the current stable release as of November 2026.
- Npgsql for parameterized SQL; Flyway CLI for versioned SQL migrations.
- Built-in hosting, configuration, dependency injection and structured logging.
- No Azure services or Coinbase credentials are required.

One executable project keeps the initial structure small. `Domain` owns candle validation;
`Application` owns the import and source/store ports; `Infrastructure` contains HTTP and
PostgreSQL adapters. `Program.cs` is the composition root. Future entry points should
invoke the application use case.

## Setup and first import

Install the .NET 11 SDK, PostgreSQL and the [Flyway CLI](https://documentation.red-gate.com/flyway/reference/usage/command-line)
(Community commands are sufficient). Add Flyway to `PATH` on Windows/Linux and in Jenkins.
Create a dedicated database and role with permission
to create tables in its application schema. Keep credentials outside source control.
If Docker is already available, a local development database can also be started with:

```bash
export POSTGRES_PASSWORD='choose-a-local-development-password'
docker run --name candle-forge-postgres -d \
  -e POSTGRES_PASSWORD -e POSTGRES_USER=candleforge -e POSTGRES_DB=candleforge \
  -p 127.0.0.1:5432:5432 -v candle-forge-postgres:/var/lib/postgresql postgres:19
export Database__ConnectionString="Host=localhost;Database=candleforge;Username=candleforge;Password=$POSTGRES_PASSWORD"
```

PowerShell configuration for an existing database:

```powershell
$env:Database__ConnectionString = 'Host=localhost;Database=candleforge;Username=candleforge;Password=your-local-password'
$env:FLYWAY_URL = 'jdbc:postgresql://localhost:5432/candleforge'
$env:FLYWAY_USER = 'candleforge'
$env:FLYWAY_PASSWORD = 'your-local-password'
```

On Linux, configure the same database for Flyway using environment variables:

```bash
export FLYWAY_URL='jdbc:postgresql://localhost:5432/candleforge'
export FLYWAY_USER='candleforge'
export FLYWAY_PASSWORD="$POSTGRES_PASSWORD"
```

Flyway uses a JDBC URL plus separate credentials; the application uses an Npgsql connection
string. Both must point to the same database and schema. Credentials belong in local
environment variables or Jenkins credentials, never in committed configuration.

Then, from the repository root:

```bash
dotnet build CandleForge.slnx
flyway info
flyway migrate
flyway validate
dotnet run --project src/CandleForge -- import BTC-EUR 3600 2025-01-01T00:00:00Z 2025-02-01T00:00:00Z
```

Flyway reads `flyway.conf` and `database/migrations/V1__Initial.sql`. It records versions
and checksums in `flyway_schema_history`. Add future changes as `V2__Description.sql`, etc.;
never edit an applied migration. Naming validation is enabled, `clean` is disabled and
automatic baselining is disabled. Run `flyway migrate` before each deployment/import after
schema changes. The application no longer accepts the `migrate` command or changes schemas.

`--help` works without a database. Application exit codes: 0 success,
1 failure, 130 cancellation. Ctrl+C cancels supported HTTP/database operations.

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
- Candle identity is `(provider, instrument, interval_seconds, open_time)`, enforced by
  the primary key. Reimports upsert values to pick up provider corrections.
- Each page's candles and audit record commit in one transaction. On interruption, rerun
  the **same command**. It safely replays the range, including gaps, instead of skipping
  ahead based on an assumed complete checkpoint. Automatic checkpoint seeking is not yet
  implemented. Each execution has a new run ID; audits are retained across reimports.

Inspect imported data and actual storage:

```sql
SELECT provider, instrument, interval_seconds, count(*), min(open_time), max(open_time)
FROM candles GROUP BY provider, instrument, interval_seconds;

SELECT run_id, start_time, end_time, candle_count, missing_intervals
FROM import_pages ORDER BY imported_at DESC LIMIT 20;

SELECT pg_size_pretty(pg_database_size(current_database()));
SELECT pg_size_pretty(pg_total_relation_size('candles'));
```

## Verification

```bash
dotnet test CandleForge.slnx
```

Unit tests do not call live Coinbase APIs. They cover boundaries, pagination, missing
intervals, ordering, duplicates, unfinished candles, replay after failure, decimal parsing
and HTTP request mapping. The PostgreSQL integration test is skipped unless configured:

```bash
export CANDLE_FORGE_TEST_DATABASE='Host=localhost;Database=candleforge_test;Username=candleforge;Password=your-local-password'
export FLYWAY_URL='jdbc:postgresql://localhost:5432/candleforge_test'
export FLYWAY_USER='candleforge'
export FLYWAY_PASSWORD='your-local-password'
dotnet test CandleForge.slnx
```

Use a dedicated disposable test database. The test creates and drops an isolated schema
and invokes the real Flyway CLI twice to check migration replay and schema history, then
checks candle uniqueness and rollback when a page audit insert fails. Flyway must be on
`PATH`; both connection settings must address the same test database. The test overrides
Flyway's default schema to its isolated schema. Without both database settings it is skipped.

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

## VPS deployment and storage

The intended host is the existing Ubuntu x64 VPS, with no Azure dependency. Start with
one PostgreSQL instance and an on-demand console importer. A native deployment with
`systemd` timers can avoid an additional container runtime on the VPS.

Publish on a development machine or CI runner, then copy the output to a versioned release
directory on the VPS:

```bash
dotnet publish src/CandleForge -c Release -r linux-x64 --self-contained true -o publish
```

Run the published `CandleForge` executable with the arguments above. Supply the connection
string through a protected environment file or service configuration. Use an unprivileged
application account, keep PostgreSQL bound to localhost, and verify native Linux runtime
prerequisites before execution. This repository does not deploy to or change the VPS.

Published output includes `flyway.conf` and `database/migrations`. Install the Flyway CLI
on the deployment host (or Jenkins agent), configure its database credentials, and run
`flyway migrate` from the release directory before starting the application. In Jenkins,
stop the deployment if migration or validation fails. Flyway is a deployment dependency;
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
