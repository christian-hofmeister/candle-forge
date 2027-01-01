# Showcase images and chart sources

The repository README uses actual screenshots supplied by the project maintainer
and two SVG charts generated from recorded measurements and persisted simulation
values. Screenshots are stored together with the other visual assets in this directory.

## Screenshots

| File | Captured content |
| --- | --- |
| `dashboard-user.png` | Signed-out React admin workspace and API liveness |
| `dashboard-admin.png` | Signed-in administrator and API liveness |
| `jenkins-develop-pipeline.png` | Successful Jenkins development/staging pipeline, artifacts and test trend |
| `github-actions-ci.png` | Successful CI Backend and Frontend jobs |
| `dependabot-pull-requests.png` | Merged grouped .NET dependency update |

These captures show the web authentication foundation and engineering workflow as of
January 1, 2027. Personal identifiers visible in the original captures were obscured
by the maintainer. Keep future captures free of credentials, personal information,
internal endpoints and configuration values.

## Verification performance chart

The three elapsed wall times and verification storage come from the
[production measurement record](../verification-performance.md#production-measurements-2027-01-01)
and [project status](../STATUS.md). The chart uses a logarithmic time axis to show
both optimized measurements clearly while preserving the original values in labels.
The comparison represents observed production report timings across the V12 rollout.

## Equity curve source

[`data/equity-btc-eur-h1-2025.csv`](data/equity-btc-eur-h1-2025.csv) contains actual
hourly equity observations exported from the local PostgreSQL database for the
completed historical experiment `MR-H1-5`, run ID
`1d0bfe5f-ed62-4e43-9093-fb695325ee19`. The run used Coinbase BTC-EUR hourly candles,
a 5% drop threshold, EUR 10,000 initial capital, 0.1% fee and 0.1% slippage per
execution. See the [experiment log](../experiments/2025-mean-reversion.md) for
configuration, build/data hashes and interpretation.

The CSV contains 4,344 consecutive UTC Unix timestamps (seconds), one per completed
hour from January 1, 2025 01:00 UTC through July 1, 2025 00:00 UTC, with equity in EUR
rounded to 12 decimal places. The chart adds the documented initial capital at the
start of the run. The exported values were retrieved read-only using:

```sql
COPY (
    SELECT extract(epoch FROM time)::bigint AS unix_seconds,
           equity::numeric(38,12) AS equity_eur
    FROM simulation_equity
    WHERE run_id = '1d0bfe5f-ed62-4e43-9093-fb695325ee19'
    ORDER BY time
) TO STDOUT WITH (FORMAT CSV, HEADER TRUE);
```

The stored final equity is EUR 10,233.796764704447079920957006, return approximately
2.33797%, maximum close-to-close drawdown approximately 2.14471%. The run contains
22 closed positions. The chart preserves each hourly observation and uses the
persisted result for the drawdown label. The exported series contains no account
credentials or personal data.

## Regenerate charts

From the repository root, run:

```powershell
node docs/images/render-showcase.mjs
```

The script uses Node.js built-in modules and the checked-in source data. It requires
no additional packages, live provider requests, database connection or simulation
rerun. Review the SVGs and the source measurements before changing them.
