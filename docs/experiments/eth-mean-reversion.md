# ETH mean-reversion threshold experiments

Recorded November 26, 2026, from results supplied by the project owner. This entry records
reported outcomes; the four runs have not been independently matched to database records.

## Reported returns

The discussion concerns ETH-EUR and the mean-reversion entry rule: buy after a configured
close-to-close decline over the lookback period. The explicitly reported variable is
`dropPercent`. Returns are percentages, not decimal fractions.

| Drop threshold | Reported return (%) | Rounded return |
| --- | ---: | ---: |
| 6% | -4.9387407894898484304488517200 | -4.94% |
| 5% | -6.0417537374088260053125791400 | -6.04% |
| 4% | -3.2831653111461055912097431400 | -3.28% |
| 3% | -2.9316282495757790670709632900 | -2.93% |

All four reported variants lose money. The 3% variant has the least negative return in
this set; that does not establish that 3% is an optimal or profitable threshold. The
results are not monotonic: the 5% variant performs worse than the 6% variant.

## Provenance still required

Before treating this as a controlled comparison, record and verify for each run:

- Run ID, exact instrument/provider, strategy and engine versions.
- UTC start/end, interval, initial capital and all strategy parameters.
- Matching input snapshot hash; fees and slippage assumptions.
- Number of fills and closed position phases, phase win rate, paid fees and maximum drawdown.
- Build hash and benchmark definition/results.

The surrounding strategy examples use a 24-candle lookback, 20% allocation, a 2% net profit
target, a 4% net stop and a 24-candle maximum holding period. These are context, **not
verified settings for these four reported returns**. No period, capital amount, run ID,
fee total or trade count is inferred here. Accordingly, no EUR P&L is derived from returns.

## Interpretation

If periods, data and all other parameters match, the current mean-reversion combination
has no positive result among the four ETH thresholds tested. These exploratory observations
do not establish that mean reversion in general is unprofitable, nor explain the losses.
Trade-level results and costs are needed to distinguish poor entries/exits, a few large
losses, and accumulated trading costs.

Keep every outcome, including losses. Pause further threshold searches until the above
metadata and loss decomposition are available. Choosing the best result after examining
several thresholds is development, not independent validation. Any data used to choose a
threshold must be treated as development data thereafter.

No simulation was started and no database record was changed to create this entry. The
existing local configuration file was not overwritten. See the separately verified
[BTC mean-reversion experiments](2025-mean-reversion.md) for the earlier market comparison.
