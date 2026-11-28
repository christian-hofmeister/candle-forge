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

The implementation supports `breakout` versions `1`, `2`, `3`, and `mean-reversion` version `1`. Changing parameters produces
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
- Version 1 waits until `holdingBars` completed candles since entry, then proposes
  selling the whole position. Versions 2 and 3 add the rules described below.
  No short selling, borrowing or leverage is used.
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

## Close-time exit rules (breakout v2)

```powershell
dotnet run --project src/CandleForge -- simulate simulation.exit-rules.example.json
```

The new example adds `takeProfitPercent: 2` and `stopLossPercent: 2`, retaining
`holdingBars: 24` as a maximum holding period. These are experiment defaults, not optimized
or recommended trading parameters. Fees and slippage are both 0.1% in this example.
The market data is still from Coinbase; the fee setting is a hypothetical cost scenario.

For an open long position, at each completed candle:

1. Estimate full-sale proceeds as `quantity * close * (1 - slippageRate) * (1 - feeRate)`.
2. Compare these proceeds with actual entry cost, including the buy fee and entry slippage.
3. Request a full exit if estimated net return is at/below the negative stop-loss threshold
   (`StopLossReached`) or at/above the take-profit threshold (`TakeProfitReached`).
4. Otherwise exit once `holdingBars` is reached (`MaximumHoldingPeriodReached`).

Stop loss takes precedence, then take profit, then the time limit. Targets are positive
percentages (`2` means 2%, not 0.02). Stop loss must be below 100%. Either target may be
omitted/null to disable it. If both are absent, the strategy remains version 1 with its
original fixed holding-period rule and `HoldingPeriodReached` reason. Existing JSON files
and stored configurations/runs are not rewritten. Omitted target fields are not added to
serialized v1 parameters, preserving existing configuration identities.

Targets are not resting limit/stop orders and do not guarantee profit or cap loss. High/low
crossings inside a candle do not trigger them. The engine executes only at the next open;
a gap may turn a profit signal into a realized loss or exceed a loss limit. A signal at the
last close is cancelled as before. This avoids assuming an unknown intrabar high/low order.

Decision `threshold` records the close-price boundary corresponding to the triggered net
target. Entry cost is maintained by the engine from actual fills; proposed strategy budgets
cannot change it. Partial exits release proportional cost basis. A new entry starts a new
cost basis. Engine version 2 identifies this additional position-state tracking; execution
timing, fee model and the behavior of v1 strategies are unchanged. Reports accept both
strategy versions and display the recorded exit reason. No schema migration is required:
existing JSONB configurations and strategy-version tables store the new parameters/version.

## Loss-triggered scale-in (breakout v3)

```powershell
dotnet run --project src/CandleForge -- simulate simulation.scale-in.example.json
```

Both `scaleInLossPercent` and `scaleInAllocationPercent` enable v3; omit both to retain
v1/v2 behavior. The loss threshold must be in (0, 100), allocation in (0, 100]. If a stop
loss is enabled, its threshold must be strictly greater than the scale-in loss threshold,
otherwise an exit would always supersede the intended averaging-down entry.

The example specifies a 2% estimated net loss trigger, a single additional buy spending
20% of remaining cash, a 2% profit target, a 4% stop-loss threshold, and 24 maximum holding
bars. The 4% stop differs from the v2 example's 2%: compare against a v2 run with the same
4% stop to isolate the effect of averaging down. These are experimental settings and can
increase exposure and losses; a lower average entry price is not evidence of an advantage.

At each close, net loss is estimated on the entire position including actual buy fees,
entry slippage, and estimated sell fees/slippage, exactly as in v2. Priority is stop loss,
take profit, maximum holding period, then scale-in. Only when still holding, below the
scale-in threshold, with available cash and no previously filled extra buy in this phase
does the strategy issue `ScaleInLossReached`. Filling occurs at the next open. Its budget
includes the new buy fee and is checked by the engine; no money is borrowed. Rejected or
cancelled orders do not consume the additional-entry allowance.

The engine sums actual entry costs and quantities. Profit/loss targets subsequently apply
to this combined position; an exit sells all holdings together. The holding clock remains
anchored to the first filled buy. Extra buys and partial sales do not reset it. A full exit
resets cost basis, clock and additional-entry count for a new phase. Engine version 3
identifies this behavior. Earlier strategies do not scale in and retain their existing
timing/results. Configurations without new fields retain their prior serialized parameters.

Reporting groups fills into position phases, from the first buy until fully flat, and shows
each entry with its reason, quantity, price and fee. It prints weighted average entry price,
fee-inclusive unit cost, total invested and total net phase P&L. Closed phase win rate counts
whole positions; FIFO match win rate still counts individual lot fragments and is labelled
separately. Open phases are excluded from closed phase win rate. MFE/MAE remain per entry
lot so an additional purchase is never assigned price movements before its entry. All fees
and phase profits reconcile to the recorded simulation totals. No new SQL tables/indexes
or migration are needed for v3; configurations and version identities use existing tables.

## Mean reversion v1

```powershell
dotnet run --project src/CandleForge -- simulate simulation.mean-reversion.example.json
```

Set `strategy` to `mean-reversion` and supply `dropPercent` to select this separate strategy.
With `lookbackBars: 24` and `dropPercent: 5`, the current completed close must be at or
below 95% of the close exactly 24 candle intervals earlier. This compares two closes, not
the current close with a rolling high. It requires 25 closes before a signal is possible.
The threshold is inclusive. `DropThresholdNotReached` and `InsufficientHistory` document
non-entry decisions; entries use `CloseBelowLookbackDrop` with the absolute threshold price.

When flat, the strategy proposes `allocationPercent` of available cash, including the buy
fee. The engine fills at the next open. While holding, it uses the same net close-time
profit target, loss limit and maximum holding rules as breakout v2. It does not buy more
while holding and rejects scale-in fields in its configuration. Continuing declines may
produce new entries after a full exit: v1 has no recovery confirmation or cooldown.

The H1 example keeps a 20% allocation, 2% net profit target, 4% loss limit, 24-candle
maximum holding, 0.1% fees and 0.1% slippage. This matches the breakout-v2 stop-4 experiment
so only the entry logic changes. The 5% decline threshold is an unvalidated hypothesis;
do not assume a decline predicts recovery. H1 remains development data.

`strategy` defaults to `breakout` for existing files. A breakout configuration rejects
`dropPercent`; mean reversion requires it and accepts no scale-in settings. Unknown strategy
codes and unknown JSON fields fail validation. `IStrategyParameters` gives each strategy
its own typed validated parameters; the shared request factory selects its domain strategy.
Persistence serializes the concrete parameter type, preserving all fields and prior breakout
configuration shapes. Registry identity includes both code and version, so mean-reversion v1
is separate from breakout v1. No new database migration or index is necessary. Snapshot,
execution and reporting (including phases and excursions) work for both strategy families.

## Audit and reproducibility

`strategy_versions` identifies the strategy implementation, and `strategy_configurations`
holds validated JSONB parameters. Shared configuration rows are treated as immutable:
new parameter sets create new identities, rather than changing prior runs.

`simulation_runs` records configuration, market, UTC range, allocated capital, execution
assumptions, engine version, SHA-256 of the compiled application assembly and SHA-256 of the
canonical ordered candle snapshot. Keep the matching source/build artifact for historical
replays; a hash alone cannot restore an old executable. Engine versions 1 through 3 use no randomness.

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

The read-only report works with completed breakout v1/v2/v3 and mean-reversion v1 runs stored under schema V3.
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
decisions as inherently good/bad or calculate statistical significance.

### Maximum favorable/adverse excursions

Each closed FIFO match and remaining open lot includes MFE and MAE, in quote-currency
amounts and percent relative to its actual executed entry price. For long positions:

- MFE = `max(0, highest observed price - entry price) * matched quantity`.
- MAE = `min(0, lowest observed price - entry price) * matched quantity` (negative or zero).
- Percent values use entry price as denominator; amounts scale with the matched quantity.

These are gross marked-price opportunities/risks before fees and hypothetical exit costs,
not guaranteed executable profits. Recorded entry slippage is already reflected in the entry
price. The actual exit fill is included, so a gap/slippage at exit is not lost. Fees and net
realized/unrealized P&L remain separate and unchanged.

Prices come exclusively from `simulation_candles`. The entry candle is included because
entry occurs at its open. The exit candle's high/low is excluded because sale occurs at its
open; only the actual exit fill price is included. Open lots observe all completed candles
through the run's exclusive end. Missing snapshot candles or unaligned holding boundaries
fail the report instead of underestimating excursions. Partial exits use their own matched
quantity and observation end; remaining lots continue to the final mark.

OHLC candles do not reveal when or in which order highs and lows occurred within a candle.
Excursions therefore cannot establish whether a stop or target would have executed first.
This is retrospective analysis only and does not feed future information into the strategy.
No migration or rerun is required; existing V3 runs can be reported again.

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
