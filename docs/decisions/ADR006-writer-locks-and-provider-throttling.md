# ADR006 – Shared writer locks and provider throttling

**Status** | Accepted  
**Date recorded** | 2027-01-01

## Context

Scheduled synchronization, archive imports and historical repairs can run in
separate processes. Concurrent writes to the same market series can interfere
with checkpoints or corrections. Provider request limits also apply across
instruments and workers sharing a quota or egress scope.

## Decision

Use PostgreSQL session-level advisory locks keyed by provider, instrument and
interval for market writes. A successful writer lease owns the physical
connection used by its persistence stores. Lock acquisition is bounded and
cancellable. Release explicitly unlocks the session and uncertain ownership
evicts it from the pool. Lost lease connections cannot reopen for writes.

Coordinate provider request admission independently through `IRequestThrottle`
and `IRequestPermit`. PostgreSQL stores pacing, weighted-window reservations
and cooldowns by provider, service and configured scope. Separate advisory slots
limit concurrent active responses. The HTTP handler obtains admission for
requests and retries, normalizes provider feedback, and retains the permit until
the response is consumed or disposed. Waits and retries are bounded, and
provider cooldowns remain durable across participating workers.

## Alternatives

- Use process-local locks and delays. These are inexpensive but cannot coordinate
  independent CLI processes or server restarts.
- Serialize all ingestion behind one global lock. This prevents overlap but
  unnecessarily blocks unrelated series and conflates data ownership with quotas.
- Introduce a separate distributed lock and rate-limit service. This adds an
  infrastructure dependency and coordination complexity to the current deployment.

## Consequences

- Writers for the same series serialize while unrelated series can proceed.
- Provider quotas are shared across participating processes in the same database
  and scope. Other databases or external programs on the same egress need
  coordinated operator limits.
- Long-lived writer and permit sessions increase connection-pool requirements.
  Use session-affine PostgreSQL connections and avoid transaction-mode poolers.
- Different workers must use matching throttle policies for the same scope.
  Policy changes require deliberate coordination.

## References

- [Archive import writer lease](../archive-import.md)
- [REST synchronization and provider throttle](../rest-sync.md)
- [PostgresMarketWriterLock](../../src/CandleForge/Infrastructure/Adapters/PostgreSql/PostgresMarketWriterLock.cs)
- [PostgresRequestThrottle](../../src/CandleForge/Infrastructure/Adapters/PostgreSql/PostgresRequestThrottle.cs)
- [ADR005 – Atomic imports](ADR005-atomic-resumable-imports.md)
