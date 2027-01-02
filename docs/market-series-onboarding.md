# Market data series registration and onboarding

Issue #63 step 2 introduces the series CLI on top of the Flyway V13 registry.
The existing single-series import, sync, verify, repair and status commands remain
available. The centralized `*-all` scheduler and unit templates are implemented.
See the [Linux installation and cutover guide](linux-market-data.md).
Use the selected environment's existing `Database__ConnectionString` so staging
and production registrations and evidence remain independent. Apply Flyway V13
before using these commands.

Examples below use the repository CLI from the project root. On the VPS, invoke
`/opt/dotnet/current/dotnet` with the environment's deployed `CandleForge.dll`
and load its existing systemd environment file as described in the
[Linux scheduling guide](linux-market-data.md).

## Commands

| Command | Purpose |
| --- | --- |
| `series add SYMBOL --start UTC --adopt-existing` | Register existing canonical trading coverage without rewriting it |
| `series add SYMBOL --start UTC --listed-at UTC --documented-until UTC --evidence TEXT` | Register and insert explicitly documented coverage if absent |
| `series list [--json]` | List registered identities, baseline, readiness, activation and per-operation flags |
| `series show SYMBOL` | Read a single registry record and its accepted readiness evidence as JSON |
| `series configure SYMBOL [--sync true/false] [--verify true/false] [--repair true/false] [--status true/false]` | Change only the specified operations |
| `series onboard SYMBOL --archive-until UTC --sync-start UTC` | Import and synchronize the managed range, then verify readiness while disabled |
| `series enable SYMBOL [--accept-unresolved --note TEXT]` | Re-verify persisted range and activate if readiness permits |
| `series disable SYMBOL` | Disable selection by the scheduler, retaining all data and flags |

Every symbol command accepts optional `--provider binance-spot` and `--interval 60`.
Currently those are the only supported provider and interval. Supply UTC timestamps
with a trailing `Z` and minute-aligned boundaries. `series --help` can be used without
a database. Machine-readable commands write JSON to stdout and logs to stderr.
Exit 0 indicates successful operation, 2 indicates unavailable initialization or
unresolved quality/readiness, 1 indicates configuration or operational failure,
4 indicates a bounded writer lock timeout and 130 means caller cancellation.

The `series` commands update registry state and do not install or control systemd
units. The existing per-symbol timers remain in place until the operator cutover.
Changing a flag or disabling a registry row excludes it from subsequent central
selection; existing explicit CLI jobs and legacy timers retain their own lifecycle.

## Adopt existing BTCUSDT on production

The production dataset was already imported and synchronized before the registry
was introduced. Its earliest known candle and documented listing baseline are
`2017-08-17T04:00:00Z`. After verifying the deployed artifact and V13 in the correct
environment, register it without reimporting its history:

```powershell
dotnet run --project src/CandleForge -- series add BTCUSDT --start 2017-08-17T04:00:00Z --adopt-existing
dotnet run --project src/CandleForge -- series show BTCUSDT
dotnet run --project src/CandleForge -- series enable BTCUSDT
```

Registration creates Pending/disabled state unless the same identity and baseline
are already registered. It preserves canonical coverage, exceptions and audit
history. Activation checks actual committed REST progress and a fresh status
snapshot over the managed historical range. It performs no archive or REST
network calls and does not change `sync_progress`.

If documented missing or unresolved anomaly intervals remain, the normal enable
command prints a fresh quality report and returns 2, leaving existing state
unchanged. Review the current findings and their provenance. The documented
production dataset previously had 318 missing intervals, but this count must be
rechecked before activation. If the remaining gaps are known and deliberately
accepted, record the reason explicitly, for example:

```powershell
dotnet run --project src/CandleForge -- series enable BTCUSDT --accept-unresolved --note 'Reviewed historical gaps remain unavailable from the provider.'
```

The note and current observed counts are stored with readiness. They do not
convert missing or unresolved intervals to exclusions or create replacement
candles. Unknown coverage, invalid/unexpected candles, provenance conflicts,
missing identity enforcement and empty/uninitialized history block activation.
When unresolved findings are accepted, a pre-REST range must either have complete
archive work coverage or pass its own verification, preventing accidental
acceptance of history that was never processed. Existing fully verified data
can be adopted even if older ingestion did not create an archive work record.

On staging, use its actual desired managed start instead of the production
baseline. Its coverage listing date may be earlier than its stored local history.
The existing unscoped `status` command still uses its automatic historical range;
onboarding explicitly verifies the registered managed range through the persisted
cursor, and reports the verified cutoff.

## Register and onboard an additional series

Select actual documented listing/coverage evidence, a desired historical start,
an exclusive available archive endpoint and a REST handoff at or before that
endpoint. The example uses placeholders that must be replaced with verified UTC
values and evidence for the selected pair. A limited staging range is appropriate
for initial operational verification and disk usage.

```powershell
dotnet run --project src/CandleForge -- series add ETHUSDT --start '<MANAGED_START_UTC>' --listed-at '<LISTING_UTC>' --documented-until '<DOCUMENTED_CUTOFF_UTC>' --evidence '<DOCUMENTED_SOURCE>'
dotnet run --project src/CandleForge -- series onboard ETHUSDT --archive-until '<ARCHIVE_END_UTC>' --sync-start '<REST_START_UTC>'
dotnet run --project src/CandleForge -- series show ETHUSDT
dotnet run --project src/CandleForge -- series enable ETHUSDT
```

`--listed-at` must be at or before the managed start. Documented coverage must
reach at least the managed baseline and the REST handoff for synchronization to
extend it automatically. Registration and initial evidence insertion are atomic.
Repeating identical registration preserves metadata and existing coverage extensions.
Explicit evidence cannot overwrite an existing conflicting coverage row. Review
its history and use `--adopt-existing` to preserve it. Any actual correction of
coverage remains an explicit audited metadata operation, as described in the
[coverage and verification guide](historical-verification.md).

`onboard` uses the existing archive planner, groups the planned source ranges
by `ArchiveImport:MaxArchives` (default 64), and runs the existing bounded archive
import for each group. Its archive progress counters show each invocation's
processed/skipped/unavailable sources, committed candles and audited missing
interval observations. If an archive is missing/unpublished or a group fails,
the command stops before starting REST. Already committed archive work remains
available. Rerun the same range to resume source offsets and skip completed work.

Before REST initialization, onboarding confirms the requested archive span has
completed persisted work. An explicit handoff later than the selected archive
endpoint is rejected. A start equal to the registered baseline with an empty
archive range can be used for recent REST-only onboarding. The REST start must
still precede the completed-minute cutoff. If REST state already exists, its
stored original start and cursor are used, including after a retry; onboarding
never resets them. If that baseline is later than the selected archive endpoint,
extend the archive range or adopt already-verified existing history instead.

After REST synchronization, a current committed cursor must exist. The command
verifies the managed range using the existing monthly verification cache and
checks coverage, provenance and identity invariants. A clean result stores Ready
state, still disabled. For unresolved findings the command returns 2 with the
report and does not activate or overwrite readiness. The explicit `enable`
command repeats the assessment and can acknowledge known unresolved findings.
If another administrator changes the registry revision during a long operation,
activation fails with a reload/retry diagnostic. Current persisted coverage and
sync state are rechecked before accepting the verification snapshot.

## Configure maintenance policies

```powershell
dotnet run --project src/CandleForge -- series configure ETHUSDT --repair false --status true
dotnet run --project src/CandleForge -- series disable ETHUSDT
dotnet run --project src/CandleForge -- series list --json
```

Omitted operation flags are preserved. The historical baseline is immutable in
this implementation. Disable/enable retains all registered settings and market
history. Long-running jobs already started are not cancelled by registry changes.

See the [V13 and EF Core foundation](market-series-persistence.md),
[implementation plan](architecture/market-data-series-management-plan.md) and
[proposed ADR010](decisions/ADR010-hybrid-persistence-and-centralized-maintenance.md).

## Local verification (2027-01-01)

Release build succeeded without warnings/errors. Disposable PostgreSQL 19.0
Flyway migrate/validate through V13 succeeded. Five PostgreSQL integration tests
and one CLI argument test cover registration and coverage audit idempotency,
actual CLI JSON execution, missing coverage, operation flags, archive batching,
interrupted import and retry, persisted REST cursor reuse, existing-series
adoption, known-gap acceptance, unknown coverage and protection against skipped
archive ranges. The complete .NET regression suite passed all 417 tests, with no
skips or failures. The disposable test container was removed. Staging and
production remain unchanged.
