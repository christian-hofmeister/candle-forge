# ADR009 – Incremental historical data verification

**Status** | Accepted  
**Date recorded** | 2027-01-01

## Context

The original full status report over approximately 4.9 million BTCUSDT candles
took 16 minutes and 24 seconds on the VPS. Repeated joined pagination queries
could scan and sort large portions of the candle table. New one-minute data
arrives continuously, while most historical data remains unchanged. Additional
large indexes would increase disk and ingestion costs on the shared host.

## Decision

Resolve the numeric provider key once and scan bounded UTC-month ranges using
the existing candle identity primary key. V12 persists compact run-length
encoded candle identity and validity facts per series and month with a 64 KiB
payload limit. Larger fact sets are rescanned. Explicit `verify` forces a fresh
scan of its requested range. `status` reuses current facts where available.

Invalidate affected months transactionally using statement-level triggers on
candle inserts, updates, deletes and truncation. Identity moves invalidate both
affected ranges. A completed scan publishes facts only when its month revision
is still current, using a short independent cache-write transaction. Completed
facts survive interruption and invalidated ranges are scanned again.

Recompute coverage classifications, findings, anomaly status, provenance and
uniqueness metadata against each current repeatable-read snapshot. Keep execution
metadata for completed full and incremental verification runs. Derived facts are
disposable and can be rebuilt from authoritative candles.

## Alternatives

- Continue running full-history joined pagination scans for every report. This
  gives fresh results but repeats expensive database work.
- Add a large covering index containing OHLCV data. This could improve some
  scans while increasing write amplification and persistent disk use.
- Persist whole verification reports and reuse them until a scheduled refresh.
  This risks stale findings after coverage changes or historical corrections.

## Consequences

- The existing primary key supports efficient range reads without a second
  candle-scale index. Compact cache storage grows by series and month.
- Updates revalidate the affected months, including the current incomplete
  month. A coverage correction reclassifies the current report using the
  existing candle facts.
- Database triggers and revision checks are required for correctness. Reports
  need capacity for a read snapshot and an additional short cache writer connection.
- Production v0.2.5 verification took 14.093 seconds for a full report and
  3.226 seconds for an incremental report, with 120 KiB verification storage.
  The operator confirmed 318 missing candles, zero invalid candles and zero
  provenance conflicts after deployment. These measurements describe the
  observed BTCUSDT workload.

## References

- [Verification performance and consistency](../verification-performance.md)
- [Market data quality status](../market-data-status.md)
- [V12 migration](../../database/migrations/V12__incremental_market_verification.sql)
- [PostgresVerificationMonthReader](../../src/CandleForge/Infrastructure/Adapters/PostgreSql/PostgresVerificationMonthReader.cs)
- [ADR007 – Verification and repair](ADR007-verification-coverage-and-repair.md)
