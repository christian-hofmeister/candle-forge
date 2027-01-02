# Central market data maintenance orchestration

Issue #63 steps 3–4 implement a bounded scheduler, durable latest-attempt state
using the existing V13 registry, operation adapters and four batch CLI entry
points. Step 5 provides the central systemd templates, deployment integration and
[staging cutover/rollback procedure](linux-market-data.md). Existing explicit
single-series commands and per-symbol timers are available during rollout.

## Application boundary

`RunMarketMaintenance` coordinates one `MaintenanceOperation` per invocation:
`Sync`, `Verify`, `Repair` or `Status`. It receives an `IMarketMaintenanceExecutor`,
which receives a `MaintenanceWork` contract with invocation and attempt IDs,
registered series identity/baseline, committed sync progress, and a common UTC
window. The entity/connection model stays within Infrastructure. The operation
adapter returns a classified `MaintenanceExecutionResult` with optional child
exit code, evaluated scope and compact numerical summary.

The orchestration is sequential, with at most one series executing at a time per
operation. Independent operations may run simultaneously. Existing writer leases
and provider throttle continue to govern actual market-data writes and requests.
A configurable parallel worker count can be evaluated after staging measurements.

## Ownership and persistence

`PostgresMarketMaintenanceLock` acquires a bounded PostgreSQL session advisory lock
in a dedicated maintenance namespace derived from the operation. Advisory locks
are database-scoped, so staging and production keep independent ownership.
Each operation has its own lock. A busy operation returns without changing its
maintenance rows. A communication failure before a busy lock is observed is an
operational failure.

The operation lease owns the connection lifetime. Short-lived EF Core contexts
borrow the open operation session for selection, recovery, claim and completion,
without owning or closing it. Fencing metadata with the actual locked session
means an invocation whose connection is lost cannot reconnect to claim or finish
an attempt under stale ownership. This design keeps the operation lease separate
from the administrative registry scopes and from the existing per-series writer
connections. Every metadata context and transaction is disposed before child work.
No EF tracking or transaction extends over the child operation.

A periodic heartbeat detects a broken idle session during child work and cancels
the ownership token. Heartbeats and metadata access are serialized on the lease
connection. Cleanup unlocks the owned session and evicts it from the pool when
ownership or release is uncertain.

```mermaid
flowchart TD
    Start[Acquire operation lease] --> Recover[Recover abandoned Running rows]
    Recover --> Select[Order current eligible series by last attempt]
    Select --> Claim[Short metadata transaction: recheck flags and claim]
    Claim --> Execute[Execute one child operation outside metadata transaction]
    Execute --> Finish[Persist classified terminal outcome]
    Finish --> More{Budget and eligible work remain?}
    More -->|Yes| Claim
    More -->|No| Report[Return aggregate result and release lease]
    Claim -.->|Session lost| Abandon[Leave Running for next owned invocation]
    Execute -.->|Session lost| Abandon
    Finish -.->|Session lost| Abandon
```

The latest attempt row per series/operation records its UUID, start, finish,
outcome, bounded summary, original child exit when available, scope and last clean
completion. Claim checks eligibility while locking the registry row in a short
transaction. Completion is conditional on both matching attempt ID and `Running`
state, guarding against obsolete or duplicate completion. NoWork, including an
empty window, advances last clean completion. Failed, deferred, cancelled and
interrupted attempts preserve the previous last-successful instant.

A later invocation recovers abandoned Running rows only after acquiring exclusive
ownership for the same operation. It marks them Interrupted and evaluates current
registry eligibility. Neither recovery nor scheduler completion changes candle
checkpoints, archive provenance or data-quality classifications. Recoverable child
work resumes using its existing use case's persisted state.

## Selection, budgets and outcomes

Selection includes Ready, enabled series with the requested operation flag enabled.
The order is never attempted first, then oldest attempt, then stable series key.
Eligibility is rechecked at claim time. A disabled or changed series is skipped;
a nominally Ready series lacking initialized REST progress is recorded as Failed
with `MissingSyncProgress`, without dispatching child work or attempting bootstrap.

One run captures a completed-minute cutoff and the previous-day UTC window once.
Daily windows are clipped to the registered requested baseline. Status uses the
managed baseline and completed cutoff. An empty non-sync window completes as
NoWork without invoking a child. Sync receives the common completed cutoff and
persisted cursor. The actual overlap/page range is recorded after successful execution.

The scheduler starts the global budget before acquisition, and a child budget
before executing each claimed series. The budget and ownership token are linked
with external cancellation. Each series is claimed at most once in an invocation.
A child failure or writer-lock timeout is persisted and the next eligible series
continues. Work whose budget expired is Deferred. A child cancelled by the caller
is Cancelled. Unstarted series retain their prior attempt position, ensuring fair
progress on later invocations. Completion uses a short independent cleanup budget.
If metadata persistence fails, the invocation stops dispatching further work and
reports incomplete attempts for later recovery. It never asserts a child commit
was rolled back merely because acknowledgement was interrupted.

## Configuration

Typed `Maintenance` options in the CLI host use the normal .NET configuration
providers. These defaults are proposed starting values for staging measurements;
a worker has no concurrent series within an operation.

| Operation | Job budget | Per-series budget | Existing service hard timeout |
| --- | --- | --- | --- |
| Sync | 00:04:00 | 00:01:00 | 00:15:00 |
| Verify | 00:12:00 | 00:02:00 | 00:15:00 |
| Repair | 00:25:00 | 00:05:00 | 00:30:00 |
| Status | 00:50:00 | 00:10:00 | 01:00:00 |

- `Maintenance__OperationLockTimeout` defaults to `00:00:05`.
- `Maintenance__OperationLockPollInterval` defaults to `00:00:00.200`.
- `Maintenance__HeartbeatInterval` defaults to `00:00:05`.
- `Maintenance__CleanupTimeout` defaults to `00:00:10`.
- `Maintenance__VerifyMinutes` defaults to `1440` (valid `1`–`10080`). The legacy
  `VERIFY_MINUTES` environment variable is used when the typed setting is absent.
- Override budgets using, for example, `Maintenance__Sync__Job` and
  `Maintenance__Sync__PerSeries`.

Settings require positive ordered budgets and reserve cleanup/unlock slack below
the existing hard service timeouts. The global budget also limits lock acquisition.
There is no new database migration or index for steps 3–4.

## Batch commands

Run against a Flyway V13 database after registering, onboarding and enabling the
intended series. Each command selects the enabled flag for its own operation.

```powershell
dotnet run --project src/CandleForge -- sync-all
dotnet run --project src/CandleForge -- verify-all
dotnet run --project src/CandleForge -- repair-all
dotnet run --project src/CandleForge -- status-all
```

| Command | Scope and behavior |
| --- | --- |
| `sync-all` | Captured completed-minute cutoff, committed cursor reloaded under the existing writer lease, configured overlap and page size. Ignores `RestSync:BootstrapStart`; missing progress fails, a cursor already at or beyond the captured cutoff needs no work when it is within completed time. |
| `verify-all` | Fresh verification of the previous UTC daily window, clipped to the registered requested baseline. |
| `repair-all` | Fresh daily verification, confirmed Missing findings only, batches of at most 1000 minutes, invalid replacement disabled. Skips all repair when findings are truncated. Re-verifies the daily window and reports residual quality, conflicts and unavailable responses. |
| `status-all` | Explicit managed scope from requested baseline to captured completed-minute cutoff, with existing incremental month-cache reuse. |

`verify-all` and `repair-all` use `[UTC midnight - VerifyMinutes, UTC midnight)`
with the same end for every selected instrument. Empty ranges are NoWork.
Historical gaps outside the daily window remain visible in status and can be
repaired explicitly. Current single-series commands and the legacy timer scripts
remain available for manual operations and rollback.

The CLI prints a compact batch JSON object to stdout. Structured logs on stderr
include per-series outcomes and labeled individual verification/status reports;
repair additionally logs the before, per-batch and residual reports. Complete
reports are released after each series. Exit codes and compact counters are
persisted through the scheduler's existing maintenance metadata.

## Batch results

| Exit | Meaning |
| ---: | --- |
| 0 | All attempted work is complete/clean or NoWork, including no eligible series |
| 1 | At least one operational failure or a registry-wide/lease failure |
| 2 | Unresolved quality or budget-deferred work |
| 4 | Operation busy or per-series writer-lock timeout, unless a higher-priority failure exists |
| 130 | Caller cancellation |

Precedence is cancellation, operational failure, busy, unresolved/deferred, success.
Classification is independent of the child exit number. A NoWork result may retain
the underlying sync exit code 2 and still aggregate to success. The result contains
compact per-series outcomes, selected/attempted/skipped/deferred counts, recovered
interrupted attempts, and incomplete attempt count when durable completion fails.
Full reports, provider payloads and credentials are excluded from persisted metadata.

See the [registry persistence](market-series-persistence.md),
[onboarding guide](market-series-onboarding.md),
[implementation plan](architecture/market-data-series-management-plan.md) and
[proposed ADR010](decisions/ADR010-hybrid-persistence-and-centralized-maintenance.md).
