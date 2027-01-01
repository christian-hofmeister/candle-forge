# Market data quality status

Apply Flyway through V12 before deploying the current CLI. The status command reads the
database without updating candles, import progress, repair history or coverage.
It persists compact verification facts and verification execution metadata.

```bash
dotnet CandleForge.dll status binance-spot BTCUSDT 60
dotnet CandleForge.dll status binance-spot BTCUSDT 60 2026-12-30T00:00:00Z 2026-12-31T00:00:00Z
```

The default verification scope begins at the earliest available evidence (stored
candle, requested import start, documented listing or sync baseline), rounded down
to the interval boundary, and ends at the captured completed-interval cutoff.
When no evidence precedes the cutoff, the last completed interval is checked.
An explicit range uses aligned UTC boundaries and the exclusive end convention.
Both modes report series-wide candle bounds and synchronization metadata.

The JSON contains two sections, Verification and Progress, and derived quality fields.
Verification is computed on demand in a read-only repeatable-read snapshot
with the metadata; its timestamp and market specify the snapshot scope. Findings
are fresh at report time. A journal entry from an earlier run is historical
evidence and must be interpreted using its report timestamp. Individual findings
and provenance lists retain the B08 limits and omitted counts. V12 reuses valid
monthly candle facts and scans changed or uncached ranges. Coverage, exceptions,
archive anomalies, provenance and uniqueness metadata are reevaluated every run.
See [verification performance](verification-performance.md).

- Actual counts all stored rows in scope. Expected, Missing, Invalid, UnknownIntervals,
  ExcludedIntervals and Unexpected retain the B08 definitions.
- ArchiveAnomalies reports rejected source records, affected intervals, coverage
  by stored candles, REST repairs, exclusions and unresolved intervals. The
  unresolved opening-time list is capped at 1,000. See
  [archive anomaly recovery](archive-anomaly-recovery.md).
- CompletenessPercentage measures present expected intervals, including invalid
  candles that occupy an expected interval. Invalid is reported separately.
  Unknown coverage or a zero expected denominator produces null. A documented
  empty range is distinguished from unknown coverage.
- SyncFreshness is Current within ten minutes of the stored cursor, Stale beyond
  ten minutes, and Unknown before a cursor exists. The cursor is request progress.
- LastSuccessfulSync records the finish of a successful CLI sync invocation
  (including a no-op). LastSyncAttempt and LastSyncOutcome identify the most
  recently started invocation, including failures and unresolved observations.
  A Running record can remain after a forced process termination. No successful
  attempt is inferred for pre-V9 history. LastCommittedSyncPage provides the
  timestamp of the most recent committed page, including pre-V9 observations.
- Verification.Execution reports Full or Incremental mode, scanned, reused and
  invalidated months and the latest full/incremental verification scopes and times.
  A full run refers to the requested range, which may be a daily verification.
  Invalidated data is rescanned before reporting; FindingsState remains
  FreshSnapshot for this consistent view.

Exit codes are 0 for a clean verification without a stale cursor or unsuccessful
latest attempt, 2 for unresolved quality or sync findings, and 1 for an execution
failure (130 for cancellation). Unknown sync history is explicit in the report.

## Daily scheduling

Install the environment-specific status service and timer from
`deploy/systemd/staging` or `deploy/systemd/production` after the updated binary
and V12 are deployed. Both run at 03:30 UTC, after the repair schedule.

```bash
sudo systemctl daemon-reload
sudo systemctl start candle-forge-status-staging@BTCUSDT.service
sudo systemctl enable --now candle-forge-status-staging@BTCUSDT.timer
sudo journalctl -u candle-forge-status-staging@BTCUSDT.service --no-pager -n 150
systemctl list-timers 'candle-forge-status-*@*' --all
```

A report with exit code 2 is retained in the journal and systemd marks the run
failed so operators can investigate. Check the JSON before deciding on repair.
See [Linux scheduling](linux-market-data.md) for environment isolation.
