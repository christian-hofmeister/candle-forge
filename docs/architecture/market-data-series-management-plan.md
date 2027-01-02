# Issue #63 – Market data series registry and scheduled maintenance plan

**Status** | In progress (steps 1–4 and step 5 tooling locally verified; live rollout pending)<br>
**Scope** | [Issue #63](https://github.com/christian-hofmeister/candle-forge/issues/63), historical market data milestones 4–8  
**Current baseline** | Flyway V12, .NET 11, Npgsql 11, Binance Spot one-minute data, independent staging and production databases

V13, the EF Core metadata foundation and the series CLI/onboarding lifecycle are implemented. The scheduled batch commands, timer units and remaining orchestration transitions describe proposed contracts.
The existing CLI, schema and deployed timers remain operational until delivery.
See [ADR010 (proposed)](../decisions/ADR010-hybrid-persistence-and-centralized-maintenance.md).

## 1. Target architecture

```mermaid
flowchart TB
    Admin[Operator / series CLI] --> Registry[Series registration and onboarding use cases]
    Timer[Four systemd timers per environment] --> Runner[Scheduled maintenance orchestration]
    Registry --> RegistryPort[Registry and readiness ports]
    Runner --> RegistryPort
    Runner --> StatePort[Maintenance state and operation lease ports]
    RegistryPort --> EF[Scoped EF Core registry / state adapters]
    StatePort --> EF
    StatePort --> Lock[Npgsql operation advisory lease]
    Registry --> Existing[Existing import, sync and verification use cases]
    Runner --> Existing
    Existing --> Sql[Npgsql data-intensive adapters]
    EF --> DB[(Environment PostgreSQL database)]
    Sql --> DB
    Lock --> DB
    Sql --> Provider[Binance Spot archives and REST]
```

Keep the current project structure and hexagonal dependency direction. The CLI
composition root registers the new Application ports and Infrastructure adapters.
Application orchestration accepts plain request/result contracts. Domain and
Application types have no EF Core dependency.

Use EF Core for small administrative and scheduler metadata queries. Retain the
existing direct Npgsql implementations and session-bound connections for bulk
imports, COPY, repair, cursor advancement, throttling, verification and status.
The same `NpgsqlDataSource` and `Database__ConnectionString` can supply both
persistence paths, subject to verified EF provider compatibility. Flyway owns
all schema changes, including the registry and operational metadata.

### Proposed code boundaries

| Location | Responsibility |
| --- | --- |
| `Application/Contracts` | Series identity, registration, enablement, readiness, maintenance result and outcome types |
| `Application/Ports` | Registry operations, onboarding readiness, maintenance progress and operation lease |
| `Application/UseCases` | Register/configure/enable/disable, onboarding, orchestration, scheduled window repair |
| `Infrastructure/Adapters/PostgreSql` | EF Core registry/context/mappings, bounded metadata operations, separate operation lease implementation |
| `Program.cs` / host composition | CLI parsing, scope creation, options, output, exit-code mapping, cancellation |
| `deploy/systemd` | Four non-templated services and timers per environment |

Use specific ports and cohesive use cases. Keep service scope creation in the
host/infrastructure boundary. Reuse existing domain validation and policies.

## 2. Schema (V13)

### `market_data_series`

One row per `(provider_id, instrument, interval_seconds)`, which is the composite
primary key. Use the existing `providers` foreign key. Register Binance Spot
only, enforce interval 60, and use the existing `ImportRequest` symbol and UTC
alignment rules. The migration can enforce interval and symbol shape locally.
Because provider code lives in another table, enforce the supported provider
in the registry application contract and at the database boundary. V13 uses a fixed provider_code and a composite FK to providers(id, code), with a small provider lookup unique index. Format validation is sufficient for registration;
provider availability and listing evidence are established during onboarding.

| Field | Purpose |
| --- | --- |
| `provider_id`, `instrument`, `interval_seconds` | Stable, provider-specific key |
| `requested_start` | Explicit historical baseline, aligned UTC minute |
| `onboarding_state` | `Pending` or `Ready` |
| `enabled` | Overall activation, defaults false, requires Ready |
| `sync_enabled`, `verify_enabled`, `repair_enabled`, `status_enabled` | Independent operation switches, default true |
| `onboarding_verified_at`, `onboarding_verified_until` | Last accepted readiness check and its exclusive cutoff |
| `onboarding_missing_intervals`, `onboarding_unresolved_anomaly_intervals`, `onboarding_note` | Observed gap/anomaly counts and explicit acceptance note where allowed |
| `revision` | Optimistic concurrency token for configuration and activation changes |
| `created_at`, `updated_at` | Database-owned audit timestamps using V5 trigger semantics |

Use check constraints for valid states, required readiness fields, nonnegative
counts/revision, enabled implies Ready, and UTC-aligned baseline and cutoff.
Represent an onboarding note only when needed and limit its length. Coverage
listing dates, documented-until boundary, evidence and exceptions remain in the
existing coverage tables. The requested start describes the managed local range
and may be later than the actual listing date. Keep coverage metadata separate
from the local investment in historical data.

Registration is explicit. V13 must not automatically activate BTCUSDT or infer
metadata from stored candles. Do not copy or rewrite candle rows, checkpoints,
coverage, coverage audit, repair history or simulation snapshots. Use a short
transaction for the provider lookup/upsert and registry row. Repeated identical
registration is idempotent and changed settings require explicit configuration.
Use revision-checked writes to prevent silent loss of concurrent admin edits.
Re-use the V5 audit trigger and make no-op updates preserve `updated_at` and revision.

### `market_series_maintenance`

One lightweight row per series and operation (`Sync`, `Verify`, `Repair`,
`Status`), keyed by the registry composite key plus operation. The FK references
`market_data_series`. Persist at least:

- Last attempt ID, last attempt start, finish, outcome and original child exit code.
- Last successful completion, scope start/end where applicable, bounded error code
  and a compact result summary (counts and progress, without raw report payloads).
- A revision or attempt ID condition for completion updates, so an older invocation
  cannot overwrite a more recent attempt.

Outcomes include `Running`, `Succeeded`, `NoWork`, `Unresolved`, `Failed`,
`Deferred`, `Cancelled` and `Interrupted`. Allow null attempt data for never-run
operations or lazily create a row at first attempt. Add appropriate state/time
checks. Keep last attempted time distinct from last successful time. Treat `NoWork` as clean completion for maintenance freshness while retaining the explicit outcome.

This table retains the latest outcome and scheduling position, so its growth is
O(number of registered series × four). Existing `sync_attempts`, source/page and
repair audit tables retain their authoritative detailed history. Structured logs
and run IDs preserve individual job execution context. Avoid copying large JSON
verification findings or all candles into maintenance metadata. No additional
candle index is anticipated. A separate unbounded maintenance history table is
unnecessary for the current issue. Measure table/index size during integration.

## 3. EF Core introduction

- Select stable EF Core and `Npgsql.EntityFrameworkCore.PostgreSQL` versions that
  support `net11.0`, the configured SDK and the existing Npgsql 11 baseline.
  Step 1 resolved EF Core and EF Core Relational 11.0.1 with the Npgsql EF provider 11.0.0 and existing Npgsql 11.0.0 through successful solution restore.
- Use Fluent API: explicit table and column names, composite keys, relationships,
  nullability, UTC timestamp mapping, database-generated audit properties,
  and optimistic concurrency mapping for `revision`. Verify database-generated
  timestamp refresh behavior after insert/update. Map only administrative metadata
  and required bounded readiness projections. No EF migrations or `EnsureCreated`.
- Add `DbContext` and registry adapter as scoped services. Materialize small
  no-tracking DTO snapshots for selection. Use a disposable short scope for each
  claim, readiness query or completion write, and an independent scope per worker
  if concurrency is enabled. Never run multiple operations on one context.
- Close any EF transaction and reader before invoking existing import/sync/repair/
  verification use cases. Do not hold a context transaction across network I/O,
  a writer lease or another context's transaction. The operation lease owns its connection independently of registry scopes and writer sessions. Short metadata contexts borrow that same locked connection to fence recovery, claim and completion.
- Check provider row first and safely handle unique-constraint races. Use the same
  configuration/connection pool where compatible. A short metadata transaction
  records an attempt before dispatch and finishes it afterward. The existing
  Npgsql data transaction remains the authority for committed market progress.
- Register the new EF packages in the CLI project, ensure the test projects and
  worker/benchmark references restore, and review Dependabot grouping for EF Core
  and its Npgsql provider. Avoid EF package references in Domain or the API host
  until an actual API feature needs them.

## 4. CLI and onboarding contract

See the [series onboarding guide](../market-series-onboarding.md) for implemented
command syntax, lifecycle and quality criteria.

The familiar symbol-only shorthand defaults to `binance-spot` and `60`. The
contract should support explicit identity options. Proposed examples (syntax
will be reviewed with the implementation):

```text
series add BTCUSDT --start 2017-08-17T04:00:00Z --adopt-existing
series add ETHUSDT --start <UTC> --listed-at <UTC> --documented-until <UTC> --evidence <text>
series list [--json]
series show ETHUSDT
series configure ETHUSDT --sync true --verify true --repair true --status true
series onboard ETHUSDT --archive-until <UTC> --sync-start <UTC>
series enable ETHUSDT
series disable ETHUSDT
sync-all
verify-all
repair-all
status-all
```

`series add` creates Pending and disabled. A new series must have an explicit
historical baseline and documented listing/coverage evidence. For an existing
series, `--adopt-existing` reads existing coverage evidence and rejects missing
metadata, with an actionable diagnostic. A narrowly scoped onboarding metadata
write may insert new coverage when supplied explicitly, preserving the existing
V11 coverage audit rules and validating consistency. It must not replace existing
coverage or exceptions, and routine sync continues to extend the canonical table.
No automatic listing date guess or provider relabeling is needed.

`series configure` edits operation enablement. Keep requested baseline immutable
once Ready in the first version. Any future baseline change requires a deliberate
re-onboarding policy. `series disable` stops selection on subsequent runs and
preserves data, operational metadata and settings. `series enable` checks
readiness and explicitly activates the series. Active work may finish after a
disable. Recheck the latest configuration immediately before claiming each item
and document that in-flight work is not forcibly revoked.

### Onboarding new pairs

1. Register disabled, with explicit start and coverage evidence. Staging may
   register a recent baseline for disk usage. Production can register full history.
2. Run the existing `import-archive` use case for planned bounded monthly/daily
   ranges from the requested baseline. An onboarding command can orchestrate these
   ranges using `ArchiveImportOptions.MaxArchives` (currently 64) and an explicitly
   selected exclusive archive endpoint. It must support rerunning the same request
   after failure through existing immutable-source checkpoints. Do not mark the
   series Ready solely because an archive work item reports Completed.
3. Run existing tracked REST synchronization with an explicit initial tail
   boundary at or before the end of the last successfully imported contiguous
   archive range. Archive gaps are assessed separately by verification. Reject a
   bootstrap that would silently skip an unprocessed range. Existing `sync_progress`
   always wins and its original start cannot be changed by onboarding. Ensure an
   actual committed sync-progress row exists before Ready. A zero-page result
   without persisted progress requires a useful diagnostic and retry.
4. Verify the managed range `[requested_start, committed_cutoff)` using existing
   `BuildMarketStatus` with an explicit scope, which still reuses eligible monthly
   facts. Readiness is evaluated from persisted coverage, cursor and verification
   findings, not from a guessed newest candle alone. Require a coherent documented
   range and cursor, no invalid/unexpected candles, no provenance conflicts,
   enforced candle identity, and no unknown intervals within the assessed range.
5. Missing expected intervals or unresolved archive anomalies block default
   activation. Allow an explicit operator acknowledgement with nonempty evidence
   and recorded counts for known unresolved findings, for example
   `series enable BTCUSDT --accept-unresolved --note <reason>`. The counts and
   status remain visible and are never classified as excluded merely by accepting
   them. Unknown coverage and structural corruption cannot be waived with this
   switch. Recheck the current series revision and readiness evidence before the
   short Ready/enable transaction. A clean verified range activates normally.

Onboarding can be repeated after interruption, deriving progress from existing
archive and REST state, without creating a second checkpoint mechanism or seizing
a writer lease outside use cases that acquire their own lease. A partial failure
leaves the registry Pending/disabled and already committed data usable. Existing
single-series commands remain available for explicit recovery and troubleshooting.

### Adopt existing BTCUSDT safely

Use `series add ... --adopt-existing` and existing persisted state for readiness.
Production baseline is `2017-08-17T04:00:00Z`. Check latest cursor, coverage,
exceptions, audit metadata and an explicit verification/status result. The last
observed production report had 318 missing intervals, zero invalid and zero
provenance conflicts. Log fresh findings and explicitly accept documented unresolved
intervals where appropriate. Adoption runs no historical archive import and resets
no cursor. Staging chooses its actual managed baseline from existing local
history/cursor with operator confirmation, even when the listing date is earlier.

## 5. Scheduled execution and fairness

See [implemented scheduler orchestration](../market-series-maintenance.md) for
step 3, including the lease-owned metadata session, outcome persistence, budgets
and cancellation. Step 4 adds the existing operation adapters and batch CLI integration.

One invocation handles one operation. Select Ready + enabled + operation-enabled
series from the target database. A missing persisted initialization row on a
nominally Ready series is reported as an inconsistent configuration and skipped
without automatic bootstrapping. Report no eligible work as success with a clear
summary. Use independent operation advisory locks per database to serialize
simultaneous `sync-all` invocations (including manual starts), and similarly for
verify, repair and status. Reuse the advisory-lock pattern with a dedicated stable
namespace distinct from writer and throttle keys, session ownership checks and
safe connection disposal. The lock prevents stale `Running` recovery from racing
an active invocation. Different operations can run together and use the existing
per-series writer lease and shared provider throttle. Avoid nested writer leases.

### Execution algorithm

1. Acquire the bounded per-operation lease and allocate an invocation ID. Recover
   abandoned Running rows as Interrupted only while holding that lease. If the
   operation is already running, return a documented busy status without changing
   its state or starting duplicate work.
2. Capture the eligible identity snapshot and common UTC window. Order by last
   attempt (never attempted first), then stable series key. Each selected series
   is considered at most once in an invocation. Recheck enablement immediately
   before claim, and write Running with a new attempt ID and start time.
3. Execute an existing use case with cancellation and a per-series budget. Release
   all registry transactions before calling it. Persist a bounded outcome and
   child result/exit code, then continue with the next series even after a failure.
   A registry-wide outage or cancellation aborts the invocation rather than
   claiming further work without durable tracking.
4. Stop dispatching at the global budget, before systemd's hard timeout. A per-series cap prevents a single backlogged pair consuming the whole tick. Deferred
   series that were never started retain their original ordering. Mark a started
   interrupted/budget-limited series as Deferred or Cancelled and distinguish that
   from a completed success. On the next invocation, the oldest attempts run first,
   including series that have not yet had a turn. Retry unresolved/failed series on
   later normal ticks without immediate retry loops.
5. On cooperative cancellation, finalize bounded metadata with a short independent
   cleanup token if possible and return 130 for external cancellation. If killed,
   the subsequent invocation finds and marks the abandoned Running attempt under
   the per-operation lease. Rely on existing committed cursors and atomic writes.
   Never infer that a failed or uncertain child commit did not happen.

Initial defaults are sequential (`MaxConcurrency=1`). If a configurable worker
count is introduced, cap it at a small safe value (proposed maximum two) and keep
independent scopes, cancellation and ownership for each worker. Measure before
raising defaults. Fair selection applies separately per operation. The VPS
currently has bounded memory, CPU and disk. Shared staging/production resources
and connection-pool capacity matter when operations overlap. Keep the existing
systemd `MemoryMax=512M` and `CPUQuota=50%` per service and tune via staging data.

Proposed first staging budgets, configurable through typed and validated options:

| Operation | Interval | Job budget | Per-series cap | Existing hard timeout |
| --- | --- | --- | --- | --- |
| Sync | 5 minutes | 4 min | 60 s | 15 min |
| Verify | Daily | 12 min | 2 min | 15 min |
| Repair | Daily | 25 min | 5 min | 30 min |
| Status | Daily | 50 min | 10 min | 60 min |

Reserve explicit shutdown slack. Validate per-series cap <= job budget and
concurrency limits. Use linked cancellation with `TimeProvider` and distinguish
internal budget expiry from caller cancellation and from storage/provider failures.
For a long REST catch-up, a cancelled invocation resumes at its committed page
on the following tick. A cooperative page-budget extension to the existing sync
use case is only needed if staging demonstrates cancellation overhead or a lack
of progress, and must preserve single-series behavior. Treat budget expiry as
Deferred in maintenance metadata even when the existing sync attempt tracker
records a failed/cancelled underlying attempt. Never publish success without a
completed operation. Test interrupted and uncertain page commits.

### Operation adapters and UTC semantics

| Entry point | Existing behavior to reuse |
| --- | --- |
| `sync-all` | `TrackRestSynchronization` with persisted cursor, overlap and completed-minute cutoff. No bootstrap for scheduled work. Ensure the global `RestSync:BootstrapStart` fallback cannot initialize a missing state or conflict with an established cursor in this path. |
| `verify-all` | `VerifyHistoricalData` for `[today's UTC midnight - VERIFY_MINUTES, today's UTC midnight)`. Preserve default 1440 and allowed 1–10080 minutes. |
| `repair-all` | Native Application orchestration equivalent to `repair-window.py`: fresh verification, only confirmed Missing findings, skip omitted findings, batches <=1000, `replaceInvalid=false`. Reverify the bounded scope and report residual findings. Retain visibility of unknown coverage, invalid values and unavailable intervals. |
| `status-all` | `BuildMarketStatus` with explicit registered baseline and completed UTC cutoff, retaining month cache reuse and all existing quality classifications. Existing unscoped `status` still uses earliest persisted/requested/coverage date. |

The daily end is **today's UTC midnight**, and the default 1440-minute scope is
yesterday. Capture the end once per invocation so the entire job uses consistent
ranges. Clip daily windows to the registered requested baseline, skip empty
ranges, and preserve half-open, aligned UTC semantics. For new registrations
whose requested baseline is later than listing date, scheduled status uses the
managed range. The existing automatic status path would otherwise include
listing dates and report unintended years of missing staging data.

The legacy Python repair wrapper returns `2` from its pre-repair verification
when any finding existed, even after successful repair. The new scheduled
orchestration explicitly re-verifies the daily window and reports its residual
state, including conflicts/unavailable responses that occurred during repair.
Retain legacy script and single-series semantics for rollback and existing callers.
Historical gaps outside the daily window remain visible in full-range status and
can still be repaired via explicit bounded repair commands. A missed daily timer
runs once after restart. Historical recovery of missed days stays explicit.

### Batch exit contract

Define new batch exit codes separately from legacy command codes. Preserve and log
original results on each item. Current single `sync` code 2 means no work, whereas
verify/status/repair code 2 means unresolved quality. Do not aggregate numbers by
numeric maximum without classifying the command outcome.

| Batch exit | Meaning | Example |
| ---: | --- | --- |
| 0 | All attempted items clean or no work, with no deferred/failed items | No eligible series, or sync already at cutoff |
| 1 | At least one operational failure, or registry/global operational error | Database/provider failure |
| 2 | At least one unresolved quality finding, or budget-deferred work | Missing/unknown coverage, sync response missing, remaining eligible work |
| 4 | Operation lease unavailable or per-series writer-lock timeout when no higher-priority operational failure | Another invocation owns the operation lease |
| 130 | Caller cancellation | SIGTERM / Ctrl+C |

Precedence is cancellation > operational failure > busy > unresolved/deferred >
success. A writer-lock timeout remains visible per item and other series continue.
Map single sync exit 3 to Unresolved (batch 2) and single sync exit 2 to NoWork
(batch 0). Systemd continues surfacing nonzero outcomes. Structured per-series
logs include invocation, attempt, operation, provider, instrument, interval, UTC
scope, duration, outcome, child exit, counts and safe error code. Aggregate
summaries show selected, attempted, succeeded, skipped, failed, unresolved and
deferred counts. For verify/status, emit each series' report as independent bounded
JSON or labeled journal entry so quality findings remain accessible. Do not
accumulate all series' full reports in memory or log credentials.

## 6. Deployment and cutover

Four services and four timers per environment are included in each release artifact. Unit names use
the established convention without an instance suffix:

| Operation | Production timer | Schedule UTC |
| --- | --- | --- |
| Sync | `candle-forge-sync-production.timer` | Every five minutes |
| Verify | `candle-forge-verify-production.timer` | 02:15 daily |
| Repair | `candle-forge-repair-production.timer` | 02:45 daily |
| Status | `candle-forge-status-production.timer` | 03:30 daily |

Staging substitutes `-staging`. Each corresponding oneshot service executes the
new `*-all` command with existing environment files, working directory, account,
.NET runtime, sandbox and resource limits. Keep `Persistent=true` daily behavior
and templates during migration/rollback. The package checks require both unit sets,
the shared legacy wrappers and the guarded maintenance-timer helper. Existing
environment paths and secrets remain administrator-managed. See the
[Linux scheduling guide](../linux-market-data.md) for installation, acceptance
evidence and rollback.

### Staging first

1. Release the implementation to `develop`; Jenkins applies the new Flyway migration
   and publishes the CLI. Verify active package SHA, registered schema and health.
2. Preserve current per-symbol timers until ready. Confirm registration without
   modifying current progress or deleting historical data. Register existing
   BTCUSDT using its actual staging baseline, onboard a limited ETHUSDT range with
   evidence, and validate both while scheduled maintenance stays disabled for new
   series. Validate explicit CLI operations against the staging database.
3. Install new units without enabling timers, verify them with `systemd-analyze`
   and reload systemd. Disable and stop the old BTCUSDT timers, let active jobs
   finish, then check no old services remain active. Activate BTCUSDT/ETHUSDT in
   the registry and run each new oneshot service manually. Check cursor progression,
   per-series metadata, aggregate exit, daily windows and report contents.
4. Enable only the new four timers and verify schedules and their behavior across
   automatic invocations. Temporarily disable an individual registry series or
   operation and confirm subsequent selection changes without editing unit files.
   Exercise downtime/recovery and failure isolation across two series. Review
   CPU/memory, registry relation sizes and actual REST request load.
5. Release from `develop` to `main` and tag only after staging verification and
   review. Confirm the production artifact includes the intended migration and
   that Flyway succeeds. Activate existing production BTCUSDT using its current
   recorded facts and explicit disposition of unresolved historical intervals.
   Repeat the stop/drain/manual test/enable sequence. New production instruments
   are onboarded separately with deliberate disk and historical range planning.

### Rollback

Disable/stop all new timers and let their services drain. Re-enable the old
BTCUSDT timer instances only after new maintenance services have stopped. If a
binary rollback is required, restore the compatible CLI release symlink using
existing deployment practice. Retain the additive registry schema and all committed
market data, coverage, verification progress and audit records. Do not remove
registry rows or run a down migration merely to restore scheduling. Confirm old
service success and cursor progress. Test rollback on staging before production.

## 7. Implementation order and verification gates

| Step | Deliverable | Gate |
| --- | --- | --- |
| 1 (complete) | V13 migration + stable EF Core package compatibility + scoped registry infrastructure | Fresh Flyway migrate/validate and populated V12 upgrade passed. Four focused registry integration tests and 411 total .NET tests passed. |
| 2 (complete) | Registry CLI, lifecycle and readiness/onboarding | Six focused CLI/PostgreSQL tests passed, existing BTCUSDT adoption preserved data and checkpoints, onboarding resumed safely, invalid activation and missing evidence rejected. All 417 .NET regressions passed. |
| 3 (complete) | Operation lease/progress persistence and sequential scheduler | Twelve focused scheduler tests passed, including concurrent operations, fair ordering, budgets, failure isolation, cancellation, interrupted recovery and fenced metadata updates. All 429 .NET regressions passed. |
| 4 (complete) | `sync-all`, `verify-all`, `repair-all`, `status-all` | Existing use cases invoked with correct scopes/exit classes; two-series tests; no data-intensive EF tracking or changed single commands |
| 5 (tooling locally verified; live verification pending) | Configuration, units, deployment docs and release integration | Offline systemd verification, packaging and rollback tests; hosted CI and staging two-series manual/automatic verification pending |
| 6 | ADR acceptance and final documentation | Update schema/architecture diagrams as needed, README, scheduling guide, backlog and STATUS with actual results |

### Test matrix

- Registry: provider/interval/symbol validation, unique key races, immutable
  baseline, idempotent registration, UTC alignment, database audit timestamps/no-op
  edits, revision conflict, flags and state transitions. PostgreSQL schema initialized
  exclusively by Flyway. Existing rows survive V13 with original identities/counts.
- Onboarding: explicit evidence, unknown coverage, missing baseline/cursor,
  no-page initialization, adoption with 318-style unresolved findings, structurally
  invalid quality, restart after partial archive and REST progress, operation flags
  and disabled registry. Existing coverage audit and exceptions stay consistent.
- Scheduler: no work, two-series success, one series failure and other progress,
  disabled/uninitialized series, per-operation selection, latest config at claim,
  oldest-attempt fairness under repeated small budgets and failure, stable ties,
  interrupted attempt recovery, busy versus failure, cancellation and exit precedence.
- PostgreSQL concurrency: competing operation invocations in separate processes,
  different operations and existing series writer locks, failed/uncertain commits,
  cleanup and scope/connection lifecycle. Verify bounded concurrency without shared
  DbContext, persistent latest outcomes and no stale completion overwrite.
- Operations: daily UTC window at midnight/year boundary, baseline clipping,
  completed-minute sync, no-op success, missing sync response, capped repair batches,
  omitted findings, unknown coverage, residual findings after repair, incremental
  status reuse and month invalidation. Existing Npgsql import/COPY, recovery,
  throttle, verification and simulation regressions must remain green.
- Integration: Release solution build, unit/adapter tests, `ci/test-postgres.sh`
  and `ci/test-deploy-web.sh`, hosted CI, staging unit verification, two series and
  four timers, failure and rollback demonstration. Check VPS disk footprint of
  registry metadata and new artifact dependencies before production rollout.

## 8. Deferred scope

Additional providers, aggregation, admin business screens, trading strategies and
broad ORM migration are outside #63. A future API can call the registry Application
use cases after adding the actual authenticated admin surface. A future retention
policy or more sophisticated scheduling can extend the metadata if measurements
justify it.
