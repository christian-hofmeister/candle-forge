# ADR010 – Hybrid persistence and centralized market data maintenance

**Status** | Proposed  
**Date recorded** | 2027-01-01

## Context

Candle Forge currently requires four systemd timer instances for each tracked
Binance Spot pair and environment. Scaling to additional instruments adds
operational setup and increases competition for the finite VPS resources.
Issue #63 proposes a database-managed market series registry, centralized
maintenance and a practical introduction to Entity Framework Core.

The existing ingestion and repair implementation uses direct Npgsql, session-
affine writer leases, binary COPY and atomic source/cursor checkpoints. Historical
verification uses PostgreSQL-specific, bounded queries and compact monthly facts.
Flyway owns schema evolution as documented by [ADR002](ADR002-postgresql-and-flyway.md).
These contracts have been verified in production and remain important.

## Decision

Introduce a provider-aware PostgreSQL registry and compact per-series maintenance
outcomes. Use scoped EF Core infrastructure adapters for administrative metadata
and small scheduler queries, with explicit mappings, cancellation, no-tracking
reads and concurrency protection. Continue using Flyway SQL for the complete
schema and existing database audit timestamp semantics. Existing data-intensive
Npgsql adapters continue implementing their Application ports, including bulk
writes, locks, throttling, recovery, repair and verification.

Each environment will have four non-templated timers calling new `*-all` entry
points. The new orchestration selects eligible registered series, processes them
sequentially by default, persists individual outcomes and ensures fair progress
when a run reaches its budget. Operation-scoped advisory locks prevent concurrent
same-operation batch execution while existing per-series writer leases protect
market writes. Separate EF Core scopes and transactions keep metadata processing
independent from long-running data operations.

Series must be explicitly registered, onboarded and enabled before scheduling.
Existing BTCUSDT can be adopted using its current persisted coverage, archive and
REST state. Active scheduling does not imply full historical completeness. Known
unresolved intervals remain visible, with explicit acceptance required for
activation when applicable. Single-series commands remain available for manual
operation and recovery.

The maintenance lease owns a dedicated PostgreSQL session. Short-lived EF Core
metadata contexts borrow that open session without owning it, fencing recovery,
claim and completion against lease loss. They are disposed before each child
operation, whose existing writer connection remains separate.

## Alternatives

- Continue creating per-symbol systemd instances. This keeps individual OS units
  simple but multiplies deployment configuration and makes runtime budgets harder
  to coordinate as the registry grows.
- Implement the registry with direct Npgsql only. This could satisfy the operational
  requirement with fewer dependencies, while the administrative use case is a
  bounded opportunity to introduce EF Core without changing bulk ingestion.
- Migrate all persistence to EF Core. This would require substantial regression
  and performance work around COPY, PostgreSQL-specific SQL, transaction and
  session ownership, and exceeds the current roadmap task.

## Consequences

- New instruments can be managed using database-backed policies and CLI operations.
- EF Core introduces package compatibility, mapping and dependency-scope obligations.
- Registry and maintenance state need additive schema changes and PostgreSQL
  integration tests. Latest-outcome metadata stays bounded by series and operation.
- Existing provider identity, coverage, provenance, source recovery and simulation
  data remain authoritative. Stable operation budgets and fair ordering require
  verification against real staging workload before production cutover.
- A safe deployment requires explicit timer cutover, drain and rollback procedures.

## References

- [Issue #63](https://github.com/christian-hofmeister/candle-forge/issues/63)
- [Implementation plan](../architecture/market-data-series-management-plan.md)
- [V13 and EF Core persistence foundation](../market-series-persistence.md)
- [Central maintenance orchestration](../market-series-maintenance.md)
- [ADR001 – Hexagonal architecture](ADR001-hexagonal-architecture.md)
- [ADR002 – PostgreSQL and Flyway](ADR002-postgresql-and-flyway.md)
- [ADR005 – Atomic and resumable imports](ADR005-atomic-resumable-imports.md)
- [ADR006 – Writer locks and throttling](ADR006-writer-locks-and-provider-throttling.md)
- [ADR007 – Verification, coverage and repair](ADR007-verification-coverage-and-repair.md)
- [ADR009 – Incremental verification](ADR009-incremental-verification.md)
