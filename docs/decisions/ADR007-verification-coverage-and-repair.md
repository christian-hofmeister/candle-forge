# ADR007 – Historical verification, coverage and repair

**Status** | Accepted  
**Date recorded** | 2027-01-01

## Context

Historical exchange data may contain real trading interruptions, missing provider
records and invalid candle timings. Counting persisted rows cannot distinguish
these cases. Research and operations require evidence for expected trading
intervals, explicit quality findings and controlled corrections.

## Decision

Maintain per-series documented listing, optional delisting and coverage end
times with evidence. Trading interruptions are separately documented coverage
exceptions. Expected, excluded and unknown intervals are distinct quality
categories. A committed REST sync page can extend an existing connected
coverage range through its committed cursor, capped by delisting and the
completed interval cutoff. V11 audits coverage changes and their provenance.

Verification reports presence, missing candles, invalid values and alignment,
unexpected rows and provenance conflicts from a consistent database snapshot.
Verification leaves market candles and import or repair progress intact.

Repair is a separate bounded operation using authentic Binance REST responses
under the shared writer lease and throttle. Documented non-trading periods are
skipped. Valid existing candles are preserved, and invalid-value replacement
requires the explicit `--replace-invalid` flag. Persist repair
provenance and before/after changes. Archive timing anomalies have their own
durable rejection evidence and automatic REST reconciliation.

## Alternatives

- Treat every missing timestamp in the requested range as a data defect. This
  creates incorrect findings before listing and during documented interruptions.
- Infer coverage or outages from stored candles. This can conceal real gaps and
  makes completeness claims depend on incomplete observations.
- Automatically fill missing intervals with synthetic or cross-provider data.
  This alters source-specific prices and undermines reproducible research.

## Consequences

- Reports distinguish data defects from documented non-trading periods and
  unknown coverage, and retain unresolved findings as evidence.
- An operator must establish the initial trading calendar and review exceptional
  interruptions. Automatic coverage extension follows committed request progress.
- Repair attempts can leave legitimate unresolved gaps when the provider lacks
  valid data. Simulation policies for those gaps require separate decisions.
- Verification results and repair changes remain auditable and provider specific.

## References

- [Historical verification](../historical-verification.md)
- [Historical repair](../historical-repair.md)
- [Archive anomaly recovery](../archive-anomaly-recovery.md)
- [Market data quality status](../market-data-status.md)
- [Automatic market coverage extension](../rest-sync.md#automatic-extension-of-documented-coverage-v11)
- [ADR009 – Incremental verification](ADR009-incremental-verification.md)
