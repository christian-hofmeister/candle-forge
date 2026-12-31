# Bounded bulk persistence and atomic progress (B05)

B05 adds `SourcePageAssembler`, `PersistArchivePages` and binary PostgreSQL COPY for
source-backed imports. No migration is required: V1–V4 and the legacy Coinbase
upsert behavior remain unchanged. [B06](archive-import.md) supplies the archive CLI,
download orchestration, exact-offset replay and shared writer locking.

## Limits and page assembly

The console host binds `ArchivePersistence` options and validates them at startup:

| Setting | Default | Allowed values |
| --- | --- | --- |
| `MaxCandlesPerPage` | 1,000 | 1–100,000 |
| `MaxSourceBatchRecords` | 1,000 | 1–100,000 |

For example, `ArchivePersistence__MaxCandlesPerPage=2000` changes the maximum COPY
payload. Configure the B03 parser's `batchSize` at or below **both** limits. Oversized
input batches fail rather than being split: B03 exposes source offsets per batch,
not the source position of every candle. The persistence adapter also rejects an
oversized page before opening a database connection.

The assembler validates consecutive source offsets, ordering, uniqueness, UTC minute
alignment and the remaining requested range. It combines complete parser batches
until the next nonempty batch would exceed the candle limit. That next batch's first
candle is the previous page's exclusive time boundary; its source start is the
previous page's exclusive source offset. This accounts for gaps without assigning a
candle to the wrong page or advancing past an uncommitted record.

Fully filtered batches and deduplicated records still advance the pending source
offset. They do not consume candle-buffer space or produce artificial zero-duration
pages. Empty prefixes/tails may span many batches; only scalar offsets are retained.
Consequently, a page's source-row difference may exceed `MaxSourceBatchRecords`:
that option bounds each parser input, while the actual transaction payload is bounded
by `MaxCandlesPerPage`. Filtered records are not copied as database rows.

At most a bounded pending page, current parser batch and emitted page are retained
by the pipeline. Consumers must also process output incrementally. A time gap costs
a scalar missing-interval count, not allocated placeholder candles. Page ranges must
fit the existing `integer` missing-count field; larger ranges fail explicitly.

Only an explicit final parser batch followed by successful iterator exhaustion
permits a final persistence page. A late producer error, extra batch after final,
missing final marker or cancellation cannot finalize the work item. Non-final pages
already committed before a later parser failure remain acknowledged progress, not
verified source completion or historical coverage.

## Transaction and conflict policy

`IImportRecoveryStore.CommitPageAsync` remains the only checkpoint-advancing port.
It locks/checks the work revision, validates the source and time boundaries, then:

1. Creates a connection-local temporary staging table with `ON COMMIT DROP`.
2. Uses Npgsql binary COPY with explicit `timestamptz`/`numeric` types for the page.
3. Merges staged rows in timestamp order using the existing unique candle identity.
4. Inserts the source page audit and advances offset/revision, optionally completing work.
5. Commits once; rollback removes all page effects and its staging table.

Empty pages skip COPY but retain their audit/checkpoint transaction. Temporary tables
belong to individual PostgreSQL sessions; concurrent transactions do not share staging
rows. No permanent staging schema or speculative generic repository is introduced.

Identical existing values are accepted and can receive another source audit. The
upsert checks all OHLC/volume values while holding the conflicting row lock; it does
not rely on a separate preflight SELECT vulnerable to a concurrent insert. An affected
row count smaller than the staged count signals a conflict and aborts the whole page,
including any other new candle rows. Authorized corrections remain explicit B09 work.

Only source-backed writes use COPY. Legacy Coinbase writes retain their existing
overwrite/idempotency behavior, and cannot bypass source-backed revision checks.

`PersistArchivePages` awaits parser output before calling the store and awaits each
commit before requesting more input. No download, checksum computation or wait for
another parser batch occurs inside an open database transaction.

## Source binding and recovery

Pass the actual B04 artifact's `ImportSource` to `PersistArchivePages.ExecuteAsync`.
It must equal the stored work's immutable source revision and checksum policy; changed
URL/content/checksum metadata cannot reuse that checkpoint.

`ImportWork.LastPageEnd` is read from existing page audits in the same statement as
state, source offset and revision. `NextPageStart` is that end or the requested start
when no page has been committed. No additional checkpoint column is required.

If an acknowledgement is lost after commit, reload `GetAsync`. Continue with both
`NextSourceRow` and `NextPageStart`, using the new revision. Replaying a page with the
old revision is rejected, so it cannot create duplicate audits. A client error during
commit can have an uncertain outcome: never infer rollback merely from the exception.

The assembler expects its input to begin at the reloaded source offset. B06 reopens
the same immutable source, replays committed records while preserving validation
and duplicate context, and emits batches beginning exactly at that offset. It also
requests completed time ranges and provides an explicit completion cutoff. A new
source never inherits an older source's offsets. B06 lease-bound stores execute on
the session owning the shared series lock; low-level benchmark/test adapters remain
available for isolated development databases.

## Verification

```sh
dotnet test CandleForge.slnx --configuration Release --filter FullyQualifiedName~SourcePageAssemblerTests
```

Use the existing Jenkins disposable PostgreSQL stage for the complete database suite,
or the README test environment (`CANDLE_FORGE_TEST_DATABASE` plus `FLYWAY_*`). Added
integration tests cover multi-page precision/idempotency, conflicts, rollback after
COPY/audit writes, cancellation during a database audit trigger, lost acknowledgement,
source mismatch, absence of open transactions during parser waits, page limits and
independent staging. Existing schema-upgrade tests remain part of the full suite.

## Repeatable throughput/memory fixture

The development-only `tools/CandleForge.Benchmarks` executable generates ascending
one-minute candles one batch at a time; it does not allocate the complete fixture.
It requires a disposable database name ending in `_benchmark`, the existing Flyway
CLI and `CANDLE_FORGE_BENCHMARK_DATABASE` containing its Npgsql connection string.
Each invocation applies migrations to a fresh GUID-named schema and drops that schema
in `finally`. Never use production credentials or a production database for measurement.

After setting that environment variable, build and run from the repository root:

```sh
dotnet build CandleForge.slnx --configuration Release
dotnet run --project tools/CandleForge.Benchmarks --configuration Release --no-build -- legacy 10000 1000
dotnet run --project tools/CandleForge.Benchmarks --configuration Release --no-build -- bulk 10000 1000
dotnet run --project tools/CandleForge.Benchmarks --configuration Release --no-build -- legacy 50000 1000
dotnet run --project tools/CandleForge.Benchmarks --configuration Release --no-build -- bulk 50000 1000
```

Each process prints JSON with count, batch size, elapsed seconds, candles/second,
peak .NET process working set, runtime, PostgreSQL version and OS. Timing includes
incremental fixture generation and page persistence, but excludes Flyway/schema
setup and cleanup. Peak working set includes runtime/JIT/GC and database-client
overhead; it excludes the PostgreSQL server and Flyway child process. Runs use fresh
processes, but shared OS/database caches are not forcibly cleared.

`legacy` measures the retained per-candle `PostgresCandleStore` path, including page
audits. `bulk` measures source-backed page assembly/COPY/merge/audit/checkpoint
transactions. These workloads have different bookkeeping costs; the legacy mode
does not update recovery state. The comparison is a local baseline, not a controlled
claim of production throughput or a CI timing threshold. No live Binance or full-history
ingestion is involved. Buffer limits and deterministic tests establish the memory
bound; process working-set measurements also vary with GC/runtime allocation thresholds.

### Local baseline, 2026-12-29

Single sequential runs in the order shown, Release build, .NET 11.0.0 / SDK
11.0.100, PostgreSQL 19.0 (`postgres:19.0`, Debian image), batch size 1,000.
Host: Windows 10.0.26300, Intel Core i7-12700H (14 cores / 20 logical processors),
31.68 GiB reported host RAM. Docker Desktop Linux engine 29.10.2 exposed 20 CPUs
and 15.46 GiB RAM. Database defaults and disposable local storage were used; this
was not measured on the 4-vCPU/8-GB VPS.

| Candles | Path | Elapsed seconds | Candles/second | Peak .NET working set MiB |
| ---: | --- | ---: | ---: | ---: |
| 10,000 | Legacy per-candle | 6.336 | 1,578 | 64.41 |
| 10,000 | Source-backed bulk | 0.278 | 35,952 | 50.46 |
| 50,000 | Legacy per-candle | 30.054 | 1,664 | 62.99 |
| 50,000 | Source-backed bulk | 1.255 | 39,826 | 61.16 |

Both fixture sizes retained the same 1,000-candle page/input limit. The fivefold
larger fixture did not require a history-sized buffer; bulk process peak rose from
50.46 to 61.16 MiB, including runtime/GC overhead. These individual measurements
are observational, have no statistical confidence interval and set no CI threshold.
All fixture candle counts were verified before schemas/container storage were removed.
