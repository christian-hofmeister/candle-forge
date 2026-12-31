# Historical candle repair

Apply Flyway V8 before running repair. Repair currently supports Binance Spot
one-minute candles and an explicit, aligned UTC range of at most 1,000 minutes.
The end is exclusive and must not include the forming minute.

    CandleForge repair BTCUSDT 2025-01-01T00:00:00Z 2025-01-01T01:00:00Z
    CandleForge repair BTCUSDT 2025-01-01T00:00:00Z 2025-01-01T01:00:00Z --replace-invalid

Choose a bounded range from a fresh verify report or explicitly select it.
The command queries Binance REST using the existing throttled client. It
inserts only candles actually returned by the provider. Documented
non-trading periods are skipped. Unknown coverage is not treated as proof
of a gap; an explicit range still permits inserting authentic returned candles.

## Conflict policy

Existing valid candles are never overwritten. A differing valid stored candle
is reported as a conflict for manual investigation. Existing invalid values
are replaced only with the explicit replace-invalid option and a valid
provider candle. Misaligned timestamps are reported by verification and are
never deleted or moved by repair. Unavailable provider candles remain unresolved.

## Transactions and recovery

The shared series writer lease protects repair alongside imports and sync.
The REST request runs outside the database transaction. A bounded transaction
locks existing aligned rows and commits changes together with a repair run,
response origin/hash and before/after values in repair_changes. An interrupted
transaction rolls back. After an uncertain commit, rerun the same range.
Identical values are left unchanged, so repeated repair does not duplicate
change records. Each successful attempt has its own repair run.
Import checkpoints and simulation snapshots are untouched.

The command re-runs B08 verification after commit. JSON is written to stdout
and logs to stderr. Exit 0 means the range is clean and documented, 2 means
unresolved findings, conflicts, unavailable data or unknown coverage, 4 means
the writer lock timed out, 130 means cancellation, and 1 means invalid input
or an operational failure. A successful write can still return 2 when
coverage metadata is unknown. Retain the report for unresolved findings.
