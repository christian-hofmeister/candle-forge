# Historical verification

Run the verification command after applying Flyway through V12. It is read-only
with respect to market candles, coverage and ingestion/repair progress.

    CandleForge verify binance-spot BTCUSDT 60 2025-01-01T00:00:00Z 2025-02-01T00:00:00Z

The range is UTC, interval-aligned and half-open [start, end). Only completed
intervals are accepted. Coinbase series can also be selected using
coinbase-advanced and a product such as BTC-EUR. Output is JSON on stdout.
Exit codes are 0 for a clean documented range, 2 for unresolved findings or
unknown coverage, 1 for invalid input or operational failure, and 130 for cancellation.

## Coverage records

V7 adds market_coverage and market_coverage_exceptions. An operator must create
the initial coverage and record a documented listing time,
an exclusive documented-through boundary, optional exclusive delisting time
and evidence identifying the source. Times must align with the series interval.
Exceptions record documented non-trading periods with their own evidence.
Do not infer listing dates or outages from missing candles. Before listing and
after a recorded delisting are excluded. Between listing and the documented
boundary, exceptions are excluded and all other intervals are expected.
Beyond the documented boundary, coverage remains unknown unless delisting is
recorded. Without a coverage record the entire range is unknown.

From V11 onward, committed REST sync pages automatically extend an existing,
connected documented-through boundary while preserving listing, delisting,
evidence and exceptions. Missing expected candles remain findings. Manual
coverage and exception edits and automatic extensions have a persistent audit
history. See [REST synchronization](rest-sync.md#automatic-extension-of-documented-coverage-v11).

## Findings and limits

The adapter uses a read-only repeatable-read snapshot and bounded, series-keyed
UTC-month scans, returning application pages of at most 2,000 opening timestamps.
It checks stored OHLC/volume, alignment, missing
expected intervals, duplicate stored identities and the database unique index.
Candles in documented excluded intervals are reported as unexpected.
Archive provenance references are reported separately. Overlapping work
referencing different content hashes at the same origin is flagged for review.
This is a provenance ambiguity, and does not prove that candle values differ.
Legacy writes and REST observations do not provide per-candle archive lineage.
Source duplicates are not reconstructed from persisted rows.

Explicit `verify` always scans the requested range and refreshes reusable facts
when they do not displace broader valid coverage in the cache. `status` can reuse
these facts. See [verification performance](verification-performance.md) for
invalidation, recovery, storage bounds and benchmarking.

Counts cover the entire requested range. Findings are capped at 1,000 entries
and archive provenance at 1,000 entries, with omitted counts included. Missing
findings are half-open ranges. Invalid stored rows count as present and are
reported separately. Actual includes all stored rows, including invalid or
misaligned rows. Verification does not change candles, checkpoints, audit
records or simulation snapshots. Retain the JSON output together with the
coverage evidence and database snapshot if exact historical reproduction is
needed. Long-running snapshots can delay PostgreSQL cleanup, so prefer bounded
operational ranges.
