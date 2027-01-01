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
They do not establish that the unattended historical-data pipeline described below exists.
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

Provide independent console commands for the following target operations. Only the
existing Coinbase `import`, explicit Binance archive import and completed-tail `sync`
commands are implemented today; preserve their compatibility when adding the remaining operations.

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
| 1 | PostgreSQL data model | V1–V4 and provider-aware contracts exist, including source provenance/recovery storage |
| 2 | Historical Binance archive import | Bounded monthly/daily archive CLI and local end-to-end fixtures exist; live/full-history verification remains pending |
| 3 | Incremental REST API synchronization | Not implemented; Coinbase range imports are not automatic synchronization |
| 4 | Persistent checkpoints and recovery | Atomic checkpoints and source-record replay resume exist for Binance; unattended restart scheduling remains pending |
| 5 | Automated data validation | Import-time OHLC, range and duplicate checks exist; persisted-data verification does not |
| 6 | Automatic gap repair | Not implemented |
| 7 | Linux deployment and scheduling | Jenkins web deployment exists; unattended market-data jobs do not |
| 8 | Data quality reporting | Per-import missing counts exist; series-wide coverage and freshness reports do not |
| 9 | Candle aggregation | Not implemented |
| 10 | Additional market data providers | Coinbase baseline retained; providers beyond Binance/Coinbase deferred |
| 11 | Backtesting extensions | Existing engine retained; new strategies/execution features deferred |
| 12 | Parallel simulations | Deferred |
| 13 | Performance reports and comparison | Existing trade reports retained; cross-run evaluation deferred |
| 14 | Statistical pattern detection | Deferred |
| 15 | Admin business interface | React/API authentication exists; import, simulation and report screens deferred |
| 16 | LLM integration | Deferred |
| 17 | Machine learning experiments | Deferred |

The priority numbers define milestone scope, not a strict implementation dependency
order. Design and deliver checkpoint consistency with the first archive-import slice,
before enabling incremental synchronization or unattended jobs. See the
[prioritized Binance backlog](binance-backlog.md) for small tasks, dependencies and
acceptance criteria. No Binance task is marked implemented merely by appearing there.

## Deferred backlog – tax-aware simulation and live market data

Evaluate after the current historical market data infrastructure phase.

### German tax-aware simulation and reporting

- Evaluate optional after-tax returns for simulated private crypto disposals in Germany, including realized gains, eligible losses, acquisition costs, fees, holding periods and EUR conversion.
- Under [section 23(3) EStG](https://www.gesetze-im-internet.de/estg/__23.html), the annual exemption threshold is EUR 1,000 across qualifying private disposals. At exactly EUR 1,000 or above, the entire qualifying annual gain is generally taxable. Account for external qualifying gains and losses and the one-year holding-period rule for typical privately held spot crypto.
- Persist an immutable EUR conversion snapshot for every order and each execution fill, including partial fills. Store `EurConversionRate` as a decimal number of EUR per unit of quote currency (for example USDT), the currency pair, effective UTC timestamp, rate source and valuation method. Record executed amounts and fee currency valuations in EUR using the applicable execution-time rates.
- Resolve historical rates as of the relevant order or execution timestamp without using future data. Preserve original rates and EUR values when source prices change, report missing rates explicitly, and retain append-only correction records with provenance if required. Test partial fills at different rates, EUR-quoted orders (rate 1), USDT/EUR deviations, rounding and reproducibility. Validate German tax valuation and documentation requirements before implementation.
- Version assumptions by jurisdiction and tax year, validate applicable rules before implementation, and test threshold and holding-period boundaries. Report pre-tax and estimated after-tax performance with explicit assumptions.

### Auditable trade ledger and tax documentation (milestones 11 and 13)

The V3 simulation schema already persists provider and instrument through the run,
run and decision identifiers, strategy version and configuration, execution assumptions,
order status and reason, execution UTC time, side, numeric price, quantity and fee.
Completed runs are finalized atomically and cannot be finalized again through the
simulation store. The existing trade report matches entry/exit lots using FIFO,
including partial exits and proportional fee allocation. Its FIFO scope is one
simulation run, and the current fill key permits one execution per order.

Evaluate the following extensions while preserving existing run snapshots and reports.

- **Trade identity and scope:** assign an immutable internal execution ID, retain order
  and decision links, and support multiple fills per order with stable execution
  ordering. Explicitly identify simulation/paper mode, provider, market type, base
  asset, quote asset and fee asset. If real executions are separately authorized in
  the future, retain exchange order/trade IDs and account context. Verify each
  provider's ID uniqueness scope (including market and account where applicable)
  and enforce it for idempotent imports. Simulated IDs remain internal and run-scoped.
- **Amounts:** retain exact execution quantity, price, gross quote amount, fee amount
  and fee currency, including fees charged in a third asset. Persist the separate
  `QuoteToEurRate` and `FeeToEurRate` snapshots, gross EUR value and fee EUR value,
  with valuation timestamps, source and method. Reconcile amounts to the original
  quote and fee assets and document precision and rounding. Missing rates or amounts
  must remain explicit rather than defaulting to zero or one.
- **Domain contract and valuation rules:** evaluate an immutable `TradeLedgerEntry`
  record with required fields for new executions, typed `TradeSide` and `MarketType`
  values, and an explicitly required execution mode to avoid classifying a simulation
  as a real trade by default. Validate enum values, UTC execution timestamps, positive
  quantities/prices/rates and nonnegative fees at the boundary. Centralize decimal
  calculations: `TotalQuoteAmount = Quantity * Price`, `GrossValueEur =
  TotalQuoteAmount * QuoteToEurRate`, and `FeeValueEur = FeeAmount * FeeToEurRate`.
  Evaluate rounding EUR values to four decimal places with `MidpointRounding.AwayFromZero`
  as a candidate reporting policy, retaining full-precision values and versioning the
  chosen calculation/rounding policy to avoid cumulative discrepancies. For qualifying
  spot disposals, evaluate `NetTaxRelevantEur` as gross EUR plus applicable acquisition
  fees on buys and gross EUR minus applicable disposal fees on sells. Keep the
  existing fee allocation logic and ensure fees in other assets and rebates are
  accounted for without double counting. Test both sides, zero fees, midpoint rounding,
  partial fills and aggregation before/after rounding. Evaluate German tax
  classification for spot and derivatives under the applicable tax-year rules,
  including sections 23 and 20 EStG where relevant, with product-specific treatment
  before calculating taxes.
- **Audit trail:** retain immutable execution facts and original valuation evidence,
  recorded-at UTC time, source record reference and optional integrity hash. Make
  corrections through linked append-only records, preserve provenance and distinguish
  original from corrected figures. Prevent duplicate writes and test replay and
  interrupted persistence. Keep existing historical data intact; identify unavailable
  legacy fields without inventing exchange IDs, rates or currencies.
- **Cost basis and reports:** extend the FIFO lot model for EUR acquisition costs,
  disposal proceeds, fee allocations, holding periods, realized gain/loss and open
  balances. Evaluate supported identification methods and tax-year-specific rules,
  including crypto-to-crypto exchanges, fee-asset disposals, transfers between
  accounts/wallets, and relevant external activity. Record stable lot matches and
  tax-rule versions; evaluate indexes by portfolio/account, asset, UTC time and
  execution ID. Keep independent simulations isolated from one another.
- **Export and validation:** provide a reproducible annual EUR transaction and lot
  report with source references, realized results, fees, valuation gaps and correction
  history. Evaluate CSV export, retention, reconciliation against source records and
  applicable German tax documentation requirements before implementation. Distinguish
  SPOT and FUTURES for future tax classification; leveraged or real-money trading
  requires its own explicitly authorized feature.

Acceptance criteria include deterministic tax-lot matching across partial fills and
exits, same-timestamp fills, fee currencies, repeat imports, missing rates, year
boundaries and legacy runs. Confirm the ledger reconciles to the underlying execution
and portfolio records and that reports reproduce from preserved valuation snapshots.

### Complete tax history, reconciliation and evidence (milestones 11 and 13)

Use the [BMF guidance of 6 March 2025 on crypto-assets](https://www.bundesfinanzministerium.de/Content/DE/Downloads/BMF_Schreiben/Steuerarten/Einkommensteuer/2025-03-06-einzelfragen-kryptowerte.html)
(particularly paragraphs 43, 58, 61–62, 87–102) as a reference for the evaluation.
Recheck the law, guidance and effective dates for each supported tax year before
implementation, including the status of the [2026 draft crypto tax reform](https://www.bundesfinanzministerium.de/Content/DE/Gesetzestexte/Gesetze_Gesetzesvorhaben/Abteilungen/Abteilung_IV/21_Legislaturperiode/2026-09-30-Reform-Besteuerung-Kryptowerte-PV/0-Gesetz.html).
Maintain effective-dated tax profiles and distinguish private and business holdings.
Actual tax reporting requires authorized actual transaction records; simulation
reports remain hypothetical and use independent portfolios.

- **Complete asset movements:** evaluate a ledger of asset movements covering both
  legs of swaps (including stablecoin disposals), fiat deposits and withdrawals,
  internal transfers, network fees and third-asset fee movements. Preserve original
  acquisition date and cost basis across matched own-wallet transfers. For imported
  historical portfolios, retain original opening lots and their evidence; distinguish
  unknown basis/date from genuine zero-cost acquisitions. Record source/destination
  account or wallet, network, token contract and transaction hash where applicable.
  Allow explicit classification of staking/lending rewards, airdrops, forks, gifts,
  mining, cashback and other non-trade events if supported later; flag unsupported
  events so a tax report cannot silently omit them.
- **Wallet-level inventory and method history:** evaluate wallet/account and asset
  identity as the lot-matching scope, individual identification and permitted FIFO
  or average-cost methods under the applicable rules. Record the selected method,
  effective dates and evidence supporting any permitted change. Preserve acquisition
  lots from earlier calendar years, residual units, original EUR basis and holding
  periods. Reconcile opening balance + inflows - outflows = closing balance per
  asset/account against source statements, including fees. Flag unmatched transfers,
  missing opening lots, unexplained balances and duplicate cross-source events.
- **Valuation and calendar:** document source pair, exchange/market, observation time,
  publication precision, source artifact and any intermediate conversion rates (e.g.
  USDT/USD and USD/EUR) for each valuation. Define a consistent rate-source and fallback
  hierarchy, distinguish observed from estimated rates, and preserve the original
  rate evidence. Evaluate permitted daily-rate valuation versus execution-time pricing
  for tax reporting independently of simulation look-ahead constraints. Keep UTC
  instants and define the applicable tax calendar/time zone, including year-end and
  holding-period calculations across leap years and daylight-saving transitions.
- **Annual tax report completeness:** record tax-year and taxpayer/portfolio scope,
  report generation UTC timestamp, rule/method version, dataset revision, opening and
  closing holdings, realized gains/losses by applicable income category and holding
  period, separately reported tax-exempt disposals, eligible loss carryovers and
  external gains/losses. Keep unrealized values separate and document excluded or
  unsupported events. Evaluate estimated tax using explicit personal assumptions
  and distinguish hypothetical model results from actual reporting. Support versioned
  annual report closing, late-arriving records and amended reports with a traceable
  difference to the previous report.
- **Evidence package and controls:** retain source exchange statements/exports or
  authorized read-only transaction responses, original file hashes, import batch
  timestamps and coverage, stable mappings to normalized entries and lot matches,
  manual correction actor/time/reason and rate evidence. Provide machine-readable
  CSV/JSON and human-readable summaries with calculations traceable back to individual
  records. Evaluate applicable retention and access controls, secure backups and
  restoration, and versioned exports with manifest/hash. Do not retain credentials
  or private keys in evidence artifacts. Identify incomplete evidence or unresolved
  reconciliation findings prominently before an annual report is finalized.

Acceptance criteria: reconcile asset inventories and annual totals across exchanges,
wallet transfers, zero-cost versus unknown opening lots, third-asset fees, stablecoin
swaps, year boundaries, unsupported events and duplicated source imports. Reproduce
an historical report from its exact dataset, method, rates and tax-rule version;
verify that later corrections generate an attributable revised report.

### Exchange WebSocket market data

- Evaluate Binance Spot closed-kline streams for near-real-time ingestion. Compare latency, REST request savings, completeness and operational reliability against scheduled REST synchronization on the target VPS.
- Handle reconnects, heartbeats, subscription limits, duplicate/out-of-order updates and incomplete candles. Recover missed intervals through REST backfill and retain archive imports, checkpoints, verification and repair.
- Review the [Binance Spot WebSocket documentation](https://github.com/binance/binance-spot-api-docs/blob/master/web-socket-streams.md) and measure recovery after disconnects and extended downtime before adopting streaming.
- Browser-side live job progress is already planned through SignalR in issue #91.

## Deferred backlog – library evaluations by milestone

Evaluate the following candidates when their corresponding milestones are scheduled.
Each evaluation should check current framework compatibility, licensing, maintenance,
security, API suitability, measured performance and integration cost. Document significant
adoption decisions through the ADR process.

| Milestone | Candidates | Evaluation criteria |
| --- | --- | --- |
| 10 – Additional market data providers (and WebSocket ingestion) | CryptoExchange.Net, Binance.Net, Kraken.Net | Compare typed REST and streaming adapters with existing clients. Test provider limits, reconnects, closed candles, gap recovery and provenance. Preserve archive-import support and isolate exchange dependencies in Infrastructure. |
| 11 – Backtesting extensions | Skender.Stock.Indicators (Stock Indicators for .NET) | Compare indicator coverage, correctness and runtime against representative OHLCV fixtures. Validate warm-up periods, gaps, decimal precision and absence of look-ahead bias. Version indicator behavior for reproducible simulations. |
| 12–14 – Parallel simulations, reports and statistical research | DuckDB.NET | Benchmark analytical queries and bulk loading of large candle and trade datasets against PostgreSQL. Consider reproducible read-only analysis of exported Parquet data and measure export overhead and memory usage. |
| 12–14 – Data access and analytical performance | TimescaleDB, SQLite | Evaluate TimescaleDB partitioning, compression and continuous aggregates if PostgreSQL benchmarks identify a bottleneck. Assess SQLite only for portable offline datasets where there is a concrete benefit. Compare migration, operational and concurrency costs. PostgreSQL remains the primary database. |
| 17 – Machine learning experiments | ML.NET (Microsoft.ML), LightGBM (including Microsoft.ML.LightGbm) | Compare classification and regression on historical features. Use chronological splits, walk-forward validation and out-of-sample results. Measure leakage, reproducibility, training resources and profitability after simulated costs. |

Use a small, representative proof of concept and record the results before introducing a
production dependency. Prioritize existing data integrity and recovery work.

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
