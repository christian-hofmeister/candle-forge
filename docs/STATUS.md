# Candle Forge – Project Status

Last updated: 2026-12-31

## Current Milestone

Roadmap milestones **1–8: reliable historical market data infrastructure**. B11 status
and sync-attempt tracking were verified on staging. Production v0.2.1 is deployed;
the BTCUSDT historical import is interrupted in December 2017 at source row 3000.
Issue #53 implements archive anomaly recovery for target v0.2.2. Daily coverage
evidence and live production recovery still require validation.
B01 contracts, B02 provenance/recovery storage (V1–V4), B03 streaming parsing and
B04 archive planning/downloads, B05 bounded atomic persistence and B06 resumable
archive import/shared writer protection are implemented. The detailed
task order and acceptance criteria are in the [Binance backlog](binance-backlog.md).
The latest schema is V10, adding durable archive rejections, affected minute
identities and REST repair attempt audit records.

## Completed

- Issue #53 (target v0.2.2): quarantine parseable timing anomalies with raw source
  records, source identity and offsets; commit rejection audit, affected intervals,
  candle writes and checkpoints atomically. Automatically reconcile and repair
  affected intervals after archive completion with bounded REST requests under the
  existing writer lease. Retry unresolved work when restarting the same archive
  range. Verification/status report anomaly counts and unresolved opening times.
  See [archive anomaly recovery](archive-anomaly-recovery.md).
  Release solution build passed with zero warnings/errors; 351 unit/adapter tests
  passed. Flyway V10 migrate/validate and 45 PostgreSQL tests passed on disposable
  PostgreSQL 19.0, followed by all three focused anomaly integration tests after
  the final recovery changes (including the new rejection-only checkpoint test).
  Test containers were removed. Live Binance repair and production resume remain
  unverified.

- Production archive compatibility fix (issue #51, target v0.2.1): accept either
  the inclusive final timestamp unit or exact next-minute close boundary in Binance
  Spot archives. The September 2017 BTCUSDT import stopped at checkpoint 7000
  on CSV line 8160; the regression fixture uses that original record. Preserve
  duplicate checks, cutoff and recovery semantics. CLI diagnostics expose fixed
  record validation reasons and sanitized public archive context. Local Release
  build and 350 unit/adapter tests passed. PostgreSQL integration and production
  checkpoint resume was subsequently verified on production v0.2.1 through November
  2017; a distinct December timing anomaly interrupted the import.

- B11 implementation: JSON status command with automatic or explicit verification scope,
  shared repeatable-read metadata and verification, nullable completeness, freshness and
  sync outcome, and separate daily status timers. V9 tracks new sync invocations.
  See [market data quality status](market-data-status.md).
  Release solution build passed with zero warnings/errors and 338 unit/adapter tests passed.
  PostgreSQL integration tests were added to existing verification and repair fixtures
  but could not run because Docker Desktop's Linux engine was unavailable.

- B09: explicit bounded Binance REST repair inserts missing candles and optionally replaces invalid values. Valid conflicts are retained, changes and provenance commit atomically under the series writer lease, and B08 runs again after commit. See [historical repair](historical-repair.md).

- B08: read-only verify command checks a UTC series range using a consistent database snapshot, bounded pages, documented coverage and archive provenance. Unknown coverage is explicit; no candles or checkpoints are changed. See [historical verification](historical-verification.md).

- B07 (issue #36): `sync SYMBOL [BOOTSTRAP_START_UTC]` observes completed Binance
  one-minute REST candles in bounded pages to a captured cutoff. Explicit bootstrap,
  committed cursor and bounded overlap replace latest-candle guessing. V6 commits
  conflict-checking COPY, mutable request provenance and optimistic progress together
  on the existing series writer session. Empty/short pages retain unresolved counts;
  archive gaps and simulation snapshots remain unchanged. No scheduler/run budgets.
- Provider-independent throttle ports and typed per-provider/service/scope policies
  cover Binance REST, archives/checksums and Coinbase attempts/retries. PostgreSQL
  coordinates spacing, response-lifetime concurrency, weighted windows and shared
  cooldowns across participating processes; bounded waits never shorten Retry-After.
  Scope hashes, matching-policy fingerprints and controlled policy rebinds retain
  quota state. See [REST sync and throttle operations](rest-sync.md).

- Pre-B07 structural refactoring: Application now separates Ports, UseCases, Contracts,
  Configuration and Exceptions; Infrastructure groups Binance/Coinbase/PostgreSql
  adapters. All 52 top-level types have matching files and namespace paths. Host,
  tests, process worker and benchmark imports are updated. Type bodies/SQL/data
  contracts are unchanged. See [source layout](architecture.md).

- V5: targeted `created_at`/`updated_at` on providers, strategy metadata/configurations,
  simulation runs and import work. PostgreSQL owns real-change timestamps; no-op
  upserts/timestamp-only writes retain values and RETURNING semantics. Known existing
  times are preserved and unknown legacy history stays NULL. Candle/snapshot/event
  tables are unchanged. Recovery no longer writes application-clock `updated_at`.
  See [audit timestamp policy](database-audit-timestamps.md).

- B06: `import-archive SYMBOL [START END]` and the explicit Binance provider path
  compose B02–B05. Defaults select the previous full UTC month with a bounded plan.
  Resume validates the prefix and emits at the exact source offset, preserving
  duplicate context with changed batch sizes. Completed sources retain gap counts.
  Binance and Coinbase imports share session-affine PostgreSQL advisory writer
  leases; protected stores cannot reconnect after ownership loss. CLI summaries,
  exit codes and bounded cleanup distinguish unresolved data, busy series and failure.
  See [archive import operations](archive-import.md).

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
- PostgreSQL schema, Flyway migrations V1–V6 and Docker Compose database setup.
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

- Production deployment paths now use `/opt/candleforge-production` in Jenkins
  scripts and production systemd templates. Existing VPS services require a
  coordinated path migration before deploying this revision. See
  [Jenkins setup](jenkins.md#migrating-an-existing-production-directory).
  VPS migration and Linux deployment verification are pending.

- Jenkins now packages the market-data CLI and its verification and repair scripts.
  Eligible staging and release builds deploy a versioned directory and switch the
  active symlink after a CLI help check. The one-time VPS directory conversion
  and live Jenkins deployment remain to be verified. Systemd units and secrets
  remain administrator-managed. See [Jenkins setup](jenkins.md#market-data-deployment).
  The local CLI Release build and portable publish/help check passed. Bash execution
  was blocked by the Windows sandbox, so the Linux deployment script and Jenkins
  pipeline still require verification on the agent.

- B10 now provides separate staging and production systemd templates and
  environment examples. Existing staging timers still use the original names
  until the documented migration is performed. Production templates have not
  been deployed. See [Linux scheduling](linux-market-data.md).

- B10: staging runs the BTCUSDT sync timer every five minutes and has daily
  verify and repair timers enabled. A bounded pause and recovery advanced the
  cursor from 09:35 to 09:56 UTC on 2026-12-31. A database query confirmed no
  missing minutes from 09:35 through 09:55. Verify and repair returned 2 for
  unknown coverage, and no repair was made. Observe the daily timer runs and
  document coverage before production rollout. Multi-day outages require
  explicit verification of missed days. See [Linux scheduling](linux-market-data.md).

- Deployment code is complete; provision `candleforge-staging-flyway` and
  `candleforge-production-flyway` Jenkins Secret file credentials and verify the live
  staging deployment before releasing a new production tag. This has not been run on the VPS.
- Verify a bounded archive import on the VPS before scaling; live provider ingestion
  has not been run. Verify bounded REST sync on the VPS before scaling; B08 is next.
- React authentication changes are merged into `develop` (PR #23). A complete browser
  check of that frontend revision on staging has been confirmed. Production has not been checked yet;
  do not infer it from the previously verified API-only production login.

## Architecture Decisions

- Application ports live in `Application/Ports`; concrete adapters live under
  `Infrastructure/Adapters/{Binance,Coinbase,PostgreSql}`. Paths match namespaces,
  one top-level Application/Infrastructure type per file. Use cases/supporting page
  assembly, contracts, options and exceptions have explicit sibling namespaces.
  CLI/API remain host-owned inbound adapters. No new abstractions or projects are
  needed for folder organization; the dependency direction remains unchanged.

- Metadata audit timestamps use database wall-clock time and native null-safe row
  comparison excluding audit fields. Creation is immutable after insert; existing
  application-supplied simulation creation times and other domain clocks are retained.
  Audit timestamps are not revisions, source checkpoints or a full change history.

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
  protect individual work items; B06 additionally protects the market series.
- B03 requires a seekable single-entry ZIP (no ZIP64), bounded directory/record sizes
  and explicit UTC completion cutoff. It emits source batches, not persistence time
  pages; B05 derives consecutive ranges/missing counts and B06 replays exact offsets.
- B06 uses the same physical session for the advisory lock and protected transactions.
  Broken/disposed leases never reopen; normal release unlocks and uncertain release
  evicts the session. Npgsql multiplexing and external transaction-mode poolers are
  unsupported. Archive, Coinbase, REST sync and repair participate; repair must
  use the lease-bound stores too. Processing completion is not verified coverage.
- REST progress is a processed time cursor, separate from immutable archive offsets
  and verified coverage. Request observations preserve unresolved intervals. Bootstrap
  is explicit; uncertain commits are resolved by authoritative reload on rerun.
- Traffic quota scopes are separate from market writer locks. Cross-process throttle
  coordination requires the same database/schema, settings, scope and synchronized
  UTC clocks. External clients on the same IP are outside the coordination guarantee.
  Policy rebinds require stopped workers and preserve cooldown/reservation state.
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

- Live Binance archive/REST ingestion has not been verified on the VPS. Sync progress
  records processed ranges; verification requires operator-supplied coverage evidence.
- Legacy Coinbase audits do not become resumable checkpoints. The console still replays
  a requested Coinbase range under a new run ID. Binance uses source-backed replay;
  restart rereads compressed prefixes rather than seeking directly inside ZIP data.
- Missing intervals can be verified and repaired. Series-wide status reports
  remain B11. Scheduled daily jobs need documented coverage to return success.
- Shared writer protection requires cooperative lease use and session-affine database
  access. B04 storage limits are per-process; separate processes need separate budgets.
  No authoritative listing-history discovery or machine-wide temporary-storage quota exists.

## Technical Debt

- Legacy Coinbase writes still execute one command per candle; source-backed imports
  use bounded COPY. Re-measure bulk throughput on the 4-vCPU/8-GB VPS before full history.
- Legacy Coinbase upserts overwrite stored candle values. Source-backed writes reject
  conflicts. B09 audits invalid-value replacements only; valid conflicts require manual investigation.
- Web deployment uses in-place synchronization with migration downtime and no automatic
  application/database rollback. Market data scheduling is currently staged only.

## Build and Test Status

- B09 (2026-12-30): Release build passed with zero warnings/errors. Three deterministic repair tests and two PostgreSQL repair tests passed using disposable PostgreSQL 19.0 and Flyway V8. All 380 .NET tests passed without skips against disposable PostgreSQL 19.0 with Flyway V8. The temporary container was removed. No live Binance repair or staging deployment was performed.

- B08 (2026-12-30): Release build passed with zero warnings/errors. All 375 .NET tests passed without skips against disposable PostgreSQL 19.0 with Flyway migrations, including four new deterministic verification tests and one read-only PostgreSQL test. Temporary containers were removed. No live market-data ingestion was performed.

- B07 (2026-12-30): all 370 tests passed without skips (330 unit/adapter and
  40 PostgreSQL), including 45 new REST/configuration/throttle/recovery cases.
  Flyway migrate/validate and populated-schema upgrade checks passed on disposable
  PostgreSQL 19.0. Controlled-clock tests verify shared spacing/weighted windows;
  separate processes verify concurrency, cooldown persistence and worker exit.
  Cancellation, rollback, overlap, retained archive gaps, lost acknowledgements and
  writer ownership loss passed. The temporary container/storage were removed.
  Release solution build passed with zero warnings/errors; CLI/API publishes and
  CLI help passed, both artifacts include V6. No live Binance or VPS ingestion ran.

- Ports/adapters refactoring (2026-12-30): Release solution build passed with zero
  warnings/errors; all 325 existing tests passed without skips (300 unit/adapter,
  25 PostgreSQL). Flyway migrate/validate and competing-process/recovery tests passed
  on disposable PostgreSQL 19.0; temporary resources were removed. CLI/API publishes
  and CLI help passed; both artifacts retain V5. All 52 relocated type bodies were
  compared with the pre-refactor source; migrations and SQL semantics are unchanged.

- V5 audit timestamps (2026-12-29): Release build passed with zero warnings/errors.
  All 325 .NET tests passed without skips, including five new PostgreSQL tests
  (300 unit/adapter and 25 PostgreSQL in total). Fresh/repeated migration, populated
  V4 upgrade, unknown legacy dates, real/no-op/null changes, upsert RETURNING, database
  clock ownership and rollback passed against disposable PostgreSQL 19.0 after
  Flyway migrate/validate. The temporary container/storage were removed.
  CLI and API Release publishes succeeded and both include the V5 migration.

- B06 (2026-12-29): all 320 .NET tests passed without skips, including 300 unit/adapter
  tests and 20 PostgreSQL tests. New coverage includes 18 orchestration/parser/CLI
  tests and seven workflow/lock PostgreSQL tests, with actual competing test processes,
  normal/forced exit and backend termination. Monthly/daily local fixtures verify
  changed batch-size resume, duplicate context, source changes, gaps, cancellation,
  later-archive failure and lost final acknowledgement. Flyway migrate/validate and
  Release CLI publish/help passed; disposable database/container resources were removed.
  No live Binance or full-history production import was performed.

- B05 (2026-12-29): Release build passed with zero warnings/errors. All 295 distinct
  .NET tests passed without skips: the full 294-test run included 13 PostgreSQL
  integration tests; after adding a ZIP-to-page fixture, all 282 non-PostgreSQL tests
  passed again. Flyway migrate/validate succeeded on disposable PostgreSQL 19.0;
  the container and temporary storage were removed. New coverage includes 23 page
  assembly tests and six bulk/recovery PostgreSQL tests. Local 1,000-candle batches
  measured 50k rows in 30.054 s legacy vs 1.255 s bulk, with 62.99/61.16 MiB peak
  process working sets; see the benchmark document for hardware, method and caveats.

- Deployment migration change: API Release publish includes V1–V4 and Flyway config;
  169 non-PostgreSQL .NET tests passed. Eleven mocked Bash deployment scenarios passed
  for staging/production, failure ordering, credential isolation and missing inputs.
  Real Flyway migrate/validate applied V1–V4 from the published API artifact against a
  disposable PostgreSQL 19 container; temporary credentials/container were removed.
  Jenkins controller syntax/runtime and live VPS deployments remain unverified.
- No live Binance request or full-history import has been verified. B05 measurements
  are local synthetic fixtures, not a VPS or end-to-end ingestion benchmark.
- Frontend unchanged; its previous verification remains 14 Node tests, TypeScript
  checking and Vite production build passing.

## Next Steps

Apply V10 before using the updated binaries. Deploy v0.2.2, resume the original
production BTCUSDT import, inspect the anomaly and repair audit, and validate data
quality before scheduling production synchronization.

1. Provision the documented deployment credentials and verify the migration stage on staging.
2. Observe the daily verify and repair runs and verify a bounded archive import on staging.
3. Re-measure the bulk path on the VPS with bounded fixtures before scaling.
4. Verify a bounded end-to-end archive import before any full-history ingestion.
