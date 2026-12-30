# Application contracts

The console and future admin host share the models in `CandleForge.Application.Contracts`.
Use cases live in `CandleForge.Application.UseCases`; their external dependency
interfaces live in `CandleForge.Application.Ports`. See [the source layout](architecture.md).
The HTTP host currently exposes health, OpenAPI and authentication/session endpoints.
These types do not imply business routes, background job acceptance,
or an HTTP error format. Existing use cases execute until completion or failure.
The examples below describe the existing console/Application configuration format.
Future HTTP JSON bodies follow the [API serialization rules](api.md#http-json-serialization-rules):
decimal properties use JSON strings and instants use explicit UTC timestamps. Those
HTTP settings do not change existing console configuration files.

## Candle import

`ImportCandles.ExecuteAsync(ImportRequest, CancellationToken)` returns `ImportResult`.
The provider is currently fixed to `coinbase-advanced`; instruments use Coinbase product
IDs. Supported interval seconds are 60, 300, 900, 1800, 3600, 7200, 14400, 21600 and 86400.
Start and end must have zero UTC offset, align with the interval, and form a nonempty
range `[start, end)`. The use case rejects an end in the future using `TimeProvider`.

Successful result example (camel-case presentation):

```json
{
  "runId": "63d1061c-5fbf-4caa-8879-8077611b62de",
  "candleCount": 299,
  "missingIntervals": 1,
  "pageCount": 1
}
```

`CandleCount` counts distinct candles committed across pages, including updates to
existing candles. It is not a count of newly inserted rows. `MissingIntervals` counts
absent buckets, not zero-volume candles. `PageCount` includes empty committed pages.
Ignored out-of-range candles and identical duplicates do not contribute to the count.
The result run ID matches the ID passed to persistence and written to logs.

Conflicting duplicates or invalid provider data fail the import. No success result is
returned on failure or cancellation; previous committed pages remain. Repeating the
same request safely upserts the entire range with a new run ID. Each page and its audit
record are committed atomically. There is no automatic checkpoint seeking.

## Simulation configuration and execution

`SimulationConfigurationRequest` is the host-independent input contract. Both direct
callers and the console JSON loader use `ToRequest()` for conversion and validation.
The file loader rejects unknown JSON properties and accepts case-insensitive names.
Existing configuration files continue working.

```json
{
  "schemaVersion": 1,
  "strategy": "mean-reversion",
  "strategyVersion": "2",
  "instrument": "BTC-EUR",
  "intervalSeconds": 3600,
  "start": "2025-01-01T00:00:00Z",
  "end": "2025-02-01T00:00:00Z",
  "initialCapital": 1000,
  "lookbackBars": 24,
  "holdingBars": 24,
  "allocationPercent": 20,
  "dropPercent": 5,
  "cooldownAfterStopLossBars": 24,
  "takeProfitPercent": 2,
  "stopLossPercent": 4,
  "feeRate": 0.001,
  "slippageRate": 0.001
}
```

`SchemaVersion` describes the input format, defaults to 1 for older files, and rejects
unsupported versions. Optional `StrategyVersion` pins execution semantics: if supplied,
it must match the version selected by the strategy parameters. It never silently selects
another implementation. Omitting it preserves existing parameter-based selection:
breakout v1/v2/v3 and mean-reversion v1/v2. See [simulation semantics](simulations.md).
Capital must be positive; fee and slippage rates must be in `[0, 1)`. Strategy parameters
are validated by Domain. Market boundaries follow the import contract.

`SimulateStrategy.ExecuteAsync(SimulationRequest, CancellationToken)` returns the run
UUID only after successful persistence of results. The run uses complete, consecutive
saved candles and requires more candles than the lookback. It rejects future ranges.
Existing persistence retains strategy identity/version, parameter configuration, market
range, capital, fees/slippage, engine/build identity and an independent candle snapshot.
The new input schema version is a format discriminator, not a configuration revision in
the database. Editing a JSON file does not modify a historical run. Managing editable
configuration templates in PostgreSQL remains a future design decision.

## Reports and errors

`BuildTradeReport.ExecuteAsync(Guid, CancellationToken)` returns the existing
`SimulationTradeReport` for a completed run, with saved run metadata, trade details,
open positions and benchmarks. It verifies that calculated metrics reconcile with
persisted results. It is not a run-list or job-status endpoint.

Invalid input uses `ArgumentException` (including its null-argument subtypes), invalid
market data uses `InvalidDataException`, and cancellation uses `OperationCanceledException`.
Provider and persistence failures propagate to the host. Hosts must report safe diagnostics
without exposing exception messages containing credentials or connection details. Simulation
failures after creation attempt to persist `Failed` or `Cancelled`; interrupted processes
can leave `Running` records requiring review. No queue or automatic restart is implemented.
