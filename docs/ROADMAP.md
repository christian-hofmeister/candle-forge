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
