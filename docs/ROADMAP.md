# Candle Forge – Project Goals and Roadmap

## 1. Project Vision

Candle Forge is an experimental quantitative research platform built with .NET and PostgreSQL.

The long-term objective is to investigate historical market behavior, discover recurring patterns, simulate trading strategies, and evaluate their performance across different instruments and market conditions.

The project is intended for educational purposes, software engineering practice, and simulated trading. No real-money trading is planned.

## 2. Current Priority – Reliable Historical Market Data

The immediate goal is to establish a reliable, continuously maintained historical market database.

Data quality, completeness, consistency, and reproducibility take priority over strategy development.

### Existing baseline and next target provider

The repository already imports Coinbase candles into PostgreSQL and includes console
simulations, reports, an API and React authentication. Preserve these working foundations.
The Binance historical-data pipeline is deployed for BTCUSDT; centralized multi-series maintenance is in progress.
See [current implementation status](STATUS.md) for completed and unverified work.

Use Binance Spot as the next target provider for the historical-data infrastructure.
Binance monthly/daily archive import, bounded bulk persistence, source-aware resume
and shared per-series writer protection are implemented alongside Coinbase. Do not relabel
existing candles, change historical simulation provenance or silently replace legacy
command behavior. Instruments, quote assets and datasets remain provider-specific.

- Historical monthly ZIP archives for bulk imports.
- Daily ZIP archives for recent historical data.
- REST API for incremental synchronization.
- REST API for repairing missing candles.
- Validate archive checksums when available.
- Handle the timestamp precision change from milliseconds to microseconds in Binance Spot archives starting January 2025.

Verify provider behavior against the official [Binance public-data specification](https://github.com/binance/binance-public-data)
and [Spot REST API documentation](https://github.com/binance/binance-spot-api-docs/blob/master/rest-api.md)
when implementing each adapter. Archive and REST timestamp units must be handled explicitly.

### Initial instruments

- BTCUSDT
- ETHUSDT
- SOLUSDT
- XRPUSDT
- ADAUSDT
- DOGEUSDT
- BNBUSDT
- LINKUSDT
- LTCUSDT
- AVAXUSDT

Keep instruments configurable without requiring code changes.

Import the complete available history for each configured instrument.

### Candle resolution

Use one-minute candles as the primary historical dataset.

Support future aggregation into:

- 5 minutes
- 15 minutes
- 30 minutes
- 1 hour
- 4 hours
- 1 day

Only aggregate complete and validated source intervals.

## 3. Import and Synchronization

The following console operations are implemented for the historical-data pipeline.
Preserve their compatibility as centralized series maintenance and scheduling evolve.

| Command | Responsibility |
| --- | --- |
| `import` | Initial historical bulk import |
| `sync` | Incremental synchronization |
| `verify` | Historical data validation |
| `repair` | Recovery of missing or invalid data |
| `status` | Display import progress and data quality |

Requirements:

- Idempotent imports.
- Resumable imports using persistent checkpoints.
- Bounded memory consumption.
- Efficient PostgreSQL bulk operations.
- Configurable instruments and time ranges.
- Protection against overlapping import processes.
- Graceful cancellation.
- Automatic recovery from transient failures.
- Respect provider rate limits.
- Exclude incomplete candles.
- Support synchronization after extended downtime.

## 4. Data Quality and Integrity

Implement automated validation for:

- Missing candles.
- Duplicate candles.
- Invalid OHLC relationships.
- Negative trading volumes.
- Incorrect timestamps.
- Unexpected interval boundaries.
- Incomplete candles.
- Corrupted archives.
- Conflicting historical records.

Never silently fabricate missing market data.

Provide data quality reports containing:

- Instrument.
- Provider.
- Earliest available candle.
- Latest completed candle.
- Expected candle count.
- Actual candle count.
- Missing candle count.
- Invalid candle count.
- Completeness percentage.
- Last successful synchronization.
- Unresolved data gaps.

Account for instrument listing dates, delisting dates, exchange outages, and trading calendars when determining expected coverage.

## 5. Deployment and Automation

The initial production environment is an existing Ubuntu Linux VPS.

Hardware and database:

- 4 vCPUs
- 8 GB RAM
- PostgreSQL

Support automated execution through systemd timers or cron jobs.

Suggested schedule:

| Operation | Frequency |
| --- | --- |
| Incremental synchronization | Every 5 minutes |
| Data verification | Daily |
| Data repair | Daily |
| Data quality report | Daily |

The system should operate unattended and recover automatically after application or server restarts.

## 6. Future Market Data Providers

Keep provider-specific implementations isolated within infrastructure adapters.

Future extensions may include:

- Additional cryptocurrency exchanges.
- Historical US stock market data through Alpaca.
- European stock markets.
- ETFs and market indices.

Consider trading sessions, holidays, time zones, dividends, stock splits, and historical price adjustments when implementing equity support.

## 7. Future Backtesting Extensions

A reproducible long-only simulation engine, breakout/mean-reversion strategies,
execution assumptions and persisted results already exist. This milestone concerns
extensions to that baseline, not a replacement engine. Preserve existing strategy
versions and simulation snapshots while prioritizing milestones 1–8.

Support multiple independent simulation configurations and interchangeable trading strategies.

Potential strategies:

- Moving Average Crossover
- RSI
- Mean Reversion
- Trend Following
- Breakout
- Momentum
- Volatility-based strategies

Simulation parameters may include:

- Initial capital.
- Position sizing.
- Trading fees.
- Slippage.
- Execution latency.
- Stop loss.
- Take profit.
- Maximum holding time.
- Entry and exit conditions.

Ensure deterministic and reproducible simulation results.

Support parallel execution with configurable resource limits.

## 8. Future Research and Pattern Detection

Investigate historical market behavior independently of predefined trading strategies.

Potential research questions:

- What happens after a significant price decline?
- What happens after consecutive bearish or bullish candles?
- How does abnormal trading volume affect subsequent returns?
- How do different market regimes affect strategy performance?
- Which patterns remain consistent across multiple instruments?
- How sensitive are strategies to execution delays and transaction costs?

Support statistical analysis, feature engineering, conditional returns, event studies, and eventually machine learning.

Prevent look-ahead bias, overfitting, survivorship bias, and misleading conclusions caused by excessive parameter optimization.

## 9. Future Report Comparison

Console trade reports and buy-and-hold comparisons already exist. Cross-run ranking,
additional metrics and systematic comparison remain future work.

Automatically compare simulation results using metrics such as:

- Net return.
- Maximum drawdown.
- Profit factor.
- Win rate.
- Sharpe ratio.
- Expectancy.
- Trading costs.
- Consecutive losses.
- Buy-and-hold performance.
- Stability across instruments.
- Stability across market conditions.
- Parameter sensitivity.

Support configurable scoring, Pareto analysis, out-of-sample validation, and walk-forward analysis.

Prefer robust strategies that perform consistently across previously unseen datasets.

## 10. Future AI and LLM Integration

Explore integrating an LLM through the OpenAI API, Azure OpenAI, or a local model.

Potential capabilities:

- Natural language interaction with simulation results.
- Automated report interpretation.
- Identification of strengths and weaknesses.
- Research hypothesis generation.
- Suggestions for additional experiments.
- Controlled function calling.
- AI-assisted simulation configuration.

Keep mathematical calculations, statistical evaluation, and simulation execution within deterministic application code.

Implement configurable AI spending limits and usage monitoring.

## 11. Future Azure Integration

Use Candle Forge as a practical learning environment for cloud engineering.

Potential technologies:

- Azure Container Apps Jobs
- Azure Blob Storage
- Azure Service Bus
- Azure Key Vault
- Azure Application Insights
- Azure Monitor
- Bicep
- GitHub Actions

Keep local execution fully supported and minimize operational costs.

## 12. Development Roadmap

See the [implementation roadmap](IMPLEMENTATION-ROADMAP.md) for the current
GitHub issue delivery phases, priorities and dependencies.

| Priority | Milestone | Existing baseline and remaining scope |
| --- | --- | --- |
| 1 | PostgreSQL data model | V1–V12 deployed; V13 registry and maintenance metadata locally verified, rollout pending |
| 2 | Historical Binance archive import | Full BTCUSDT history imported in production; multi-series rollout pending |
| 3 | Incremental REST API synchronization | Completed-tail Binance REST sync implemented and running for BTCUSDT |
| 4 | Persistent checkpoints and recovery | Atomic checkpoints, source-record replay and shared writer protection implemented |
| 5 | Automated data validation | Persisted verification and incremental verification facts deployed; coverage exceptions retained |
| 6 | Automatic gap repair | Bounded REST repair and re-verification implemented; unresolved gaps remain explicit |
| 7 | Linux deployment and scheduling | Four legacy timers enabled in production; centralized multi-series scheduling tooling (#63) implemented, live cutover pending |
| 8 | Data quality reporting | Series-wide coverage, freshness and sync outcome reports deployed; incremental verification verified |
| 9 | Candle aggregation | Not implemented |
| 10 | Market data providers and WebSockets | Coinbase and Binance baseline; streaming and additional providers deferred |
| 11 | Backtesting extensions | Existing engine retained; indicators, execution realism and trade ledger deferred |
| 12 | Parallel simulations and analytical performance | Deferred |
| 13 | Performance reports and comparison | Existing reports retained; cross-run evaluation and tax-aware reporting/archive deferred |
| 14 | Statistical pattern detection and feature foundations | Deferred |
| 15 | Admin business interface | React/API authentication exists; import, simulation and report screens deferred |
| 16 | LLM integration | Deferred |
| 17 | Machine learning experiments | Deferred |

The priority numbers define milestone scope, not a strict implementation dependency
order. Design and deliver checkpoint consistency with the first archive-import slice,
before enabling incremental synchronization or unattended jobs. See the
[prioritized Binance backlog](binance-backlog.md) for small tasks, dependencies and
acceptance criteria. No Binance task is marked implemented merely by appearing there.

## Deferred development backlog by milestone

These work packages extend the numbered milestones above. Schedule them after the
current historical-data phase and the applicable prerequisites. Evaluate libraries
with representative proofs of concept, comparing compatibility, licensing, maintenance,
security, correctness, performance and integration cost. Record significant adoption
decisions through the ADR process.

### Milestone 9 – Validated candle aggregation

Deliver #59 after gap/interruption semantics in #56. Use UTC-aligned, complete and
validated source intervals with provenance and incremental refresh. Five-minute
aggregation is a prerequisite for the initial ML experiments; higher resolutions
support multi-timeframe features. See the [implementation roadmap](IMPLEMENTATION-ROADMAP.md#phase-3--data-quality-and-simulation-foundation-p3).

### Milestone 10 – Market data providers and WebSockets

Evaluate CryptoExchange.Net, Binance.Net and Kraken.Net when extending provider
adapters. Compare typed REST and streaming clients with existing implementations;
retain archive support, provider identity and Infrastructure boundaries.

Evaluate Binance Spot closed-kline streams for near-real-time ingestion after
centralized maintenance (#63) is stable. Compare latency, REST request savings,
completeness, reliability and resource use on the VPS against scheduled REST sync.
Handle heartbeats, reconnects, subscription limits, duplicate/out-of-order updates
and incomplete candles; recover missed intervals through REST backfill using existing
checkpoints, verification and repair. Test disconnects and extended downtime. Verify
current behavior against the [Binance Spot WebSocket documentation](https://github.com/binance/binance-spot-api-docs/blob/master/web-socket-streams.md).
Browser job progress remains under milestone 15 (#91, SignalR).

### Milestone 11 – Backtesting, execution and auditable trade ledger

Preserve the existing strategy versions and run-owned snapshots. Evaluate
Skender.Stock.Indicators (Stock Indicators for .NET) for technical indicators with
representative OHLCV fixtures, checking correctness, performance, warm-up, gaps,
precision, versioning and look-ahead bias. Complete gap-aware simulation behavior
(#56) before expanding execution assumptions.

The V3 simulation schema already retains run/provider/instrument, strategy version
and configuration, order status/reason, execution UTC time, side, quantity, price and
fee. Completion is atomic through the simulation store. Trade reporting matches entry
and exit lots using FIFO, including partial exits and proportional fee allocation.
The current fill key allows one execution per order and FIFO scope is one run.

Extend the existing contracts in the following independently verifiable slices:

- **Execution identity:** immutable `TradeLedgerEntry` record, stable internal
  execution ID, order/decision links and independent fills with deterministic ordering.
  Use required fields and typed `TradeSide`/`MarketType`, explicit simulated/paper
  execution mode, provider, base/quote/fee asset and portfolio/account context.
  If real transactions are separately authorized later, retain exchange order/trade
  IDs and enforce provider-specific uniqueness scope (market/account as applicable).
  Keep simulation IDs run-scoped. Validate values and UTC timestamps; prevent duplicates
  across retries and interrupted writes. Keep legacy unavailable fields explicit.
- **Amounts and valuation:** preserve decimal quantity, price, gross quote amount
  (`Quantity * Price`), fee amount/asset and execution time. Store immutable
  `EurConversionRate` for each order and independent `QuoteToEurRate` and `FeeToEurRate`
  snapshots for each fill, expressed as EUR per currency unit. Retain source pair,
  market, effective UTC time, observation precision, rate evidence, conversion legs,
  method and fallback policy; distinguish observed from estimated rates. Use rates
  available as of the simulated decision/execution; allow a separate versioned tax
  valuation method if permitted (e.g. consistent daily rates). EUR rates equal 1;
  missing values stay unknown, and stablecoins can deviate from their reference currency.
  Compute `GrossValueEur = TotalQuoteAmount * QuoteToEurRate` and
  `FeeValueEur = FeeAmount * FeeToEurRate`. Retain full precision, evaluate four-decimal
  `MidpointRounding.AwayFromZero` for reporting and version rounding rules. For
  qualifying spot trades, evaluate `NetTaxRelevantEur` as gross plus acquisition fees
  on buys or gross minus disposal fees on sells; handle third-asset fees/rebates without
  double counting. Test distinct partial-fill rates, zero fees, midpoint rounding,
  aggregation and reconciliation.
- **Audit trail and asset movements:** preserve original immutable execution facts,
  valuations, source references and recorded-at UTC time. Use linked append-only
  corrections with actor/time/reason and original versus revised values. Model both
  legs of swaps (including stablecoin disposals), fiat movement, internal transfers,
  network fees and third-asset fee movements. Preserve acquisition date and cost basis
  across matched own-wallet transfers; retain evidence for opening lots and distinguish
  unknown basis/date from genuine zero-cost acquisitions. Record wallet/account,
  source/destination, network, token contract and transaction hash where applicable.
  Evaluate staking/lending, airdrops, forks, gifts, mining and cashback as separately
  supported event types; flag unsupported events. Keep portfolios isolated and
  preserve legacy snapshots without inventing rates, currencies or exchange IDs.
- **Execution realism:** extend deterministic portfolio/risk and execution rules for
  overlapping signals, cooldowns, available capital, position limits, exposure and
  cross-instrument correlation, minimum quantity/notional, tick sizes, liquidity,
  spread, latency and rejected/partial fills. Persist assumptions and verify behavior
  under interruptions, missing candles and abrupt price moves. Reuse these contracts
  in later ML experiments.

Acceptance criteria: test partial fills/exits, same-timestamp ordering, replay,
legacy runs, EUR and third-asset fees, missing rates, valuation precision, swaps and
transfers. Reconcile execution amounts and asset movements; reproduce the original
facts after corrections. Real-money or leveraged trading requires separate explicit
feature authorization.

### Milestone 12 – Parallel simulations and analytical performance

Evaluate bounded parallel simulation execution and shared read-only analytical data
access. Measure the effect on critical market-data maintenance; define CPU/memory and
concurrency limits. Evaluate DuckDB.NET for analytical queries and bulk loading of
large candle/trade datasets or read-only Parquet exports, comparing query time, export
cost and memory against PostgreSQL. Consider TimescaleDB partitioning, compression and
continuous aggregates only if PostgreSQL benchmarks identify a bottleneck; evaluate
SQLite for concrete portable/offline needs. Compare migration, operational and
concurrency costs. PostgreSQL remains the primary database. The selected analytical
approach can support milestone 13 reports and milestone 14 research.

### Milestone 13 – Performance comparison and tax-aware reporting

Build on milestone 11 execution/ledger contracts and the existing reports. Use the
metrics in section 9 and compare after-cost portfolio results under consistent
execution assumptions; include signal count/coverage, turnover, expected net value,
tail loss, capacity and sensitivity to fees, slippage, delayed entry and data gaps.
Reuse this comparison contract in milestone 17.

#### German tax rules and lot accounting

Evaluate hypothetical after-tax performance with explicit personal assumptions,
versioned jurisdiction/tax-year rules and separate private/business and product
classification (including sections 23 and 20 EStG where applicable). Use
[section 23(3) EStG](https://www.gesetze-im-internet.de/estg/__23.html) and the
[BMF guidance of 6 March 2025 on crypto-assets](https://www.bundesfinanzministerium.de/Content/DE/Downloads/BMF_Schreiben/Steuerarten/Einkommensteuer/2025-03-06-einzelfragen-kryptowerte.html)
(particularly paragraphs 43, 58, 61–62, 87–102) as references. Recheck effective
rules and the [2026 draft crypto tax reform](https://www.bundesfinanzministerium.de/Content/DE/Gesetzestexte/Gesetze_Gesetzesvorhaben/Abteilungen/Abteilung_IV/21_Legislaturperiode/2026-09-30-Reform-Besteuerung-Kryptowerte-PV/0-Gesetz.html)
before implementation. Under the documented section 23 baseline, the EUR 1,000 annual
exemption threshold applies across qualifying private disposals; at exactly EUR 1,000
or above the whole qualifying annual gain is generally taxable. Evaluate the one-year
holding-period rule for typical private spot crypto and account for external activity.
Actual tax reporting requires authorized actual transaction records; simulated results
remain hypothetical and isolated.

- Extend FIFO lot matching for EUR basis, disposal proceeds, fee allocations, realized
  gain/loss, holding period and residual balances. Evaluate individual identification,
  permitted FIFO/average-cost methods and wallet/account/asset scope. Retain selected
  method history and evidence for permitted changes, stable lot links and tax-rule
  versions. Consider indexes by portfolio/account, asset, UTC time and execution ID.
- Preserve lots from earlier years; reconcile opening balance + inflows - outflows =
  closing balance per asset/account, including fees. Flag unmatched transfers,
  incomplete opening lots, unexplained balances and duplicate cross-source events.
  Use applicable tax calendar/time zone, leap-year and daylight-saving rules.
- Provide annual reports with scope, generation timestamp, dataset revision,
  rule/method version, opening/closing holdings, realized gains/losses by category and
  holding period, tax-exempt disposals, eligible loss carryovers/external gains/losses,
  fees and valuation/reconciliation gaps. Separate unrealized values and excluded or
  unsupported events. Report pre-tax and estimated after-tax outcomes. Support report
  closing, late records and amended reports with traceable differences.

#### Evidence, monthly archives, recovery and GoBD

- Retain original statements/exports or authorized read-only transaction responses,
  source hashes, import batches and coverage, mappings to ledger/lot entries and rate
  evidence. Provide machine-readable CSV/JSON and human-readable summaries traceable
  to individual records. Flag unresolved findings before finalization; avoid retaining
  credentials or private keys in evidence.
- Schedule a monthly CSV export of the preceding completed tax-calendar month,
  including executions, movements, valuations, lot links and corrections. Use a
  versioned schema, invariant decimal/time formatting and consistent snapshot
  boundaries. Include scope, date range, record counts, revision and SHA-256 checksums
  in a manifest. Publish verified complete artifacts; retries are idempotent and late
  corrections produce new revisions with earlier exports retained.
- Back up archives, source evidence and the database to separately protected storage
  with encryption, access controls, retention and tamper-resistant versioning. Verify
  hashes after copying, monitor failures and automate periodic isolated restoration
  drills. Verify hashes, parse/import and reconcile counts, lot links, balances and
  EUR totals, and reproduce a historical report from restored database data. Persist
  drill outcomes and flag missing, corrupt or unrecoverable artifacts.
- Assess applicable GoBD requirements using relevant BMF guidance, including the
  [14 July 2025 amendment](https://www.bundesfinanzministerium.de/Content/DE/Downloads/BMF_Schreiben/Weitere_Steuerthemen/Abgabenordnung/2025-07-14-GoBD-2-aenderung.html).
  Evaluate completeness, accuracy, timely/orderly recording, traceability, immutability,
  original electronic retention, attributable corrections, role-based access, internal
  controls, security, machine-readable exports/audit access and versioned procedure
  documentation. Determine legally applicable retention periods and verify controls
  before claiming conformity. Reuse scheduled job and monitoring foundations from #63/#91.

Acceptance criteria: deterministic lots across partial fills, years, wallets, swaps,
third-asset fees and duplicate imports; test threshold/holding-period boundaries,
unknown versus zero basis, missing rates and unsupported events. Reconcile annual
reports and independently reproduce them from preserved data, methods and valuations.
Test same-snapshot exports, revised corrections, interruption/corruption detection,
backup recovery and reviewed applicability/control documentation.

### Milestone 14 – Statistical research and feature foundations

Build reusable conditional-return and event-study tools for the section 8 research
questions, with market regime, listing history and coverage awareness. Compare
simple hypotheses across instruments and horizons, use point-in-time sampling,
record exclusions and control selection/survivorship/overfitting bias. Develop
versioned reusable feature calculations for later predictive modeling, informed by
milestones 9 and 11. Evaluate multi-timeframe, volatility, volume and market-relative
features; require historically timestamped data before introducing external signals.
Use milestone 12 analytics if justified and milestone 13 comparison contracts.

### Milestone 15 – Admin platform

Deliver the existing issue sequence for styling, dashboard foundation, durable jobs,
REST API and SignalR progress, browser simulation launch/list/report workflows in the
[implementation roadmap](IMPLEMENTATION-ROADMAP.md). Later tax and model reports can
reuse these job, authorization and presentation foundations as their backend contracts
become available.

### Milestone 17 – Predictive modeling experiments

Prerequisites: validated aggregation (9/#59), gap-aware and reproducible execution
(11/#56), resource-aware analytics (12 where needed), comparisons (13) and statistical
research foundations (14). Evaluate ML.NET (Microsoft.ML) and LightGBM
(Microsoft.ML.LightGbm) through simulated or paper execution.

- **Target/labels:** compare binary profitable long-entry classification with
  regression/alternative targets and simple baselines. Start with configurable
  three-candle (15-minute) horizon, e.g. +0.5% take-profit/-0.25% stop-loss with
  both-side fees, slippage and latency. Triple-barrier labeling uses expiration and
  next-available realistic execution after signals. Handle incomplete horizons, gaps
  and candles touching both barriers; resolve with finer validated data or conservatively
  classify ambiguity. Do not infer intrabar sequence from OHLC.
- **Features:** shared deterministic versioned extractor across training/inference.
  Evaluate returns (1/3 candles), RSI(14), EMA(50) distance, ATR(14)/price, relative
  volume (20-bar baseline), candle body/range, cyclic UTC time, multi-timeframe trends
  (15m/1h/4h), realized volatility, liquidity proxies and BTC-relative returns. Use
  only completed available observations and point-in-time cross-market joins.
  Document lags, lookback, scaling, warm-up, missing data and zero denominators;
  convert decimal market values to model float at the ML boundary. Fit learned
  preprocessing on training data only; keep features and future labels separate.
  Order book, spreads, funding, open interest and news require their own historical
  datasets and applicable scope. Evaluate feature importance, holdout permutation
  tests and ablation without assuming causality.
- **Validation:** chronological training/validation/untouched final test windows,
  purging/embargo of overlapping label horizons, rolling/expanding walk-forward,
  as-of listings/delistings and coverage/selection checks. Evaluate different horizons,
  market regimes, per-instrument/shared models and held-out instruments/providers.
  Tune only on eligible training/validation data. Compare class weights/sampling on
  training windows only, retaining natural test frequencies. Report class balance,
  positive precision, recall, PR-AUC, ROC-AUC, calibration/Brier score, confidence buckets,
  sample counts and uncertainty bands (e.g. time-block bootstrap). Fit calibration on
  eligible held-out data, test abstention and tune confidence thresholds (e.g. 0.65–0.68)
  on validation data. Compare no-trade, buy-and-hold, existing strategies and simple
  logistic/tree baselines using the portfolio metrics and stress tests in milestones
  11 and 13. Account for multiple trials (e.g. deflated Sharpe where justified) and
  test seed/parameter sensitivity. Example thresholds are experiment inputs.
- **Experiment tracking and training:** record hypotheses and all successful/failed
  trials, data snapshots/hashes/coverage/exclusions, feature/label schemas, preprocessing,
  split bounds, code/dependency versions, parameters, seeds, training time, metrics
  and model artifact checksum. Evaluate bounded batch training with conservative
  LightGBM settings (e.g. 15 leaves, 50 minimum samples/leaf, learning rate 0.05,
  200 iterations). Test scheduled retraining every four weeks over trailing 6–12 month
  windows, with resource limits separate from critical maintenance. Measure runtime,
  memory and artifact sizes. Version promotion gates and retain prior model artifacts
  for rollback; reject candidates failing validation criteria.
- **Inference and monitoring:** use versioned model artifacts (e.g. ML.NET ZIP) and
  evaluate thread-safe scoring (PredictionEnginePool where applicable). Score each
  new completed five-minute candle once using training feature contracts. Persist
  feature snapshot/hash, signal timestamp, probability/score, threshold, model version,
  reason and execution result on the run. Reject incomplete/stale/incompatible inputs;
  keep predictions separate from deterministic portfolio/execution rules. Evaluate
  bounded shadow/paper scoring against active baseline before promotion. Monitor
  feature distribution, missingness, confidence/signal rates, outcome drift after
  label maturity, after-cost outcomes and latency. Log scoring failures and stop new
  simulated signals when required data/model gates fail.

Acceptance criteria: deterministic as-of feature/label fixtures, leakage-free split
boundaries, training/inference parity, reproducible artifact-based scoring, independent
holdout and regime-level results with sample sizes/uncertainty, portfolio reconciliation
and robustness under execution/data stress, retraining failure recovery and evidence
for promotion or rollback.

## 13. Instructions for Codex

Review the existing repository, architecture, README, AGENTS.md, and implementation before proposing changes.

- Identify already implemented capabilities.
- Identify missing capabilities and technical risks.
- Preserve existing architectural decisions where appropriate.
- Break milestones into small, independently verifiable tasks.
- Define acceptance criteria for each task.
- Keep documentation and project status current.
- Avoid speculative abstractions and premature optimization.
- Follow the existing AGENTS.md instructions.

**Focus exclusively on milestones 1–8 for the current development phase.**

Future milestones describe the intended project direction and should guide architectural decisions. Do not implement them prematurely.

Maintain the [implementation status](STATUS.md) and [historical-data backlog](binance-backlog.md)
as work progresses. Start with the first unfinished task whose dependencies are satisfied.
