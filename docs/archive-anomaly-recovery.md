# Historical archive anomaly recovery

Apply Flyway V10 before deploying the updated CLI.

The December 2017 BTCUSDT monthly archive contains 20,401 shifted opening
timestamps and three closing timestamps outside the two supported conventions.
An aligned regular one-minute candle is the canonical stored identity.
Records with valid parseable fields but invalid minute alignment or closing
duration are rejected individually. Invalid field formats, price or volume values,
timestamp units, conflicting duplicates, ordering failures, archive checksum
failures and structural corruption still fail the import.

## Persistence

Each rejection retains the original CSV record (all provider fields), decoded
opening and closing timestamps, reason, zero-based source offset, detected time,
and affected minute range. The source ID links to the immutable archive origin
and checksum; the run ID links to provider, instrument and interval.
The key is source revision and source row. Overlapping imports of the same
revision cannot duplicate that audit record.

Affected UTC minute identities are deduplicated separately by provider,
instrument, interval and opening time. Their range is the intersection of the
rejected source observation and the requested archive scope, including the
minute containing its opening time. No timestamp or OHLC value is changed.

Rejections, affected intervals, accepted candles, page audit and checkpoint
updates are committed together. A rejection-only checkpoint can advance source
records without advancing the time boundary when no aligned boundary is safely
available. Completed archive state still requires final validated ZIP exhaustion.

## Automatic REST repair

The importer processes the affected intervals after each successfully completed
archive, including archives recognized as already completed on retry. It first
reconciles existing valid candles and documented excluded intervals; remaining
identities are read in ordered pages of at most 1,000. Contiguous repair requests
contain at most 1,000 minutes, use the existing series writer lease and shared
Binance REST throttle, and do not replace existing invalid or valid candles.

For archive anomaly repair only, the REST adapter accepts both supported close
conventions and omits irregular timestamp rows from the response. It continues
to validate all fields, ordering and duplicates. Valid aligned rows are retained;
no candle is synthesized. If REST has no corresponding valid regular candle, its
interval remains unresolved. Failed REST fetches are recorded and the remaining
archive processing continues. Persistence failures and lost ownership still
propagate so the next invocation reloads committed state.

The repair run and change audit records document REST provenance and insertions.
Archive anomaly interval states are Pending, Covered, Repaired, Unresolved, Failed
or Excluded; completed attempts also have a separate range audit record. If the
repair commits before interruption but the anomaly state update does not, the
next reconciliation detects the stored candle and links the repair audit.
The same import range can be rerun after process or server restart. Completed
archives are skipped and unresolved repair intervals are retried, while
successfully recovered intervals are not requested again.

## Inspection

```sql
SELECT r.instrument, s.origin, s.content_sha256, a.source_row,
       a.open_time, a.close_time, a.reason, a.raw_record, a.detected_at
FROM archive_rejections a
JOIN import_sources s ON s.id = a.source_id
JOIN import_runs r ON r.id = a.run_id
ORDER BY a.detected_at DESC, a.source_row
LIMIT 100;

SELECT instrument, status, count(*)
FROM archive_anomaly_intervals
GROUP BY instrument, status
ORDER BY instrument, status;

SELECT a.source_id, a.source_row, i.open_time, i.status, i.repair_run_id
FROM archive_rejections a
JOIN import_runs r ON r.id = a.run_id
JOIN archive_anomaly_intervals i ON i.provider_id = r.provider_id
    AND i.instrument = r.instrument AND i.interval_seconds = r.interval_seconds
    AND i.open_time >= a.affected_start AND i.open_time < a.affected_end
ORDER BY a.source_id, a.source_row, i.open_time
LIMIT 100;

SELECT instrument, start_time, end_time, outcome, repair_run_id, attempted_at
FROM archive_anomaly_attempts
ORDER BY attempted_at DESC
LIMIT 100;
```

The archive CLI reports original audited missing intervals separately from
REST insertions and current anomaly counts. Exit 3 continues to indicate source
gaps or unresolved anomalies, even if some source gaps were subsequently repaired.
The `verify` and `status` JSON include `Verification.ArchiveAnomalies` (or
`ArchiveAnomalies` directly for verify), with counts and up to 1,000 unresolved
opening times. These anomaly counts are independent of documented trading coverage.
Unknown coverage retains its existing semantics and never yields an invented
completeness percentage.

## Production recovery

After V10 and release v0.2.2 have been deployed, rerun the original import range:

```bash
dotnet CandleForge.dll import-archive BTCUSDT 2017-08-01T00:00:00Z 2022-01-01T00:00:00Z
```

The existing December 2017 checkpoint at row 3000 remains compatible. Inspect the
archive summary, anomaly states and repair attempts. Repeat the same range if
interrupted. The existing timer for regular recent-gap repair remains separate;
historical anomaly attempts resume through the archive import command.
