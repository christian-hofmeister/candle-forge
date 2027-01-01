# ADR004 – One-minute candles as the primary historical dataset

**Status** | Accepted  
**Date recorded** | 2027-01-01

## Context

Strategy research requires sufficient historical resolution for investigating
market movements across different timeframes. Binance publishes one-minute
archive and REST candles, and historical anomalies include shifted or shortened
records. The existing Coinbase importer supports additional intervals.

## Decision

Use completed, aligned one-minute candles as the primary Binance Spot historical
dataset. Import monthly and daily archives for bulk history and REST for the
completed tail and bounded historical repair. Represent requested ranges as
half-open UTC intervals `[start, end)` and retain decimal price and volume values.

Reject irregular source timing as audited anomalies where supported by the
archive recovery process and attempt repair using valid provider observations.
Retain unresolved gaps when the provider cannot supply an aligned candle.
Preserve support for the legacy Coinbase intervals and their stored data.

Future aggregation into higher timeframes must use complete, validated source
intervals with explicit coverage rules. Aggregation remains a roadmap extension.

## Alternatives

- Store only hourly or daily candles. This reduces storage but discards
  intra-period behavior and limits later strategy evaluation.
- Import each timeframe independently. This consumes more storage and creates
  additional provenance, coverage and consistency questions.
- Store every individual trade as the primary dataset. This increases resolution
  alongside significantly greater ingestion and storage demand.

## Consequences

- A consistent one-minute base supports later timeframe aggregation and bounded
  gap repair, subject to documented trading coverage.
- Full history contains millions of rows per instrument, so bounded ingestion,
  efficient range verification and disk-aware indexes are necessary.
- Forming candles and malformed shifted intervals are excluded from canonical
  storage. Missing intervals remain visible to verification.
- Higher-resolution or derived datasets need their own explicit contracts.

## References

- [Roadmap and candle resolution](../ROADMAP.md)
- [Binance archive parser](../binance-archive-parser.md)
- [Archive anomaly recovery](../archive-anomaly-recovery.md)
- [REST synchronization](../rest-sync.md)
- [ADR003 – Market data identity](ADR003-provider-specific-market-data-identity.md)
