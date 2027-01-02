# Historical market data backlog: Binance Spot

Status: B01–B11 implemented; BTCUSDT archive history, REST synchronization, four production timers and series-wide status reporting have been deployed. Centralized multi-series maintenance (#63) is in progress.
Scope: [roadmap milestones 1–8](ROADMAP.md#12-development-roadmap). Preserve the
Coinbase importer, existing PostgreSQL data, simulation configurations and snapshots.
This document is a backlog, not a record of completed work or newly created GitHub issues.
Link issue numbers here when tasks are created and accepted.

## Delivery order

| Order | Task | Milestones | Dependencies |
| --- | --- | --- | --- |
| B01 | Explicit provider and instrument contracts | 1 | None |
| B02 | Import provenance and recovery schema | 1, 4 | B01 |
| B03 | Streaming archive parser and timestamp conversion | 2, 5 | B01 |
| B04 | Archive download, integrity and source identity | 2, 4 | B03 |
| B05 | Bounded bulk writes and atomic checkpoints | 1, 4 | B02, B03 |
| B06 | Resumable monthly/daily import command and overlap protection | 2, 4 | B04, B05 |
| B07 | Incremental REST synchronization | 3, 4 | B06 |
| B08 | Read-only historical verification | 5 | B06 |
| B09 | Explicit repair of persisted gaps and invalid records | 6 | B07, B08 |
| B10 | Linux scheduling and restart recovery | 7 | B07, B08, B09 |
| B11 | Series-wide status and data quality report | 8 | B08, B10 |

B01–B11 establish the existing pipeline. Issue #63 continues the phase gate by
centralizing onboarding, operation scheduling and status across multiple series.
See the [implementation roadmap](IMPLEMENTATION-ROADMAP.md#phase-1--data-infrastructure-p1)
and [series maintenance plan](architecture/market-data-series-management-plan.md).
See [recovery semantics](import-recovery.md). Keep each task reviewable and defer optimization
until a representative baseline is measured on the target VPS.

## B01 — Make provider and instrument identity explicit (implemented)

Remove the Coinbase-only assumption at the relevant use-case boundaries without
introducing a generic provider framework or restructuring projects speculatively.

Acceptance criteria:

- Provider identity travels with import requests, persistence, logs and simulation
  data selection instead of relying on `ImportRequest.Provider` as a global constant.
- Coinbase product IDs such as `BTC-EUR` retain existing validation; Binance symbols
  such as `BTCUSDT` use explicit provider-specific validation. Invalid combinations
  fail before network access. Instrument configuration does not require code changes.
- The existing console command and saved simulation configuration format remain
  compatible, defaulting legacy inputs to Coinbase where necessary.
- Tests prove that providers cannot overwrite or select one another's series, that
  Coinbase and Binance quote currencies are not treated as equivalent, and that
  historical runs/configurations retain their original meaning.

## B02 — Persist source provenance and recovery state (implemented)

Review V1–V3 and add only the migration(s) and Application ports needed by the first
resumable import slice. Do not edit migrations already applied to existing databases.

Acceptance criteria:

- Define the import work identity and committed progress by provider, instrument,
  interval, requested range and source version/content identity, with documented states.
- Record archive origin/checksum and enough provenance to distinguish a changed archive
  from an already processed file at the same URL. Document restart and failure semantics.
- Checkpoint progress is distinct from verified candle coverage: an audited page or
  processed source does not prove that every expected interval exists.
- Migrations preserve existing candles, import audit records and simulations. PostgreSQL
  integration tests cover a fresh schema and upgrades from the existing migrations.

## B03 — Parse archive candles with bounded memory (implemented)

Implement the Binance archive adapter using deterministic local ZIP/CSV fixtures.
Provider transport models and field meanings remain separate from Domain candles.

Implemented by `BinanceArchiveParser` with explicit timestamp units, bounded source
batches, exact decimal parsing, record validation and ZIP length/CRC checks. See
[parser contract and limitations](binance-archive-parser.md). Parser batches retain
B02 source offsets; B05 maps them to persistence time pages and B06 provides replay/resume orchestration.

Acceptance criteria:

- Stream rows in bounded batches; never load complete multi-year history into memory.
- Parse decimal values invariantly without silent precision loss; convert documented
  archive milliseconds/microseconds explicitly to UTC. Fixtures cover the 2025 boundary.
- Preserve the candle opening instant and opening/closing boundary semantics. Validate
  OHLC, nonnegative volume, minute alignment, completed candles, ordering and duplicates;
  valid zero volume remains distinct from missing data.
- Truncated CSV, corrupt ZIP, conflicting duplicates and invalid values produce a
  contextual failure and cannot silently advance successful progress.

## B04 — Download and identify monthly/daily archives (implemented)

Implemented by the monthly/daily planner and `IArchiveDownloader` adapter with
streaming SHA-256 downloads, strict-by-default published checksums, bounded
temporary leases and cancellable retries. See [download contracts and settings](binance-archive-downloads.md).
404 outcomes never establish confirmed lack of trading history; authoritative
listing-history discovery is not part of this adapter. CLI orchestration is supplied by B06.

Acceptance criteria:

- Build monthly and daily source requests from validated configuration and UTC ranges.
  Prefer monthly archives for covered history and daily archives for the recent tail,
  with explicit overlap handling. Start with one configurable instrument and range.
- Verify published checksums before processing; explicitly record unavailable checksum
  metadata under a documented policy. Mismatches and corrupt downloads fail safely.
- Missing archives, unpublished recent archives, transient errors and confirmed lack
  of trading history are distinct outcomes; a 404 alone must not establish complete coverage.
- Retries and downloads are bounded and cancellable. Temporary/cache storage has a
  documented limit/cleanup policy; source changes are detected rather than skipped.
- HTTP adapter tests use fixtures/stubs, including checksum failure, cancellation,
  missing source and retry exhaustion; no live provider dependency is required in CI.

## B05 — Commit bulk data and progress atomically (implemented)

Source-backed pages use binary COPY plus a transaction-local, conflict-checking merge.
Application page assembly retains source offsets and consecutive time boundaries;
recovery reads include the last committed page end. See [bulk persistence and local
measurements](bulk-import-persistence.md) for limits, rollback/replay tests and the
10,000/50,000-candle baseline. B06 supplies the import CLI and source-record replay.

Acceptance criteria:

- Use bounded PostgreSQL bulk batches, for example COPY into staging plus a merge,
  preserving uniqueness of provider/instrument/interval/opening time.
- Commit candles, associated audit/provenance and the progress checkpoint in the same
  transaction. No download or checksum computation holds a database transaction open.
- Repeating an identical batch is idempotent. Define and test the policy for conflicting
  persisted values; initial import must not silently overwrite an unexplained conflict.
  Authorized corrections retain provenance and are handled explicitly by repair.
- Failure/cancellation before commit advances no checkpoint. Interruption after commit
  resumes safely without skipped batches; tests exercise rollback and replay in PostgreSQL.
- Record baseline throughput and peak memory for a documented fixture/batch size.
  Memory and transaction sizes are bounded, not proportional to total history length.

## B06 — Deliver a resumable archive import vertical slice (implemented)

`import-archive SYMBOL [START END]` and explicit Binance provider imports compose
B02–B05 with exact-offset replay, lifecycle cleanup, completed-work reuse and shared
session-affine PostgreSQL writer leases. Both Binance and legacy Coinbase use the
series-lock protocol. See [commands, settings and outcomes](archive-import.md).
Local monthly/daily fixtures and competing-process tests pass. The operator completed
the full BTCUSDT production archive import; multi-series rollout remains pending.

Acceptance criteria:

- An explicit Binance console import selects configurable symbols, one-minute candles
  and an optional UTC range while preserving the legacy Coinbase command.
- A first slice imports one monthly archive end to end. Extend it to daily archives
  and full available history only after that slice passes idempotency/recovery tests.
- Resume from committed progress using B02/B05. Never skip invalid/uncommitted data or
  infer complete coverage from the latest stored timestamp. Report unresolved gaps.
- Prevent overlapping import/sync/repair writers for the same market series using a
  shared bounded locking policy. Process exit releases the lock; independent series
  may proceed within configured resource limits.
- Automated tests cover restart in a partial archive, monthly/daily overlap, no new
  data, changed source identity, a competing writer and graceful cancellation.

## B07 — Synchronize the completed REST tail (implemented, issue #36)

`sync SYMBOL [BOOTSTRAP_START_UTC]` uses an explicit initial baseline, persisted
cursor, bounded overlap, captured completed-minute cutoff and fixed REST time pages.
V6 stores mutable REST observations separately from immutable archive provenance;
COPY merge, page audit and optimistic cursor commit atomically on the writer session.
Existing gaps remain visible and conflicting values require explicit repair.

The Application throttle port coordinates typed per-provider/service/scope policies
through existing PostgreSQL infrastructure across participating processes. Minimum
spacing, response-lifetime concurrency, weighted windows and shared provider feedback
apply to Binance REST, archives/checksums and Coinbase attempts/retries. Separate
service budgets, bounded cancellable waits and stopped-worker policy updates are
documented in [REST sync and throttle operations](rest-sync.md). Scheduler and
per-invocation execution budgets remain B10. See STATUS for executed verification.

Acceptance criteria:

- Add `sync` for the configured Binance series, starting from committed progress with
  an explicitly defined overlap/reconciliation window and exclusive upper boundary.
- Use explicit REST timestamp units, UTC minute boundaries and completed candles.
  Tests cover pagination limits, inclusive provider boundaries and duplicate overlap.
- Catch up after extended downtime with bounded batches and the same atomic recovery
  and locking rules as imports. Synchronization must not conceal older historical gaps.
- Respect provider rate limits and retry instructions using bounded, cancellable
  waits. Stubbed tests cover empty pages, throttling, transient failures and recovery.
- Share configurable proactive throttling across provider adapters and instruments:
  minimum interval, concurrent responses, weighted windows, explicit request costs,
  normalized usage feedback and durable Retry-After/cooldowns. Shared quota scopes
  coordinate across processes, separately from market writer locks.

## B08 — Verify persisted historical data without modifying it (implemented)

Acceptance criteria:

- Add `verify` for a provider/series/UTC range. Detect missing intervals, invalid values,
  boundary errors and conflicting provenance; report database uniqueness enforcement
  separately from duplicate rows found in source material.
- Define the expected trading coverage using recorded listing/delisting bounds and
  documented exceptional periods. Do not count pre-listing dates as missing or assume
  absent data proves an exchange outage. Unknown coverage is reported as unknown.
- Persist or emit reproducible findings with verification time/range and provenance,
  bounded queries, useful exit codes and explicit unresolved findings. No fabricated candles.
- Tests cover partial first/last ranges, zero-volume candles, gaps, unavailable coverage
  metadata and a clean series. Verification does not mutate candle values/checkpoints.

See [historical verification](historical-verification.md) for command behavior, coverage metadata and limitations.

## B09 — Repair explicit findings (implemented)

Acceptance criteria:

- Add `repair` consuming verified findings or an explicit bounded series/range, using
  the same provider identity and excluding forming candles.
- Fill recoverable gaps through REST and correct invalid data only under the documented
  conflict policy, retaining source and before/after provenance for replacements.
- Re-verify repaired ranges, distinguish repaired and still-unresolved findings, and
  keep data/progress consistent across retries, overlap and cancellation.
- Existing simulation snapshots remain unchanged. Deterministic tests cover repeated
  repair, conflicting replacements, unavailable provider data and interrupted writes.

See [historical repair](historical-repair.md) for the CLI and conflict policy.

## B10 — Schedule the pipeline on Linux (implemented for BTCUSDT)

Staging and production units are in `deploy/systemd/staging` and
`deploy/systemd/production`. Shared scripts remain in `deploy/systemd`.
Named environment-specific units are deployed and the operator confirmed all four
production timers enabled for BTCUSDT. Continue observing daily runs; centralized
multi-series units and rollback tooling are implemented under #63, pending live cutover. See [Linux scheduling](linux-market-data.md).

Acceptance criteria:

- Provide reviewable systemd service/timer configuration (or one documented cron
  alternative) for five-minute sync and daily verification/repair using external settings.
- Run under an unprivileged account with deliberately scoped write access, resource
  limits, structured logs and the B06 overlap policy. No runtime secrets in source control.
- Demonstrate restart recovery and catching up after downtime on a bounded test series;
  failed verification/repair remains visible rather than being marked successful.
- Document deployment/migrations, timer enablement, health inspection, failure handling
  and rollback on the VPS. Existing Jenkins web deployment is not evidence these jobs ran.

## B11 — Report series-wide quality and progress (implemented)

The status command and daily reporting timers are deployed. The operator confirmed
production status output and later V12 incremental verification. See
[market data quality status](market-data-status.md) and [STATUS.md](STATUS.md).

Acceptance criteria:

- Add console `status` and a daily report with provider/instrument/interval, earliest
  candle, latest completed candle, expected/actual/missing/invalid counts, completeness,
  last successful sync and unresolved gaps. Include report time and verification scope.
- Distinguish stale findings, unknown expected coverage, failed sync and valid empty
  ranges. An unknown denominator must not produce an invented completeness percentage.
- Queries are bounded and report output is reproducible for a fixed dataset and clock.
  Tests reconcile report counts against imported, verified and repaired fixtures.
- Add the daily report to the B10 schedule and document how to inspect unattended results.

## Completion gates and deferred work

The first acceptance gate is a single-series, bounded archive import that survives
interruption and replay while preserving Coinbase behavior. The phase gate is a
documented unattended import/sync/verify/repair/status workflow across the configured
series, with measured resource use and no falsely claimed complete coverage.

Later work, including aggregation, WebSockets, trade-ledger/tax reporting, library
evaluations and predictive modeling, is tracked once in the
[deferred development backlog by milestone](ROADMAP.md#deferred-development-backlog-by-milestone).
Update [STATUS.md](STATUS.md)
after each completed task with actual verification and the next dependency-ready item.

## Provider references

- [Binance public-data specification](https://github.com/binance/binance-public-data):
  archive layout, candle columns, checksum files, timestamp units and archive revisions.
- [Binance Spot REST documentation](https://github.com/binance/binance-spot-api-docs/blob/master/rest-api.md):
  kline boundaries, pagination, timestamp units and rate limits; verify current behavior
  when implementing the adapter rather than assuming it matches archive formatting.
