# Candle Forge – Project Status

Last updated: 2027-01-02

## Current Milestone

Roadmap milestones **1–8: reliable historical market data infrastructure**. Issue #63
steps 1–4 are locally verified. Step 5 tooling is locally verified, including central systemd templates, release
packaging, pause/drain/resume tooling and rollback documentation. The next gate
is hosted CI and the live staging cutover/rollback checklist. B11 status
and sync-attempt tracking were verified on staging. The operator deployed v0.2.2
to production, completed the BTCUSDT archive import from August 2017 to December
2026, resumed REST synchronization and enabled all four production timers.
Production has documented listing coverage and 28 exceptions (8,309 minutes).
The operator confirmed the full Production status report after deploying v0.2.3:
4,921,348 stored candles, 318 missing expected intervals, zero invalid/unexpected
candles and zero provenance conflicts. The two unknown intervals were the tail
between the last sync cursor and the completed verification cutoff. The report
took 16 minutes 24 seconds.
B01 contracts, B02 provenance/recovery storage (V1–V4), B03 streaming parsing and
B04 archive planning/downloads, B05 bounded atomic persistence and B06 resumable
archive import/shared writer protection are implemented. The detailed
task order and acceptance criteria are in the [Binance backlog](binance-backlog.md).
Production currently runs V12, adding compact incremental verification facts and
execution progress. V11 automatic coverage extension and V12 incremental
verification are verified on both environments. The operator deployed V12 in
production release v0.2.5. The operator confirmed successful GitHub-hosted
Backend and Frontend jobs. Dependabot is active, and Npgsql 11 was merged into
`develop` and verified on staging. The Node.js 26 LTS toolchain was also merged
and verified on staging. Architecture Decision Records and the Git development and release workflow are documented.

## Completed

- Issue #63, step 5 (unit templates, deployment integration and rollback tooling):
  added four centralized oneshot services and matching persistent timers per
  environment, preserving account, paths, schedules, resource limits and sandbox.
  The release packages both unit sets, the existing legacy wrappers and the
  `maintenance-timers.sh` helper. CLI deployment validates artifact completeness
  and batch help before switching the active link. Jenkins and GitHub Backend CI
  run the new deployment and offline systemd/rollback tests. The helper pauses and
  drains existing jobs and guards resume against enabled/active/queued opposing
  units. See [installation and cutover](linux-market-data.md).
  Release solution build passed with zero warnings/errors; Flyway V13 migrate and
  validate passed against disposable PostgreSQL 19.0. All 434 .NET tests passed
  with no skips or failures, and the container was removed. All 11 existing web
  deployment scenarios plus new market-data packaging, failure isolation and
  symlink rollback tests passed in Ubuntu. All 16 central units passed offline
  systemd verification and calendar checks; real systemctl enable/disable in an
  isolated filesystem verified indirect template detection, and mocked drain/resume
  tests passed for both environments. A real CLI publish/package smoke test
  verified 32 unit files, the helper and all batch commands. Actual VPS installation,
  Jenkins/hosted CI and the staging two-series rollback rehearsal remain pending.

- Issue #63, step 4 (operation adapters and batch CLI): `sync-all`, `verify-all`,
  `repair-all` and `status-all` use the existing bounded scheduler and Npgsql
  market-data operations. Scheduled REST uses the captured cutoff and persisted
  progress, bypassing bootstrap configuration; daily verification/repair windows
  are clipped to the registered baseline. Repair processes complete confirmed
  Missing findings in bounded batches without replacing invalid candles and
  reports residual quality. Status uses the explicit managed scope and existing
  incremental verification cache. Batch JSON, labeled journal reports and durable
  per-series outcome summaries are available. See [market series maintenance](market-series-maintenance.md).
  Fresh Flyway V13 migrate and validate passed against disposable PostgreSQL 19.0.
  The full suite passed all 433 tests before the final cutoff and configuration
  regression additions. The final Release build passed with zero warnings/errors;
  all 70 selected scheduler, synchronization, verification and repair regressions
  passed with no skips or failures, including the five step-4 integration tests.
  The disposable container was removed. Step 4 requires no schema migration;
  staging deployment and timer cutover remain pending.

- Issue #63, step 3 (scheduler foundation): implemented sequential fair operation
  selection, database-scoped advisory leases, heartbeat ownership, short fenced EF
  metadata transactions, durable outcomes, bounded dispatch/child/cleanup budgets
  and cancellation/failure isolation. See [market series maintenance](market-series-maintenance.md).
  Release build passed with zero warnings/errors. Fresh Flyway V13 migrate and validate passed. All twelve focused scheduler tests passed, including concurrent operations, process interruption and session loss. All 429 .NET tests passed with no skips or failures. The disposable PostgreSQL container was removed.
  The operation adapters and CLI are delivered in step 4; timer cutover remains pending.

- Issue #63, step 2 (CLI/onboarding): added series registration, listing, show,
  configuration, explicit archive/REST onboarding, verification-based activation
  and disabling. Existing coverage and progress are preserved on adoption. See [series onboarding](market-series-onboarding.md). Release build passed with zero warnings/errors. Fresh Flyway V13 migrate/validate and all six new tests passed, including CLI execution, archive interruption and resume, REST checkpoint reuse, activation and acknowledgement policies. All 417 .NET tests passed with no skips or failures. The disposable PostgreSQL container was removed. Centralized scheduling is delivered in steps 3–4; timer cutover remains pending.

- Issue #63, step 1 (persistence foundation only): additive Flyway V13 adds the
  provider-aware registry and bounded latest maintenance state. EF Core and EF
  Core Relational 11.0.1 with Npgsql EF provider 11.0.0 restore with Npgsql 11.0.0.
  Scoped EF metadata adapters share the existing Npgsql data source and retain
  Flyway migration ownership. See [market series persistence](market-series-persistence.md).
  Release solution build succeeded with zero warnings and errors. Fresh PostgreSQL 19.0 Flyway migrate/validate and populated V12 upgrade passed. All four focused registry integration tests passed, followed by all 411 .NET tests with no skips or failures. The disposable container was removed. Scheduler and batch CLI are delivered in steps 3–4; deployment remains pending.

- Issue #70: enhanced the README with project highlights, CI and release-tag badges,
  production performance metrics, five supplied screenshots, and a persisted
  simulation equity curve. The [showcase image guide](images/README.md) documents
  chart sources, screenshot context and regeneration. Exported 4,344 hourly values
  read-only from the completed local MR-H1-5 run and verified the result against
  stored metrics. Both SVGs regenerate byte-for-byte, 104 local file links were
  checked, and the supplied screenshots and charts were visually reviewed.
  Documentation-only change. No new simulations or application tests were needed.
  GitHub display and live badges remain to be checked after push.

- Issue #69: documented [system and application architecture](architecture.md),
  [detailed market data workflows](architecture/workflows.md), deployment and [database schema](database-schema.md) with editable
  Mermaid diagrams and generated SVGs. The schema diagrams follow Flyway V1–V12,
  and the README links to the overview and technical details. See the
  [diagram rendering guide](diagrams/README.md) for regeneration. All 13 SVGs
  were generated with Mermaid CLI 11.12.0, all 30 application tables are represented
  by the ER diagrams, all 32 declared foreign-key relationships match, and Markdown
  links were checked. Documentation-only change. GitHub rendering after push is pending.

- Issue #71: documented [branch flow and releases](git-flow.md), [pull requests](git-pr.md),
  and extended the [Dependabot workflow](git-dependabot.md). Added a GitHub PR
  template, README navigation and redirects from the copied guidance. Verified
  repository merge settings and documented the current absence of enforced branch
  protection. Documentation-only change with no application tests required.

- Issue #68: nine accepted architecture decision records document the existing
  architecture, persistence, provider identity, candle resolution, import
  recovery, concurrency, market quality, deployment and incremental verification
  decisions. An index and reusable template establish the review and supersession
  process. AGENTS.md records the ongoing ADR requirement. README and the architecture guide link to the
  [decision records](decisions/README.md).

- Node.js 26 toolchain upgrade (supersedes the types-only Dependabot PR #76):
  Node.js 26.15.1 LTS, bundled npm 11.21.3 and @types/node 26.6.12. The frontend
  `.nvmrc` is the GitHub Actions runtime source of truth; package engines enforce
  compatible Node 26 and npm 11 releases. Jenkins reports the pinned baseline and
  explicitly enforces engines during the locked install. Stable native TypeScript
  stripping replaces the experimental test flag. A toolchain regression test
  ensures the Node runtime, engine range and type-definition major agree.
  No React or Vite version changes were needed. The operator confirmed Node 26
  and npm 11.21.3 on the Jenkins agent, successful hosted CI, staging login/logout
  and a clean browser console. See
  [admin development](admin-development.md) and [Jenkins prerequisites](jenkins.md).

- Npgsql 11 upgrade (replaces the package-only Dependabot PR #80): the driver
  removed multiplexing, so both obsolete connection-string builder checks were
  removed. The data source itself rejects the retired connection-string options
  before connecting. Session-affine writer locks, HTTP throttle slots, transaction
  boundaries and external pooler restrictions retain their existing behavior.
  Regression tests cover `Multiplexing=true`, `Multiplexing=false` and the former
  coalescing threshold option. No database migration is required. See the
  [Npgsql 11 release notes](https://www.npgsql.org/doc/release-notes/11.0.html).
  The operator confirmed successful staging database connectivity, REST sync and
  incremental verification after merger; zero invalid candles or provenance conflicts.

- Issue #67: Dependabot configuration covers all five NuGet projects, the admin
  npm manifest and GitHub Actions. Weekly routine updates target `develop` with
  bounded PR limits and minor/patch groups for .NET, data storage, testing,
  code coverage, frontend and Actions dependencies. Major
  updates remain individually reviewable. Dependabot alerts and security updates
  were enabled and verified through the GitHub API. The repository default
  branch is `develop`. The operator confirmed generated grouped and separate
  major-version PRs after merging the configuration. See
  [dependency maintenance](git-dependabot.md).

- Issue #66: GitHub Actions CI validates PRs targeting `develop` and `main`,
  pushes to these branches, and manual dispatch. The Backend and Frontend jobs use
  repository SDK versions, dependency caches, shared Jenkins test scripts,
  disposable PostgreSQL and Flyway validation. TRX reports are retained for 14
  days. No deployment configuration or credentials are bound to GitHub jobs.
  The operator confirmed that both hosted jobs passed. See
  [GitHub Actions CI and required status checks](github-actions.md).

- Issue #62: bounded monthly candle scans use the existing series identity index.
  Status reuses compact, revision-checked candle facts, with transactional
  invalidation for candle writes, repairs and manual edits. Coverage, exceptions,
  anomaly and provenance facts are reevaluated in every snapshot. Explicit
  verification forces a fresh scan. V12 adds only two small metadata tables with
  primary keys, no new candle index or historical data rewrite. See
  [verification performance](verification-performance.md). Production v0.2.5
  measured a full status report at 14.093 seconds and an incremental status report
  at 3.226 seconds (previous full report: 984 seconds). Verification storage
  occupied 120 KiB. The operator confirmed 318 missing, zero invalid and zero
  provenance conflicts. Staging invalidation and reuse were also confirmed.

- Automatic market coverage extension: extend existing, connected market coverage on every committed REST
  page, capped by delisting and the completed cutoff. Preserve listing, evidence
  and exceptions; expected missing intervals remain visible. Coverage, candles,
  page provenance and cursor commit atomically under the series writer lease.
  V11 records baseline snapshots, manual edits and automatic extensions with
  previous/new values, database timestamps, roles and sync page provenance.
  See [REST synchronization](rest-sync.md#automatic-extension-of-documented-coverage-v11).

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
  Test containers were removed. Production resume and REST anomaly repair were
  subsequently confirmed by the operator (21,551 intervals repaired).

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

- The operator confirmed separate staging and production paths, versioned
  market-data deployments via Jenkins, Flyway migrations through V11 and all four
  environment-specific BTCUSDT timers. See [Jenkins setup](jenkins.md) and
  [Linux scheduling](linux-market-data.md). Observe the scheduled daily runs.
- V11 live deployment and automatic coverage extension were verified by the operator
  on staging and production v0.2.3. Production retained 28 exceptions (8,309 minutes).
  V12 deployment and performance verification succeeded on production v0.2.5.
- Required GitHub branch checks still need confirmation. Dependabot version update
  PRs and their CI runs have been observed. Npgsql's major update requires the
  compatibility changes in the upgrade branch before merging.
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
  evicts the session. Npgsql 11 provides non-multiplexed connections; external
  transaction-mode poolers are unsupported. Archive, Coinbase, REST sync and repair participate; repair must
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

- Production historical gaps still require review; 318 missing intervals were
  identified after classifying documented interruptions. Coverage requires
  operator-supplied listing and trading calendar evidence.
- Legacy Coinbase audits do not become resumable checkpoints. The console still replays
  a requested Coinbase range under a new run ID. Binance uses source-backed replay;
  restart rereads compressed prefixes rather than seeking directly inside ZIP data.
- Missing intervals can be verified and repaired. Scheduled daily jobs need
  documented coverage and resolved findings to return success.
- Shared writer protection requires cooperative lease use and session-affine database
  access. B04 storage limits are per-process; separate processes need separate budgets.
  No authoritative listing-history discovery or machine-wide temporary-storage quota exists.

## Technical Debt

- Legacy Coinbase writes still execute one command per candle; source-backed imports
  use bounded COPY. Re-measure bulk throughput on the 4-vCPU/8-GB VPS before full history.
- Legacy Coinbase upserts overwrite stored candle values. Source-backed writes reject
  conflicts. B09 audits invalid-value replacements only; valid conflicts require manual investigation.
- Web deployment uses in-place synchronization with migration downtime and no automatic
  application/database rollback.

## Build and Test Status

- Issue #68 (2027-01-01): verified all nine sequential accepted ADRs, their
  required sections, index coverage and 100 relative links in the ADRs, README
  and architecture guide. `git diff --check` passed. Documentation-only change,
  with no application, test or database migration changes.

- Node.js 26 (2027-01-01): Windows nvm installed 26.15.1 alongside the previous
  Node 24 installation. The lockfile was regenerated with bundled npm 11.21.3;
  only @types/node, its undici-types dependency, and root engine metadata changed.
  Strict `npm ci`, all 15 frontend tests, TypeScript checking and Vite production
  build passed on both Windows and Ubuntu 24.04 (official Node binary checksum
  verified; Ubuntu's libatomic1 package was provided temporarily for testing).
  Actionlint validated the updated workflow. Hosted CI and Jenkins agent runtime
  provisioning subsequently succeeded, as did staging browser authentication.
  Backend application code was unaffected.

- Npgsql 11.0.0 upgrade (2027-01-01): Release build passed with zero warnings
  and errors; all 353 unit/adapter tests passed on the upgrade branch. A separate
  temporary checkout of `origin/develop` with the upgrade changes, including
  the merged Microsoft.Bcl.Cryptography 11.0.1 update, passed a Release build,
  all 353 unit/adapter tests and all 54 PostgreSQL integration tests without skips.
  This includes writer lease ownership, recovery, cancellation, contention and
  shared throttling. Flyway V12 migrate/validate succeeded on disposable
  PostgreSQL 19.0. The test container and temporary checkout were removed.
  Hosted CI and staging verification subsequently succeeded according to the operator.

- Issue #67 (2027-01-01): Dependabot v2 configuration passed SchemaStore JSON
  schema validation and was checked against all five project directories in
  `CandleForge.slnx`, the npm manifest/lockfile and existing CI triggers. GitHub
  API confirmed enabled vulnerability alerts (HTTP 204) and security updates
  (`enabled=true`, `paused=false`). No dependency manifest or runtime code
  changed. Version update job execution and generated PR CI remain pending merge.

- Issue #66 (2027-01-01): actionlint 1.7.12 validated `ci.yml`; all referenced
  GitHub action versions were reachable and the exact Flyway Linux archive
  installed and ran successfully on Ubuntu 24.04. Local Release solution build
  passed without warnings/errors. All 351 unit/adapter tests, 54 PostgreSQL
  integration tests and 14 frontend tests passed without skips; both backend TRX
  selections passed the original Python validator. Flyway V12 migrate/validate
  succeeded on disposable PostgreSQL 19.0, and all 11 mocked deployment-script
  scenarios, npm locked install and TypeScript/Vite build passed. The test
  database container was removed. The operator confirmed both hosted workflow
  jobs passed. Repository branch protection configuration remains to be verified.

- Issue #62 (2027-01-01): Release build passed with zero warnings/errors.
  All 351 unit/adapter tests and 54 PostgreSQL integration tests passed (nine
  focused tests and 45 regressions), with no skips. Flyway V12 migrate/validate
  passed on disposable PostgreSQL 19.0. The synthetic 4.92-million-minute
  benchmark measured 6.693 s cold, 0.335 s warm, 0.428 s after changing one month,
  and 160 KiB total verification table/index storage. The new query used the
  existing candle primary key without the legacy disk sort. Benchmark and test
  containers were removed. See [measurements](verification-performance.md#local-benchmark-results-2027-01-01).

- Issue #67 (2026-12-31): Release solution build passed with zero warnings and
  errors; all 351 unit/adapter tests passed. Flyway V11 migrate and validate
  passed on disposable PostgreSQL 19.0. The full integration run passed 51 of
  52 tests; the remaining test expected too few pages after overlap replay.
  After correcting that expectation and extending the lost-acknowledgement
  regression, all seven focused PostgreSQL tests passed on a new disposable
  database. Covered cases include partial failure, atomic rollback, missing
  candles and exceptions, delisting, isolation, manual corrections, no-op
  replay and V10 upgrade. Both test containers were removed. V11 was subsequently
  deployed and verified on staging and production.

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
- B05 measurements are local synthetic fixtures. Live production BTCUSDT ingestion
  has since been confirmed by the operator.
- Frontend unchanged; its previous verification remains 14 Node tests, TypeScript
  checking and Vite production build passing.

## Next Steps

The [deferred development backlog by milestone](ROADMAP.md#deferred-development-backlog-by-milestone) consolidates library evaluations, WebSockets, auditable execution and EUR valuation, tax reporting and archive/GoBD controls, statistical research and predictive modeling. The [implementation roadmap](IMPLEMENTATION-ROADMAP.md#deferred-work-and-milestone-alignment) maps these to delivery dependencies. Historical backlog and milestone status were reconciled with production and locally verified work. Documentation only; no application changes or new tests.

The [implementation roadmap](IMPLEMENTATION-ROADMAP.md) organizes the open GitHub
issues by development phase, priority, dependencies and release checkpoints. It
records the proposed delivery sequence, with issue #63 as the current next task.

Issue #63 steps 1–4 and the step 5 deployment tooling are implemented and locally verified. See the [series registry and maintenance
plan](architecture/market-data-series-management-plan.md) and [proposed ADR010](decisions/ADR010-hybrid-persistence-and-centralized-maintenance.md).
The plan covers additive Flyway schema, EF Core metadata persistence, existing Npgsql
use cases, onboarding and adoption, bounded scheduling, verification, staging cutover
and rollback. Next verify step 5 on staging with two series, four centralized timers, recovery
and a rollback rehearsal. Review ADR010 and final documentation after live acceptance.

1. Include the staging-verified Node.js 26 and Npgsql 11 upgrades in the next
   production release.
2. Implement simulation handling of trading interruptions and unresolved gaps
   before expanding strategy evaluation capabilities.
