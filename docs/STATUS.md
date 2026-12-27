# Candle Forge – Project Status

Last updated: 2026-12-27

## Current Milestone

Roadmap milestones **1–8: reliable historical market data infrastructure**. The next
implementation task is **B02 — import provenance and recovery schema**, building on
the existing PostgreSQL model (V1–V3). B01 contracts are implemented; Binance transport has not started. The detailed
task order and acceptance criteria are in the [Binance backlog](binance-backlog.md).

## Completed

- B01: explicit `coinbase-advanced`/`binance-spot` request identity, provider-specific
  instrument syntax, persistence and simulation selection, and contextual logs.
  Legacy CLI and schema-version-1 simulation JSON default to Coinbase. Optional
  trailing CLI `--provider` and simulation JSON `provider` select an explicit provider.
  No migration or existing-data changes; Binance transport is deliberately deferred.

- Coinbase range imports with UTC `[start, end)` boundaries, bounded pagination,
  retries, validation/deduplication, idempotent upserts and atomic page/audit commits.
- PostgreSQL schema, Flyway migrations V1–V3 and Docker Compose database setup.
- Console `import`, `check-db`, `simulate` and `report`; versioned breakout and
  mean-reversion simulations with retained snapshots, decisions, orders/fills and results.
- Trade reports, position/fee/profit analysis, excursions and buy-and-hold comparisons.
- ASP.NET Core health/OpenAPI, decimal-string and UTC JSON contracts, Microsoft
  authentication, explicit admin approval, cookie sessions and CSRF-protected logout.
- React connectivity panel, sign-in/sign-out, identity/admin status and local HTTPS
  development. The user confirmed the full login/logout/re-login workflow locally.
- Jenkins frontend/backend verification and local VPS web deployment: `develop` to
  staging, version tags on `main` to production. Release `v0.1.1` deployed successfully
  according to the operator; API login/admin approval also worked on staging/production.
- Roadmap/status instructions aligned with the actual baseline; phase 1–8 backlog
  documented with dependencies and acceptance criteria. No Binance implementation added.

## Work in Progress

- B01 is implemented. B02 is next; B03 can proceed independently after B01.
- React authentication changes are merged into `develop` (PR #23). A complete browser
  check of that frontend revision on staging has been confirmed. production has not been been checked yet;
  do not infer it from the previously verified API-only production login.

## Architecture Decisions

- Keep lightweight hexagonal boundaries: Domain rules, Application use cases/ports,
  Infrastructure adapters, and separate console/API host entry points. React uses HTTP.
- Add Binance beside Coinbase; retain legacy command/configuration compatibility,
  quote-asset distinctions and existing simulation provenance/snapshots.
- Candle identity includes provider, instrument, interval and UTC opening time. Use
  decimal values, explicit source timestamp units and versioned migrations.
- Import progress and verified coverage are separate concepts. Data/audit/checkpoint
  changes must be atomic; never fabricate gaps or skip uncommitted data on restart.
- Preserve existing simulation/report/auth capabilities, but defer new strategies,
  research and admin business screens until the current data phase is complete.

## Known Issues

- Binance archive and REST ingestion remain unimplemented; explicit Binance import requests fail before network access.
- Import audits are not resumable checkpoints. Repeating an interrupted import replays
  the requested range with a new run ID rather than automatically seeking progress.
- Missing intervals are counted during imports, but historical verification, repair,
  series-wide coverage/freshness reports and scheduled synchronization are absent.
- No Binance archive or REST adapter, source checksum/provenance tracking, or shared
  protection against overlapping market-data writers exists yet.

## Technical Debt

- Candle writes execute one command per candle. Establish bounded bulk writes before
  attempting full one-minute multi-instrument history on the 4-vCPU/8-GB VPS.
- Existing upserts overwrite stored candle values; cross-source conflict detection and
  explicitly audited corrections need a defined policy before Binance ingestion/repair.
- Web deployment uses in-place synchronization with brief downtime and no automatic
  rollback; it neither runs database migrations nor schedules market-data jobs.

## Build and Test Status

- B01: Release compilation and 150 unit, adapter and HTTP/authentication tests passed.
- Added PostgreSQL regression coverage for provider write isolation, provider-aware
  simulation selection and distinct quote-asset series. Not executed locally because
  `CANDLE_FORGE_TEST_DATABASE` / Flyway test configuration is unavailable.
- No live Binance request, benchmark or full-history import has been verified.
- Frontend unchanged; its previous verification remains 14 Node tests, TypeScript
  checking and Vite production build passing.

## Next Steps

1. Implement B02 provenance and recovery schema/ports with migration integration tests.
2. Implement B03 archive parsing and deterministic timestamp/validation fixtures.
3. Run PostgreSQL integration tests with the configured disposable database and Flyway.
4. Keep production frontend verification separate from historical-data work.
