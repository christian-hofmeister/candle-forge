# Candle Forge – Project Status

Last updated: 2026-12-29

## Current Milestone

Roadmap milestones **1–8: reliable historical market data infrastructure**. The next
implementation task is **B06 — resumable archive import vertical slice**.
B01 contracts, B02 provenance/recovery storage (V1–V4), B03 streaming parsing and
B04 archive planning/downloads and B05 bounded atomic persistence are implemented;
the Binance import command is pending. The detailed
task order and acceptance criteria are in the [Binance backlog](binance-backlog.md).

## Completed

- B05: source-backed pages use bounded binary COPY and a transaction-local merge;
  candles/audits/progress commit together and conflicts reject the whole page.
  Application page assembly retains filtered/duplicate offsets and time boundaries;
  source binding prevents a different revision reusing progress. Recovery reads
  include `LastPageEnd`/`NextPageStart`. Legacy writes and V1–V4 are unchanged.
  A repeatable development benchmark records local 10k/50k fixtures and process memory.
  See [bulk persistence and measurements](bulk-import-persistence.md).

- B04: deterministic monthly/daily request planning, streamed downloads with SHA-256
  source identity and strict-by-default published-checksum verification. Typed options,
  a shared per-process temporary budget, disposable read-only artifacts, bounded
  cancellable retries and explicit missing/unpublished outcomes are implemented.
  Artifacts reuse B03 container checks before handoff; no database/CLI import was added.
  See [download policy and configuration](binance-archive-downloads.md).

- B03: bounded local ZIP/CSV parsing with explicit milliseconds/microseconds, exact
  invariant decimals, one-minute validation, deterministic duplicate handling,
  cancellation and ZIP length/CRC checks. Source batches count filtered/duplicate
  records without persisting progress. See [parser contract](binance-archive-parser.md).

- Fixed all three recovery PostgreSQL tests to retain the original test connection
  string when creating schema-specific data sources. Npgsql's exposed data-source
  connection string omits the password by default and must not be reused for this.

- Jenkins web deployment now packages API migrations and runs Flyway migrate/validate
  under the target deployment lock after stopping the API and before copying/starting
  the new version. Separate staging/production Secret file credentials supply database
  settings. Flyway failure leaves the service stopped and prevents API/UI file changes.
  See [Jenkins setup](jenkins.md#deployment-database-credentials).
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

- Deployment code is complete; provision `candleforge-staging-flyway` and
  `candleforge-production-flyway` Jenkins Secret file credentials and verify the live
  staging deployment before releasing a new production tag. This has not been run on the VPS.
- Start B06 next; the components exist but the runnable resumable archive import is absent.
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
- B03 requires a seekable single-entry ZIP (no ZIP64), bounded directory/record sizes
  and explicit UTC completion cutoff. It emits source batches, not persistence time
  pages; B05 derives consecutive ranges/missing counts and B06 must provide restart handling.
- B05 keeps parser batches intact: parser batch size must fit both persistence limits
  (default 1,000 records/candles). Empty source batches coalesce as scalar offsets;
  only copied candle rows determine transaction payload size. Reload source offset,
  revision and derived page end after an uncertain commit; never infer rollback.
- B04 prefers monthly files after the first-Monday publication day has elapsed and
  daily files otherwise, with disjoint selected ranges. Download limits reserve a
  full per-file allowance until artifact disposal; there is no cache reuse. Missing
  published checksums fail by default; opt-in unavailable metadata never claims
  independent verification. HTTP 404 never proves absence of trading history.
- Preserve existing simulation/report/auth capabilities, but defer new strategies,
  research and admin business screens until the current data phase is complete.

## Known Issues

- Binance archive import orchestration and REST ingestion remain unimplemented;
  explicit Binance CLI import requests fail before network access.
- Legacy Coinbase audits do not become resumable checkpoints. The console still replays
  a requested range under a new run ID; archive seeking/orchestration remains B06.
- Missing intervals are counted during imports, but historical verification, repair,
  series-wide coverage/freshness reports and scheduled synchronization are absent.
- Shared protection against overlapping market-data writers remains B06. B04 storage
  limits are per-process; separate processes need separate directory/budget provisioning.
  No authoritative listing-history discovery or machine-wide temporary-storage quota exists.

## Technical Debt

- Legacy Coinbase writes still execute one command per candle; source-backed imports
  use bounded COPY. Re-measure bulk throughput on the 4-vCPU/8-GB VPS before full history.
- Legacy Coinbase upserts overwrite stored candle values. Source-backed writes reject
  conflicts; audited corrections remain B09.
- Web deployment uses in-place synchronization with migration downtime and no automatic
  application/database rollback. Unattended market-data jobs remain B10.

## Build and Test Status

- B05 (2026-12-29): Release build passed with zero warnings/errors. All 295 distinct
  .NET tests passed without skips: the full 294-test run included 13 PostgreSQL
  integration tests; after adding a ZIP-to-page fixture, all 282 non-PostgreSQL tests
  passed again. Flyway migrate/validate succeeded on disposable PostgreSQL 19.0;
  the container and temporary storage were removed. New coverage includes 23 page
  assembly tests and six bulk/recovery PostgreSQL tests. Local 1,000-candle batches
  measured 50k rows in 30.054 s legacy vs 1.255 s bulk, with 62.99/61.16 MiB peak
  process working sets; see the benchmark document for hardware, method and caveats.

- B04 (2026-12-28): Release build and all 266 .NET tests passed without skips,
  including 47 new deterministic HTTP/planning/storage tests, all 219 existing tests
  and seven PostgreSQL integration tests within that existing set. Flyway migrate
  and validate succeeded against a disposable PostgreSQL 19.0 container; the container
  and temporary storage were removed. Download-to-parser handoff used local fixtures;
  no live Binance request, full-history import or throughput benchmark was run.

- B03 (2026-12-28): Release build and all 219 .NET tests passed without skips,
  including 43 deterministic parser tests, 169 existing non-PostgreSQL tests and
  seven PostgreSQL integration tests. Flyway migrate/validate succeeded against a
  disposable PostgreSQL 19.0 container; the container and temporary storage were
  removed. No live Binance request or full-history benchmark was performed.

- Recovery test password regression (2026-12-28): Release build and all 169
  non-PostgreSQL tests passed. All seven PostgreSQL integration tests passed without
  skips against a disposable PostgreSQL 19.0 container after Flyway migrate/validate.
  The container and its temporary storage were removed. The operator confirmed that
  the Jenkins rerun is green, including the PostgreSQL integration tests.

- Deployment migration change: API Release publish includes V1–V4 and Flyway config;
  169 non-PostgreSQL .NET tests passed. Eleven mocked Bash deployment scenarios passed
  for staging/production, failure ordering, credential isolation and missing inputs.
  Real Flyway migrate/validate applied V1–V4 from the published API artifact against a
  disposable PostgreSQL 19 container; temporary credentials/container were removed.
  Jenkins controller syntax/runtime and live VPS deployments remain unverified.
- B02 verification: Release compilation and 169 unit, adapter and HTTP/authentication
  tests passed. Seven PostgreSQL tests passed against a disposable PostgreSQL 19 container
  using Flyway, including B01 isolation, fresh migration, V1/V3 upgrades with retained
  snapshots, concurrent registration/commit attempts, atomic rollback, changed sources,
  conflict handling and restart semantics. All 176 tests passed without skips.
- No live Binance request or full-history import has been verified. B05 measurements
  are local synthetic fixtures, not a VPS or end-to-end ingestion benchmark.
- Frontend unchanged; its previous verification remains 14 Node tests, TypeScript
  checking and Vite production build passing.

## Next Steps

1. Provision the documented deployment credentials and verify the migration stage on staging.
2. Deliver the B06 resumable archive import and shared per-series writer protection.
3. Re-measure the bulk path on the VPS with bounded fixtures before scaling.
4. Verify a bounded end-to-end archive import before any full-history ingestion.
