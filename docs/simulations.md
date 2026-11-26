# Strategy simulations

## First run

Apply Flyway V3 before using the new command. V1 and V2 are unchanged. Back up existing
data and stop old application processes before migrating. The existing imported candles
and import records are preserved.

```powershell
flyway migrate
flyway validate
dotnet run --project src/CandleForge -- simulate simulation.example.json
```

The command uses `Database__ConnectionString`, just like the importer. It does not call
Coinbase or place live orders. Copy `simulation.example.json` to configure another run.
JSON property names are case-insensitive; unknown properties, missing required fields and
invalid parameters fail validation. Each invocation creates a separate portfolio and run ID.
Capital is denominated in the instrument's quote currency (EUR for BTC-EUR).

The initial implementation supports `breakout`, version `1`. Changing parameters produces
a separate configuration, while identical parameters reuse the same configuration record.
Change the strategy version when its behavior changes, and change the engine version when
execution semantics change. `ITradingStrategy` is the domain boundary for future strategies;
additional strategies need their own validated parameters and explicit registry/CLI support.

## Rules and assumptions

- At each completed candle, compare its close with the highest high of the previous
  `lookbackBars` candles, excluding the current candle. The first lookback candles are
  warm-up within the selected range, not tradable signals.
- While flat, a strict breakout proposes spending `allocationPercent` of current available
  cash. This is the strategy's sizing decision, not a fixed engine allocation.
- While holding, wait until `holdingBars` completed candles since entry, then propose
  selling the whole position. No pyramiding, short selling, borrowing or leverage is used.
- The engine validates proposed budget/quantity independently. Orders execute at the
  next candle's open, adjusted adversely by `slippageRate`. Buy budget includes fees.
  A 100% budget cannot consume more than the available cash, even with a price gap.
- Fees are `quantity * fill price * feeRate` on buys and sells. Fractional quantities and
  decimal arithmetic are used; exchange lot sizes and minimum orders are not modeled yet.
- The example's 0.6% fees and 0.1% slippage are configurable simulation assumptions,
  not a statement about actual Coinbase account fees or expected execution prices.
- One pending order is resolved before the next decision; it cannot reserve cash for
  multiple concurrent orders. Invalid requests are recorded as rejected. Last-candle
  orders are cancelled with `EndOfData` because no following open is available.
- Remaining positions are valued at the final close, not forcibly sold. Final equity
  therefore includes unrealized value and no hypothetical exit fees. Return includes paid
  fees; maximum drawdown uses close-to-close equity and includes the initial capital peak.
  Intrabar drawdown, liquidity, spread beyond configured slippage and partial fills are not modeled.
- Every expected candle in `[start, end)` must exist. Gaps, missing boundaries or insufficient
  warm-up fail the run; no filling or silent skipping occurs. The range must end in the past.
  For the known ten-hour gaps, use complete subranges until a gap policy is explicitly added.

## Audit and reproducibility

`strategy_versions` identifies the strategy implementation, and `strategy_configurations`
holds validated JSONB parameters. Shared configuration rows are treated as immutable:
new parameter sets create new identities, rather than changing prior runs.

`simulation_runs` records configuration, market, UTC range, allocated capital, execution
assumptions, engine version, SHA-256 of the compiled application assembly and SHA-256 of the
canonical ordered candle snapshot. Keep the matching source/build artifact for historical
replays; a hash alone cannot restore an old executable. There is no randomness in engine v1.

The start transaction copies imported candles into `simulation_candles` using a consistent
PostgreSQL snapshot. Later imports cannot change that run's input. The range is validated
after the snapshot commits so incomplete-data failures remain auditable as failed runs.
Snapshots include warm-up candles; decision timestamps are candle **close** times, not open
times. An order from the preceding close may fill at the next open with the same timestamp.

Every candle produces a `simulation_decisions` record with a reason code, signal close,
breakout threshold when applicable, proposed budget/quantity and portfolio state. Orders,
fills and close-time equity are stored separately. Orders refer to decisions, and fills refer
to orders. Result totals are stored in `simulation_results` with metrics version `1`.

Outputs and the `Completed` state commit in one transaction. Failed/cancelled calculations
retain their snapshot and attempt a bounded status update, but do not retain partial results.
An abrupt process kill or unavailable database can leave a `Running` record; review it as
incomplete, never as a successful result. No automatic recovery/resume is claimed.

The first engine loads a run's candles and output in memory, and retains one snapshot per
run. This suits current hourly datasets. Monitor database growth and benchmark before
large minute-level parameter sweeps. Snapshot deduplication/streaming can follow measured need.

## Trade report

```powershell
dotnet run --project src/CandleForge -- report RUN_ID
```

The read-only report works with completed breakout v1 runs already stored under schema V3.
It rejects missing/incomplete runs. It never reruns the strategy or reads mutable imported
candles. Prices, fees and reasons come from recorded fills/decisions; the final mark and
benchmark entry come from that run's candle snapshot.

Buys and sells are matched FIFO. Engine v1 uses full-position exits, so one match normally
means one round trip. Partial sales are supported by proportional fee allocation; a sale
spanning multiple lots creates several matches. Win rate counts profitable closed matches
after both fees; breakeven and losing matches are separate. With no closed matches, win
rate and average profit are N/A. Rejected/cancelled orders are not trades.

Open lots are listed separately and excluded from win rate. Their unrealized P&L is final
marked value minus entry cost and entry fees; no hypothetical exit fee is charged. Total
realized plus unrealized P&L is checked against final equity minus initial capital, as are
total fees and remaining quantity. A mismatch fails the report rather than printing misleading
numbers. Console prices/currency amounts are rounded for display; calculations retain decimals.

Buy-and-hold invests all initial capital at the first open where the strategy could execute
after warm-up (`lookbackBars + 1` zero-based candle index). It applies the same adverse
entry slippage and entry fee and marks holdings at the same final close without a sale.
This is a market-exposure comparison, not a risk-matched benchmark: the strategy may deploy
only a fraction of its capital. If no executable open exists after warm-up, the benchmark is
N/A. Holding time uses fill timestamps, not decision timestamps. Times are shown in UTC.

No migration, derived report table or additional index is needed: existing run/time indexes
serve the report's ordered reads, and primary keys serve the decision joins. Reporting is
calculated on demand, preserving the recorded simulation outcome. It does not classify
decisions as inherently good/bad or calculate intratrade excursions/statistical significance.

## Queries and indexes

Latest completed results, including remaining holdings:

```sql
SELECT r.id, v.code, v.version, c.parameters, r.instrument,
       r.initial_capital, s.final_equity, s.final_cash, s.final_quantity,
       s.return_percent, s.max_drawdown_percent, s.total_fees, s.fill_count
FROM simulation_runs r
JOIN strategy_configurations c ON c.id = r.configuration_id
JOIN strategy_versions v ON v.id = c.strategy_version_id
JOIN simulation_results s ON s.run_id = r.id
WHERE r.status = 'Completed'
ORDER BY r.created_at DESC;
```

Inspect why a specific run traded (replace the example UUID):

```sql
SELECT d.time AS decision_time, d.action, d.reason, d.threshold, d.signal_close,
       o.status, o.reason AS execution_reason, f.time AS fill_time, f.price, f.quantity, f.fee
FROM simulation_decisions d
LEFT JOIN simulation_orders o ON (o.run_id, o.decision_sequence) = (d.run_id, d.sequence)
LEFT JOIN simulation_fills f ON (f.run_id, f.decision_sequence) = (o.run_id, o.decision_sequence)
WHERE d.run_id = '00000000-0000-0000-0000-000000000000'
ORDER BY d.time;
```

Compare only runs with compatible market ranges, data hashes and execution assumptions.
Equity return is not evidence of a predictive advantage; use held-out data and an appropriate
benchmark when evaluating strategies. Statistical analysis and benchmark reporting are future work.

Indexes are chosen for concrete access paths:

| Access | Index |
| --- | --- |
| Source market and time range | Existing candle PK `(provider_id, instrument, interval_seconds, open_time)` |
| Snapshot and equity in time order | PKs `(run_id, open_time)` / `(run_id, time)` |
| Latest runs of a configuration | `(configuration_id, created_at DESC)` |
| Latest runs of a market | `(provider_id, instrument, interval_seconds, created_at DESC)` |
| Incomplete runs requiring review | Partial index on `created_at WHERE status = 'Running'` |
| Decisions and fills within a run/time range | `(run_id, time)` |
| Decision-to-order-to-fill joins | Composite primary keys and foreign keys |

There is no speculative GIN index on parameter JSON or global leaderboard index yet.
Use `EXPLAIN (ANALYZE, BUFFERS)` against realistic data and selective filters before adding
indexes. Small test tables may legitimately use sequential scans; expensive computations
do not become cheap merely by adding indexes. Each index also costs storage and import time.
