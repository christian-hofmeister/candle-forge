# Resumable Binance Spot archive import (B06)

B06 composes the B02–B05 components into a bounded console import. It supports one
configurable instrument per invocation, one-minute Spot candles, monthly historical
archives and a daily tail. Existing Coinbase command syntax and data contracts remain
compatible. REST synchronization, persisted-history verification, repair and scheduling
remain B07–B10. V1–V4 are unchanged; apply the existing Flyway migrations before use.

## Commands

Set `Database__ConnectionString` outside source control, then run from the repository:

```sh
dotnet run --project src/CandleForge -- import-archive BTCUSDT 2025-01-01T00:00:00Z 2025-02-01T00:00:00Z
```

The provider-specific form is also supported:

```sh
dotnet run --project src/CandleForge -- import BTCUSDT 60 2025-01-01T00:00:00Z 2025-02-01T00:00:00Z --provider binance-spot
```

Both forms use UTC `[start, end)` boundaries. Explicit timestamps require a trailing
`Z`; symbols follow the existing case-sensitive Binance contract, e.g. `ETHUSDT`.
Binance intervals other than 60 seconds fail before host startup. Coinbase retains
its supported intervals and optional/default `coinbase-advanced` selection.

```sh
dotnet run --project src/CandleForge -- import-archive ETHUSDT
```

Without explicit boundaries, the default is the previous complete **UTC calendar
month**, not full available history. Capture the clock once: start is the previous
month's first day, end is the current month's first day. Optional configuration can
override either boundary. The completed-minute cutoff and B04 planning time are
captured consistently for the invocation. Requests containing forming/future minutes
fail before lock acquisition or downloads.

## Configuration and resource limits

The console host binds and validates these settings at startup:

| Setting | Default | Meaning |
| --- | --- | --- |
| `ArchiveImport:StartUtc` | Unset | Override the default start with an aligned UTC instant |
| `ArchiveImport:EndUtc` | Unset | Override the default end with an aligned UTC instant |
| `ArchiveImport:MaxArchives` | 64 | Maximum sources per invocation; allowed 1–4,096 |
| `ArchiveImport:ParserBatchSize` | Unset | Automatically use the smaller B05 page/input limit; explicit values must fit both |
| `MarketWriterLock:AcquireTimeout` | `00:00:30` | Bound connection acquisition and lock wait; positive, at most five minutes |
| `MarketWriterLock:PollInterval` | `00:00:00.200` | Positive, no greater than acquisition timeout |

Environment variables use double underscores, for example:

```dotenv
ArchiveImport__MaxArchives=32
ArchiveImport__ParserBatchSize=1000
MarketWriterLock__AcquireTimeout=00:00:15
MarketWriterLock__PollInterval=00:00:00.200
```

B04 download/time/storage options and B05 input/page limits still apply. The plan is
materialized only up to the configured source limit plus one; oversized ranges fail
before download or database writes. Archives are processed sequentially with one
artifact and one writer session owned by each invocation. The shared B04 storage
budget and Npgsql pool limits bound resources when independent invocations run in
one process. Separate processes require their own storage/budget provisioning.

Do not begin an unbounded full-history ingestion before verifying a small range and
measuring the deployment. Split larger ranges deliberately within `MaxArchives`.

## Workflow, overlap and source changes

V10 records recoverable timing anomalies atomically with source checkpoints and
automatically attempts bounded REST repair after each completed archive. See
[archive anomaly recovery](archive-anomaly-recovery.md) for audit tables, retry
semantics and operational queries.

1. Validate/resolve the selected range and bounded monthly/daily plan.
2. Acquire the provider/instrument/interval writer lease.
3. Download a fresh artifact and apply B04's checksum policy.
4. Register or reload work using its selected range and immutable source identity.
5. Skip Completed work for that exact identity, retaining its audited gap count.
6. Start/reclaim Pending, Running, Failed or Cancelled work using its current revision.
7. Replay/parse the source and feed B05 pages to the lease-bound recovery store.
8. Complete only after validated source exhaustion and an atomic final-page commit.

The B04 planner chooses disjoint selected ranges; it does not fetch daily files for
a month already selected as a monthly source. If a later run selects a monthly file
over data previously imported from daily files, B05 accepts identical existing values
and attaches the new source audit. Different ranges or sources have distinct work
identities. Conflicting stored values abort the page and require explicit repair.

Every retry downloads fresh bytes before deciding work is unchanged. Changed bytes at
the same URL create a new source/work item and never reuse an old offset. This is not
an ETag/cache optimization, and B04's immutable checksum-availability policy still
applies. Missing/unpublished files remain unresolved and do not create acknowledged
work. Failure on a later archive leaves earlier committed sources inspectable and
idempotently reusable on the next invocation.

## Resume, cancellation and uncertain commits

Reload source offset, `NextPageStart`, revision and audit counts under the writer
lease. The parser reopens the same immutable ZIP and validates the prefix again,
including ordering and duplicate comparison. It counts every data record, including
filtered/duplicate records, before beginning output at exactly `NextSourceRow`.
Headers do not count. It therefore supports changed parser batch sizes and offsets
inside what would now be a batch. Resume beyond validated EOF fails explicitly.
This is bounded-memory replay, not random seeking inside compressed data.

The parser still checks full entry length/CRC before final completion. Cancellation
propagates through lock waits, downloads, parsing and writes. On interruption the
orchestrator reloads current state with a fresh five-second cleanup budget before
recording Cancelled or Failed. It never uses an assumed pre-error revision or changes
already Completed work back to Failed. Cleanup errors leave Running work reclaimable
on the next invocation and are reported by type without connection details.

A lost commit acknowledgement does not imply rollback. A successful final commit can
leave Completed work even when the caller receives an error; retry verifies identity
and skips that work without duplicating audit pages. Previously committed non-final
pages remain safe resume points. Processing progress is not verified coverage.

## Shared writer protocol and connection loss

`IMarketWriterLock` returns an `IMarketWriterLease` exposing candle/recovery stores
bound to the physical PostgreSQL session owning a session-level advisory lock.
Its stable key includes provider, instrument and interval, but not requested range,
run ID or source: competing writers for overlapping or disjoint ranges of the same
series serialize. Independent series have different keys. A rare key collision can
only serialize unrelated series, not allow two owners of the same series.

Both Binance archive imports and the existing Coinbase importer use this protocol.
Future sync/repair use cases must use the same lease-bound stores. Low-level adapters
remain available to isolated tests/benchmarks; arbitrary nonparticipating SQL is not
prevented by an advisory lock.

The session is idle outside short database operations; no transaction spans HTTP,
checksum calculation or parser waits. Holding and writing through the same session
is essential: a separate lock connection plus unrelated write connections would
allow a stale writer to commit after losing ownership. Lease-bound stores never
reopen a broken/disposed connection and reject writes for a different series.

Normal disposal explicitly unlocks before returning a connection to the pool. Failed
or uncertain acquisition/release evicts the physical session instead of returning a
possibly locked connection. Process termination/connection closure releases the
server-side session lock; in-flight transactions on a lost backend cannot continue
on a replacement connection. Connection loss during idle HTTP work may be detected
only at the next database operation, but cannot lead to unprotected database writes.

Npgsql 11 removed multiplexing and rejects its former connection-string options
at data source initialization. Remove `Multiplexing` and
`Write Coalescing Buffer Threshold Bytes` from older configuration. Use a direct PostgreSQL connection
or session-affine pooling; external transaction-mode poolers such as PgBouncer in
transaction mode are unsupported. Idle-session/server timeout settings must account
for a potentially long import. Acquisition uses a bounded cancellable poll, not a
long-lived database transaction. See the official
[PostgreSQL advisory-lock documentation](https://www.postgresql.org/docs/current/explicit-locking.html#ADVISORY-LOCKS).

## CLI outcomes

These codes describe the Binance archive path; existing Coinbase success/gap
semantics are unchanged:

| Exit code | Meaning |
| --- | --- |
| 0 | All selected sources processed/skipped with no audited gaps or unresolved availability |
| 1 | Argument/configuration, integrity, persistence or ownership-loss failure |
| 3 | Missing/unpublished archives or audited missing intervals remain |
| 4 | Bounded writer-lock acquisition timed out; retry later |
| 130 | User/host cancellation; committed work remains resumable |

The summary distinguishes processed/unchanged sources, missing/unpublished sources,
candles committed during this invocation and audited missing intervals. Committed
candle counts include source associations with identical existing rows, not just new
physical inserts. `NoNewData` means every available selected work item was already
Completed with no unresolved availability; retained audited gaps can still yield 3.
Even exit 0 does not certify complete/valid historical market coverage; B08 is pending.

Structured progress includes provider, instrument, interval, selected range, work/run
ID, canonical source URL, content hash, source offset, time boundary and revision.
Neither connection strings nor full provider/database exceptions are printed.

## Verification

```sh
dotnet test CandleForge.slnx --configuration Release --filter FullyQualifiedName~ArchiveImportTests
```

The complete PostgreSQL suite uses the existing Jenkins disposable database stage or
README test environment. End-to-end tests use canonical Binance URLs with HTTP stubs,
local checksummed ZIPs and PostgreSQL. They cover monthly import, interrupted replay
with different batch sizes and duplicate context, no-new-data, daily/monthly overlap,
changed sources, retained gaps, later-archive failure and lost final acknowledgement.

`CandleForge.TestWorker` is a development-only process fixture copied beside the test
assembly. It verifies competing-process exclusion, cancellation/timeout, independent
series and release after normal exit or process kill. Other tests terminate a backend
and prove the stale lease cannot reopen/write after replacement ownership. CLI help
and invalid-argument tests run child processes without provider/database access.
CI never requires a live Binance service. Live smoke tests and full-history imports
have not been performed as part of this implementation.
