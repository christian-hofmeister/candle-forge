# ADR005 – Atomic and resumable market data imports

**Status** | Accepted  
**Date recorded** | 2027-01-01

## Context

Binance archives can contain tens of thousands of candles per file, and full
history spans years. Downloads and imports may be interrupted by cancellation,
network failures, invalid records or server restarts. A timestamp alone cannot
identify every consumed CSV record or establish whether a transaction committed.

## Decision

Represent archives as immutable source revisions identified by origin URL and
content SHA-256. An import work item combines the source revision, market series
and requested range. Persist its state, optimistic revision and zero-based next
source data-record offset.

Parse in bounded batches and merge candles using binary COPY into a temporary
PostgreSQL staging table. In the same transaction, write accepted candles,
page provenance, recoverable timing anomaly records and affected identities,
and advance the checkpoint. Final completion requires validated source
exhaustion. On restart, reload the durable revision and replay the source prefix
to the committed offset. Identical stored candles are accepted. Conflicting
values fail the source-backed page and require investigation or explicit repair.

REST synchronization separately commits bounded request pages, observations and
the processed cursor in one transaction. Its resume policy replays a bounded
overlap. The same per-series writer protections apply to both import paths.
Legacy Coinbase audit records and overwrite semantics remain supported.

## Alternatives

- Commit each candle independently. Recovery is simple at the row level, but
  round trips are expensive and page-level audit consistency becomes difficult.
- Import an entire archive or history in one transaction. This gives atomic
  completion but increases transaction duration and restart cost.
- Infer progress from the latest stored timestamp. This can skip source records
  affected by duplicates, filtering, gaps or changed archive content.

## Consequences

- An interrupted commit retains either the complete previous state or a complete
  committed page. Lost acknowledgement is resolved by reloading persisted state.
- Memory and transaction payloads remain bounded while importing large archives.
- Restarting may reread compressed source prefixes. Provenance, checkpoint and
  anomaly metadata add durable state and explicit conflict handling.
- Import completion describes processing progress. Historical completeness is
  evaluated through documented coverage and verification.

## References

- [Import source identity and recovery](../import-recovery.md)
- [Bounded bulk persistence](../bulk-import-persistence.md)
- [Archive anomaly recovery](../archive-anomaly-recovery.md)
- [REST synchronization](../rest-sync.md)
- [ADR006 – Writer locks and throttling](ADR006-writer-locks-and-provider-throttling.md)
