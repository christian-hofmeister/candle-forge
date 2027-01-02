# Architecture Decision Records

Architecture Decision Records (ADRs) explain the significant design decisions
behind Candle Forge. They record context, the chosen approach, alternatives,
and the practical consequences for development and operation.

The initial records capture decisions already implemented in the repository.
Their dates indicate when the decision was documented as an ADR.

## Decision index

| Record | Decision | Status |
| --- | --- | --- |
| [ADR001](ADR001-hexagonal-architecture.md) | Hexagonal architecture | Accepted |
| [ADR002](ADR002-postgresql-and-flyway.md) | PostgreSQL and Flyway database migrations | Accepted |
| [ADR003](ADR003-provider-specific-market-data-identity.md) | Provider-specific market data identity | Accepted |
| [ADR004](ADR004-one-minute-candles.md) | One-minute candles as the primary historical dataset | Accepted |
| [ADR005](ADR005-atomic-resumable-imports.md) | Atomic and resumable market data imports | Accepted |
| [ADR006](ADR006-writer-locks-and-provider-throttling.md) | Shared writer locks and provider throttling | Accepted |
| [ADR007](ADR007-verification-coverage-and-repair.md) | Historical verification, coverage and repair | Accepted |
| [ADR008](ADR008-ci-cd-and-environment-separation.md) | Jenkins CI/CD and environment separation | Accepted |
| [ADR009](ADR009-incremental-verification.md) | Incremental historical data verification | Accepted |
| [ADR010](ADR010-hybrid-persistence-and-centralized-maintenance.md) | Hybrid persistence and centralized market data maintenance | Proposed |

## Recording a decision

1. Copy the [ADR template](ADR-template.md) to `ADRNNN-short-title.md`, using
   the next available three-digit number.
2. Record the date, context, decision, alternatives, consequences and links to
   relevant implementation or operational documentation. Set the status to
   `Proposed` while the decision is under review.
3. Review the record and implementation through the normal pull request process.
   Set the status to `Accepted` once the decision is agreed and update the index.
4. If circumstances change, document the new decision in a new ADR. Mark the
   previous record `Superseded` and link to its replacement. Retain the original
   context and rationale for historical reference.

Use the status `Rejected` for reviewed proposals that were declined and
`Deprecated` for decisions being phased out. Keep the index synchronized with
each record. Correct factual errors in an existing record when necessary.

Record significant changes to architecture, persistence contracts, provider
identity, security, recovery or deployment. Routine implementation details stay
in the relevant technical documentation. The [roadmap](../ROADMAP.md) defines
future goals and [project status](../STATUS.md) tracks current implementation
and verification.
