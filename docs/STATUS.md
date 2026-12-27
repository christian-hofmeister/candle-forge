# Candle Forge – Project Status

Last updated: 2026-12-27

## Current Milestone

Roadmap milestones **1–8: reliable historical market data infrastructure**. The next
implementation task is **B03 — streaming archive parser and timestamp conversion**.
B01 contracts and B02 provenance/recovery storage (V1–V4) are implemented; Binance
transport has not started. The detailed
task order and acceptance criteria are in the [Binance backlog](binance-backlog.md).

## Completed

- B02: additive V4 source URL/content identity and checksum availability, source-backed
  work lifecycle, revision checks and source-record checkpoints. Application recovery
  port and PostgreSQL adapter commit candles, page provenance and progress atomically.
  Changed content creates separate work; conflicts abort rather than overwrite candles.
  Existing Coinbase imports retain their behavior. See [recovery semantics](import-recovery.md).
- B01: explicit `coinbase-advanced`/`binance-spot` request identity, provider-specific
  instrument syntax, persistence and simulation selection, and contextual logs.
  Legacy CLI and schema-version-1 simulation JSON default to Coinbase. Optional
  trailing CLI `--provider` and simulation JSON `provider` select an explicit provider.
  No migration or existing-data changes; Binance transport is deliberately deferred.

- Coinbase range imports with UTC `[start, end)` boundaries, bounded pagination,
  retries, validation/deduplication, idempotent upserts and atomic page/audit commits.
- PostgreSQL schema, Flyway migrations V1–V4 and Docker Compose database setup.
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
- Phase 1–8 backlog documented with dependencies and acceptance criteria.

## Work in Progress

- No task currently in progress. Start B03 next; storage alone does not provide an archive import workflow.
- React authentication changes are merged into `develop` (PR #23). A complete browser
  check of that frontend revision on staging has been confirmed. Production has not been checked yet;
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
- Source revision identity is canonical URL plus archive-content SHA-256. Work identity
  additionally includes provider/series/range. Checkpoints count consumed data records,
  not inserted candles. Completed processing can retain missing intervals. Metadata is
  immutable; availability changes for identical content fail explicitly. Revision checks
  protect individual work items; shared per-series writer locking remains B06.
- Preserve existing simulation/report/auth capabilities, but defer new strategies,
  research and admin business screens until the current data phase is complete.

## Known Issues

- Binance archive and REST ingestion remain unimplemented; explicit Binance import requests fail before network access.
- Legacy Coinbase audits do not become resumable checkpoints. The console still replays
  a requested range under a new run ID; archive seeking/orchestration remains B03/B06.
- Missing intervals are counted during imports, but historical verification, repair,
  series-wide coverage/freshness reports and scheduled synchronization are absent.
- No Binance download/checksum-verification adapter or shared protection against
  overlapping market-data writers exists yet. Provenance storage does not verify bytes.

## Technical Debt

- Candle writes execute one command per candle. Establish bounded bulk writes before
  attempting full one-minute multi-instrument history on the 4-vCPU/8-GB VPS.
- Legacy Coinbase upserts overwrite stored candle values. Source-backed writes reject
  conflicts; audited corrections remain B09. B05 must add bulk writes and measurements.
- Web deployment uses in-place synchronization with brief downtime and no automatic
  rollback; it neither runs database migrations nor schedules market-data jobs.

## Build and Test Status

- B02 verification: Release compilation and 169 unit, adapter and HTTP/authentication
  tests passed. Seven PostgreSQL tests passed against a disposable PostgreSQL 19 container
  using Flyway, including B01 isolation, fresh migration, V1/V3 upgrades with retained
  snapshots, concurrent registration/commit attempts, atomic rollback, changed sources,
  conflict handling and restart semantics. All 176 tests passed without skips.
- No live Binance request, benchmark or full-history import has been verified.
- Frontend unchanged; its previous verification remains 14 Node tests, TypeScript
  checking and Vite production build passing.

## Next Steps

1. Implement B03 archive parsing and deterministic timestamp/validation fixtures.
2. Implement B04 download/integrity and B05 bounded bulk writes using the recovery contract.
3. Then deliver the B06 resumable archive import and shared per-series writer protection.
4. Keep production frontend verification separate from historical-data work.
