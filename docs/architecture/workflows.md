# Market data workflow diagrams

These diagrams expand the [system architecture](../architecture.md) and
[market data pipeline](../architecture.md#market-data-pipeline).

## Archive import and checkpoint recovery

![Archive planning, processing and checkpoint recovery](../diagrams/archive-recovery.svg)

[Mermaid source](../diagrams/archive-recovery.mmd) · [Archive import guide](../archive-import.md) · [ADR005](../decisions/ADR005-atomic-resumable-imports.md)

An interrupted import resumes from its committed source-record offset. The source
identity includes the content hash. Page writes and checkpoint changes are atomic,
while completed source work can be skipped. Anomaly recovery tracks unresolved
intervals independently of archive checkpoint completion.

## Incremental REST sync

![Completed-tail synchronization, persistence and recovery](../diagrams/rest-sync.svg)

[Mermaid source](../diagrams/rest-sync.mmd) · [REST sync guide](../rest-sync.md) · [ADR006](../decisions/ADR006-writer-locks-and-provider-throttling.md)

The cursor advances with committed observations. Existing documented coverage can
advance with an eligible committed sync page, in the same transaction. Missing
intervals remain recorded. A subsequent invocation resumes from stored progress
and the configured overlap. An up-to-date cursor may require no REST page.

## Historical verification and repair

![Read-only verification and audited repair flow](../diagrams/verification-repair.svg)

[Mermaid source](../diagrams/verification-repair.mmd) · [Verification guide](../historical-verification.md) · [Repair guide](../historical-repair.md) · [ADR007](../decisions/ADR007-verification-coverage-and-repair.md)

Verification produces findings from persisted data and documented coverage. The
scheduled repair wrapper selects eligible missing intervals. The explicit repair
command can also target a bounded range. A differing valid stored candle remains a
conflict and an unavailable provider candle remains unresolved.

## Incremental verification and invalidation

![Month-level verification reuse and invalidation](../diagrams/incremental-verification.svg)

[Mermaid source](../diagrams/incremental-verification.mmd) · [Performance guide](../verification-performance.md) · [ADR009](../decisions/ADR009-incremental-verification.md)

Current candle mutations invalidate touched monthly facts through PostgreSQL
statement triggers. Eligible unchanged monthly facts can be reused by an
incremental request. Full verification scans the requested months. Revision
protection prevents stale facts from being published after concurrent candle
changes. Current coverage and provenance are evaluated when assembling results.
