# Central market data maintenance orchestration

Issue #63 step 3 introduces a bounded scheduler and durable latest-attempt state
using the existing V13 registry. The operation adapters and `*-all` CLI entry
points follow in step 4, with the systemd cutover in step 5. Existing explicit
single-series commands and per-symbol timers retain their current behavior.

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
persisted cursor; its actual page scope and child exit mapping belong to step 4.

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
- `Maintenance__VerifyMinutes` defaults to `1440` (valid `1`–`10080`). The later
  batch CLI will preserve the existing daily-window environment contract.
- Override budgets using, for example, `Maintenance__Sync__Job` and
  `Maintenance__Sync__PerSeries`.

Settings require positive ordered budgets and reserve cleanup/unlock slack below
the existing hard service timeouts. The global budget also limits lock acquisition.
There is no new database migration or index for step 3.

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
