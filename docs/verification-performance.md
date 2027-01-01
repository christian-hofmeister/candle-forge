# Historical verification performance (issue #62)

Apply Flyway V12 before deploying the current CLI. Existing `verify`, `status`
and scheduled jobs retain their ranges and exit codes. The first status report
establishes reusable verification facts. An explicit `verify` always scans its
requested range, including for a full-history reverification.

## Index and storage strategy

The candle primary key `(provider_id, instrument, interval_seconds, open_time)`
already provides the series/range ordering used by verification. V12 resolves
the numeric provider key once, then scans at most one UTC month per query,
with a 50,000-identity bound and keyset continuation for unusually dense data.
Application pages remain bounded to 2,000 identities. Do not duplicate the
large candle index or add OHLCV columns to a covering index without measuring
the benefit and its disk and ingestion cost.

`market_verification_months` has one keyed row per touched series/month. Facts
are run-length encoded opening timestamps, duplicate counts and value-validity
flags. Each payload is capped at 64 KiB; larger payloads are simply scanned on
subsequent requests. Ten years of one-minute data therefore has a maximum live
payload of about 7.5 MiB per instrument before table/index overhead; regular
series with sparse gaps usually require much less. The two new tables have only
their primary key indexes, independent of candle count. PostgreSQL autovacuum
reclaims obsolete cache versions. No migration copies historical candles.

## Consistency and recovery

Every report reads candles and metadata from a repeatable-read snapshot. Automatic
month invalidation uses statement-level database triggers on INSERT, UPDATE,
DELETE and TRUNCATE, including manual SQL, archive writes, REST and historical
repairs. Both sides of a moved candle identity are invalidated. Invalidation
shares the candle transaction, so rolled-back writes do not discard valid facts.

The cache keeps a revision per month. A short separate database transaction
publishes each completed scan only if its revision is still current; a concurrent
write either invalidates it or prevents publication. This avoids holding candle
writer locks during long verification. Completed month facts survive cancellation
or process termination, and an interrupted scan is retried on the next report.
The connection pool must accommodate a read snapshot and a short cache writer
connection per concurrent report, in addition to ingestion connections.

Only candle identity/value facts are persisted. Coverage classifications, missing
findings, exclusions, archive anomaly state, provenance and uniqueness metadata
are recomputed against the current snapshot. A coverage correction or newly
documented intervention therefore takes effect on the next report even if the
candle facts are unchanged. Historical findings remain visible until resolved.
A changed month is fully rescanned, including the current partially completed
month; the time range remains half-open and excludes forming intervals.

`Verification.Execution` reports Full or Incremental, scanned/reused/invalidated
months, and the most recent completed verification scopes by mode. The execution
history never treats interrupted runs as completed. Cached facts are disposable
derived data; any incomplete or invalidated range is read from the database.

## Benchmark procedure

Use a disposable local PostgreSQL database ending in `_benchmark`. The existing
benchmark tool creates and removes an isolated schema and generates synthetic
one-minute candles with sparse gaps and repaired anomaly records. From the repo:

```powershell
dotnet run -c Release --project tools/CandleForge.Benchmarks -- verification 4921666 12
```

Set `CANDLE_FORGE_BENCHMARK_DATABASE` to the disposable connection string via
the environment. The last argument samples the former 2,000-row query at evenly
spaced offsets. Output includes `EXPLAIN (ANALYZE, BUFFERS)` for the old and new
query shapes, cold and warm status timings, a one-month invalidation run, client
CPU and peak working set, and candle/index/cache relation sizes. The sampled
old query is a comparison of query shapes, not a measured full legacy run.

On production, capture index definitions and sizes without creating indexes:

```sql
SELECT indexrelid::regclass AS index_name, pg_get_indexdef(indexrelid) AS definition,
       pg_size_pretty(pg_relation_size(indexrelid)) AS size
FROM pg_index WHERE indrelid = 'candles'::regclass;

SELECT pg_size_pretty(pg_total_relation_size('candles')) AS candles,
       pg_size_pretty(pg_total_relation_size('market_verification_months') +
                      pg_total_relation_size('market_verification_progress')) AS verification_storage;
```

The operator measured the previous production full status report at 16 minutes
24 seconds for 4,921,348 stored BTCUSDT candles (31 December 2026). Compare
against first and subsequent V12 production reports after rollout. Local synthetic
measurements should not be treated as production performance guarantees.

## Local benchmark results (2027-01-01)

PostgreSQL 19.0 in a disposable local Docker container, .NET 11.0.1 on Windows
with 20 logical processors. The fixture had 4,921,666 expected minutes,
4,921,337 actual candles, 329 gaps, and 21,551 repaired anomaly intervals.

| Operation | Wall time | Client CPU | Scanned / reused months |
| --- | ---: | ---: | ---: |
| Cold status | 6.693 s | 6.125 s | 113 / 0 |
| Warm status | 0.335 s | 0.266 s | 0 / 113 |
| Status after changing one candle | 0.428 s | 0.375 s | 1 / 112 |

Each report returned the same expected missing and actual counts. Peak client
working set across the benchmark was 85.6 MiB. The candle relation including
indexes was 627.7 MiB, of which the candle index was 190.6 MiB. Both verification
tables including indexes occupied 160 KiB after the three reports.

The legacy first-page plan scanned the entire candle relation in parallel and
performed an external merge sort before returning 2,000 identities. It took
606 ms with 55,949 shared buffer hits/reads and 49,467 temporary blocks written
(about 386 MiB at 8 KiB per block). Twelve sampled legacy pages took between
4 ms and 1.44 s depending on the remaining range and cache state. The new
first-month plan used `candles_pkey`, returned 44,637 identities in 41.8 ms,
and touched 730 shared buffers with no temporary sort. The observed plan
supports reusing the existing primary key without a covering index. The
coverage and anomaly queries already have series-key indexes, and import
provenance uses `import_runs_series_idx` and source primary keys.

Database CPU and memory consumption on the VPS remain to be measured with its
actual workload. During the first and later scheduled reports, capture Docker
CPU, memory and block I/O using `docker stats` for the PostgreSQL container,
and compare elapsed report times and relation sizes. No VPS resources were
used for the local benchmark.

## Production measurements (2027-01-01)

The operator measured historical BTCUSDT status reports on the VPS across the V12
rollout. The earlier full report on December 31, 2026 covered 4,921,348 stored candles.
After deploying v0.2.5 on January 1, 2027, the first report scanned all 114 UTC months
and a subsequent incremental report reused 113 months.

| Report | Elapsed wall time | Relative to previous full report |
| --- | ---: | ---: |
| Previous full status | 984 s | 1× |
| V12 first full status | 14.093 s | 69.8× faster |
| V12 incremental status | 3.226 s | 305.0× faster |

The two verification tables occupied 88 KiB and 32 KiB including indexes (120 KiB
combined). The operator confirmed 318 missing expected intervals, zero invalid
candles and zero provenance conflicts. These were observed production timings under
normal synchronization, with different report times and cache states. They are
separate from the controlled synthetic benchmark above. VPS database CPU and I/O
were not captured in these timing measurements.

![Production full and incremental verification wall time comparison on a logarithmic axis](images/verification-performance.svg)

See the [chart regeneration guide](images/README.md) for the plotted data source.
