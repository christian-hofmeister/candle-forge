# ADR003 – Provider-specific market data identity

**Status** | Accepted  
**Date recorded** | 2027-01-01

## Context

Coinbase and Binance Spot represent markets with different product naming,
quote assets and exchange-specific price and volume observations. Historical
imports can overlap in time, and simulations must retain the identity of the
dataset used for their results.

## Decision

Identify each stored candle by provider, instrument, interval duration in seconds
and UTC opening timestamp. PostgreSQL maps stable provider codes to `providers.id`
and enforces the composite primary key
`(provider_id, instrument, interval_seconds, open_time)`.

Keep provider codes and product identifiers explicit in application requests.
For example, `binance-spot` / `BTCUSDT` and `coinbase-advanced` / `BTC-EUR`
belong to separate market series. Use each series identity consistently for
ingestion, writer locks, coverage, repair, verification and simulation. Import
and repair provenance identifies the actual source of data.

## Alternatives

- Use instrument and timestamp alone. Identically named instruments from
  different venues could collide and overwrite distinct observations.
- Merge providers into a normalized synthetic dataset. This requires explicit
  conversion and provenance rules and changes the meaning of historical prices.
- Create separate tables per provider or instrument. This provides physical
  separation but multiplies schema evolution and query complexity.

## Consequences

- Multiple providers and intervals coexist in one schema with database-enforced
  uniqueness and straightforward series-keyed queries.
- Data gaps remain associated with the original market series. Cross-provider
  substitution would require a separately defined derived dataset.
- The application must retain provider identifiers in requests and reports.
  Legacy Coinbase records retain their provider identity through migrations.
- The composite key also supports verification range scans and per-series
  locking boundaries.

## References

- [Provider and candle identity migration](../../database/migrations/V2__Introduce_providers_and_import_runs.sql)
- [Import request](../../src/CandleForge/Application/Contracts/ImportRequest.cs)
- [Provider codes](../../src/CandleForge/Application/Contracts/MarketProviders.cs)
- [Application contracts](../application-contracts.md)
- [Import source provenance](../import-recovery.md)
