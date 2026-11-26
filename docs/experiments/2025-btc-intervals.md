# BTC-EUR mean reversion: hourly versus 15-minute candles

Recorded November 26, 2026 from the supplied configuration and report. The hourly baseline
was previously database-verified in the [mean-reversion log](2025-mean-reversion.md).
The new 15-minute result is recorded from the owner's report; it was not independently
queried from PostgreSQL while writing this entry.

## Comparison definition

Both variants use `mean-reversion v1`, Coinbase BTC-EUR and the UTC range
`[2025-01-01T00:00:00Z, 2025-07-01T00:00:00Z)`. Each starts independently with EUR 10,000.

| Parameter | Hourly baseline | 15-minute variant |
| --- | ---: | ---: |
| `intervalSeconds` | 3600 | 900 |
| `lookbackBars` | 24 | 96 |
| Lookback duration | 24 hours | 24 hours |
| `holdingBars` | 24 | 96 |
| Maximum holding duration | 24 hours | 24 hours |
| `dropPercent` | 5 | 5 |
| `allocationPercent` | 20 | 20 |
| `takeProfitPercent` | 2 | 2 |
| `stopLossPercent` | 4 | 4 |
| `feeRate` | 0.001 | 0.001 |
| `slippageRate` | 0.001 | 0.001 |
| Scale-ins | Disabled | Disabled |

Entry is based on a decline between two closes separated by the lookback, not a rolling
high. Signals and net exit thresholds are checked at completed candle closes; execution
occurs at the next open. Durations match, while decision opportunities differ in frequency.

## Recorded results

| Metric | Hourly baseline | 15-minute variant |
| --- | ---: | ---: |
| Run ID | `1d0bfe5f-ed62-4e43-9093-fb695325ee19` | `86b037b3-f0ba-43ec-860c-a92249583ac6` |
| Final equity EUR | 10,233.80 | 10,295.38 |
| Net P&L EUR | +233.80 | +295.38 |
| Return | +2.3380% | +2.9538% |
| Paid fees EUR | 88.81 | 105.24 |
| Closed position phases | 22 | 26 |
| Winning / losing phases | 15 / 7 | 19 / 7 |
| Phase win rate | 68.1818% | 73.0769% |
| Maximum close-to-close drawdown | 2.1447% | 2.1873% |
| Remaining holdings | None | None |

Amounts are rounded from the reports. The 15-minute variant improves observed net P&L by
approximately EUR 61.58, while paying EUR 16.43 more in fees. This is a development result,
not proof that a finer interval provides a reliable predictive advantage.

## Interpretation and limitations

- Finer sampling changes the entire entry/exit sequence, not merely the precision of the
  same trades. The strategy can enter earlier and react to exit targets more frequently.
- Drawdown is measured at each variant's candle closes. Sampling every 15 minutes versus
  every hour makes these measures imperfectly comparable; neither captures all intrabar risk.
- Buy-and-hold starts at the first executable open after warm-up: January 2, 01:00 UTC for
  hourly candles, versus January 2, 00:15 UTC for 15-minute candles. Reported benchmark returns
  are -1.0297% and -0.4253%, respectively; different entry times explain why they differ.
- Each interval uses its own provider candle snapshot. The 15-minute run's data/build hashes
  were not supplied in the report; do not assert identical input or build hashes across runs.
- H1 has already been used for multiple strategy and parameter choices. It remains development
  data. Q3 also became development data when its distribution informed the 4% threshold.
- Keep this configuration fixed before choosing a further complete evaluation period. No new
  independent validation result is recorded in this entry.

## Configuration and retrieval

The [15-minute configuration](mean-reversion/h1-drop5-15m.json) preserves the supplied input.
The [hourly configuration](mean-reversion/h1-drop5.json) preserves the earlier baseline.

```powershell
# Read the existing result without another simulation.
dotnet run --project src/CandleForge -- report 86b037b3-f0ba-43ec-860c-a92249583ac6

# Optional rerun creates a new run against currently imported data.
dotnet run --project src/CandleForge -- simulate docs/experiments/mean-reversion/h1-drop5-15m.json
```

The existing database is authoritative for exact parameters, snapshots, build identity and
full-precision metrics. Keep a backup and matching executable/source artifacts for replay.
No simulations were started and no existing configuration or database data was changed
while documenting this result.
