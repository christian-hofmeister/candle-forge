# Mean-reversion experiments: 2025

Recorded November 26, 2026. Parameters, metrics and hashes were checked read-only against
the four local PostgreSQL runs. Trade counts and reasons come from their reported outputs.
These are development observations, not evidence of future profitability.

## Fixed settings

- Strategy: `mean-reversion v1`; provider: `coinbase-advanced`; instrument: `BTC-EUR`.
- Hourly candles; independent EUR 10,000 initial capital per run; no initial position.
- Lookback: 24 candles; allocation: 20% of available cash; no scale-ins.
- Net profit target: 2%; net loss limit: 4%; maximum holding: 24 candles.
- Fee rate: `0.001`; slippage rate: `0.001` (each 0.1% per execution).
- Entry compares current close with the close exactly 24 intervals earlier, not a rolling high.
- Signals use completed closes; execution occurs at the next open. Initial 24 bars are warm-up.
- All four runs use engine version 3 and finish flat. No hypothetical final sale is charged.

The JSON files in [mean-reversion](mean-reversion/) preserve each configuration separately.
Do not overwrite these historical definitions when changing the root example file.

## Runs and results

Ranges are UTC, start-inclusive and end-exclusive. Currency amounts are rounded to cents.

| Label | Range | Drop threshold | Final equity EUR | Return | Fees EUR | Max drawdown | Closed positions | Wins |
| --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| MR-H1-5 | Jan 1–Jul 1 | 5% | 10,233.80 | +2.3380% | 88.81 | 2.1447% | 22 | 15 |
| MR-9M-5 | Jan 1–Oct 1 | 5% | 10,233.80 | +2.3380% | 88.81 | 2.1447% | 22 | 15 |
| MR-Q3-5 | Jul 1–Oct 1 | 5% | 10,000.00 | 0% | 0.00 | 0% | 0 | N/A |
| MR-Q3-4 | Jul 1–Oct 1 | 4% | 10,007.22 | +0.0722% | 12.02 | 0.5821% | 3 | 2 |

| Label | Run ID | Configuration |
| --- | --- | --- |
| MR-H1-5 | `1d0bfe5f-ed62-4e43-9093-fb695325ee19` | [H1, 5%](mean-reversion/h1-drop5.json) |
| MR-9M-5 | `dc58003e-e3c8-453e-9b7e-cac6e0cd793e` | [January–September, 5%](mean-reversion/jan-sep-drop5.json) |
| MR-Q3-5 | `ab6cfd8d-62a4-4712-b3b7-1ebb5001659f` | [Q3, 5%](mean-reversion/q3-drop5.json) |
| MR-Q3-4 | `e6d48956-19ac-43fe-896f-15dc59238cd1` | [Q3, 4%](mean-reversion/q3-drop4.json) |

Reported buy-and-hold returns are -1.0297% for H1, +5.8275% for January–September and
+8.6781% for Q3. This benchmark invests 100% after warm-up and has different exposure.
Its returns should not be interpreted as a risk-matched comparison.

## Observations

### H1 and the extended range

The 5% variant earns EUR 233.80 after costs during H1, with 15 profitable and 7 losing
positions (68.1818% win rate). Extending the run through September adds no trades or fees.
The final exit in both reports is April 11, 2025, at 11:00 UTC. Thus the extension is not
another independent set of profitable trades; capital remains uninvested afterward.

With the same exit/cost settings, the prior breakout-v2 stop-4 H1 run lost EUR 1,217.18
(see the [H1 log](2025-h1.md)). Mean reversion's better H1 result remains a development
finding based on only 22 positions, not proof of a durable predictive advantage.

### Q3 inactivity at 5%

The snapshot query comparing closes 24 rows apart returned:

- Worst eligible 24-hour return: `-4.73684524704702973800%`.
- 51 overlapping hourly windows with returns `<= -3%` and `> -5%`.
- Zero windows with returns `<= -5%`.

This explains the lack of entries at 5%. Counts describe overlapping observation windows,
not independent declines or prospective trades. Absence of trades does not validate the
rebound hypothesis.

### Q3 activity at 4%

| Entry UTC | Exit UTC | Net P&L EUR | Exit reason |
| --- | --- | ---: | --- |
| Jul 15 08:00 | Jul 16 08:00 | +29.68 | MaximumHoldingPeriodReached |
| Aug 1 14:00 | Aug 2 14:00 | -24.65 | MaximumHoldingPeriodReached |
| Aug 29 15:00 | Aug 30 15:00 | +2.19 | MaximumHoldingPeriodReached |

All three exits occur after 24 hours; neither close-time profit nor loss target triggers.
The rounded trades total EUR 7.22 net. The 66.6667% win rate is based on only three trades
and is not a reliable estimate of future performance. The result is close to flat under
the stated assumptions and does not justify further claims about the 4% threshold.

## Development and validation boundary

H1 was already development data when this strategy was introduced. Q3 initially served
as a held-out test for the unchanged 5% definition. After examining Q3's decline distribution
and selecting 4%, Q3 also became development data. **MR-Q3-4 is not an independent validation
of the revised threshold.** Preserve this sequence when interpreting results.

Keep both variants as baselines. Do not tune further against Q3 merely to improve the
displayed result. Before another independent evaluation, fix the strategy/configuration and
choose a new complete period not used for that selection. Known data gaps must be handled
explicitly. No subsequent held-out test is documented here.

## Provenance and replay

All four runs share build hash:

```text
390AFB495F51C4B2CC29C829FB8CA9E01B39BB343FE54A5845C850F24B68756D
```

| Range | Ordered snapshot SHA-256 |
| --- | --- |
| H1 | `3ABD0107FE529FFCE874C0416CC8FDE51D73C4AE3EAAC67AF794AC19088C6DB7` |
| January–September | `78E00FABF86B5223D67EA229E2DE2E5001F4EEA3DA690A50F258776B309DC119` |
| Q3, both thresholds | `DE44ED17F6B5C3DB85F9C113B7FC4FC0CC33C5E46B7E2130A5A12E1D959FB1E2` |

The Q3 comparison therefore uses the same data/build and differs only in the drop parameter.

```powershell
# Read the recorded Q3 report; no simulation is started.
dotnet run --project src/CandleForge -- report e6d48956-19ac-43fe-896f-15dc59238cd1

# Optional rerun: creates a NEW run on currently imported data.
dotnet run --project src/CandleForge -- simulate docs/experiments/mean-reversion/q3-drop4.json
```

Configuration files do not restore historical data or binaries. Keep a database backup
and matching build artifacts for exact reproduction; verify the data hash for any rerun.
No simulations were started or existing data changed while recording these results.
