# Linux market data scheduling

Each environment has four centralized systemd services and timers. They select
Ready, enabled Binance Spot one-minute series with the corresponding operation
flag from the V13 registry. The original per-symbol templates and wrapper scripts
remain available for rollback.

| Setting | Staging | Production |
| --- | --- | --- |
| Unit suffix | `-staging` | `-production` |
| Active CLI directory | `/opt/candleforge-staging/market-data` | `/opt/candleforge-production/market-data` |
| Environment file | `/etc/candleforge-staging/market-data.env` | `/etc/candleforge-production/market-data.env` |
| Account and group | `candleforge-data` | `candleforge-production-data` |
| Database | `candleforge_staging` | `candleforge` |

| Operation | Central command | UTC schedule | Service hard timeout |
| --- | --- | --- | --- |
| Sync | `sync-all` | Every five minutes | 15 minutes |
| Verify | `verify-all` | 02:15 daily | 15 minutes |
| Repair | `repair-all` | 02:45 daily | 30 minutes |
| Status | `status-all` | 03:30 daily | 60 minutes |

For example, `candle-forge-sync-staging.timer` activates
`candle-forge-sync-staging.service`. The legacy BTCUSDT instance is
`candle-forge-sync-staging@BTCUSDT.timer`. Each central oneshot service uses the
existing account, environment file, runtime, network dependency, sandbox and
512 MiB/50% CPU limits. Each timer uses `Persistent=true`; sync retains one-second
accuracy. Nonzero CLI exits are visible as service failures.

## Install and configure

Deploy the reviewed CLI release and apply Flyway V13 in the target environment.
[Jenkins](jenkins.md#market-data-deployment) publishes the unit files, environment
examples and rollback helper within each CLI release's `systemd` directory.
The VPS administrator installs the units; CI never enables or stops timers.

For the following examples select staging first. Set `environment=production`
and the production account only after the staging validation checklist passes.

```bash
environment=staging
base=/opt/candleforge-$environment
account=candleforge-data
release=$(readlink -f "$base/market-data")
helper="$release/systemd/maintenance-timers.sh"
config=/etc/candleforge-$environment/market-data.env

cat "$release/COMMIT"
/opt/dotnet/current/dotnet "$release/CandleForge.dll" --help
```

Compare the commit with the successful Jenkins artifact and check that help lists
all four `*-all` commands. Confirm Flyway migrate/validate and API health in that
environment. Preserve the active link and previous release path in the handover
record so a compatible binary can be restored if needed.

Use the existing unprivileged account and root-owned mode-0600 environment file.
For a new production installation, create the account if absent with
`sudo useradd --system --user-group --no-create-home --shell /usr/sbin/nologin candleforge-production-data`.
Use the selected environment's `market-data.env.example` for settings and supply
credentials securely. The file is read by systemd. Set `VERIFY_MINUTES=1440` for
the daily window and legacy compatibility. `Maintenance__VerifyMinutes` overrides
that setting for central commands when supplied. Keep the two values aligned when
preparing rollback. Review the [maintenance budgets](market-series-maintenance.md#configuration)
before tuning; defaults leave slack below the service hard timeouts.

Install both central and legacy templates from the verified release. Installation
alone leaves timer enablement unchanged. For first-time cutover, confirm the new
central timers are disabled and inactive before adoption or onboarding.

```bash
sudo install -m 0644 "$release/systemd/$environment/"*.service /etc/systemd/system/
sudo install -m 0644 "$release/systemd/$environment/"*.timer /etc/systemd/system/

units=()
for operation in sync verify repair status; do
    units+=("/etc/systemd/system/candle-forge-$operation-$environment.service"
            "/etc/systemd/system/candle-forge-$operation-$environment.timer")
done
sudo systemd-analyze verify "${units[@]}"
sudo systemctl daemon-reload
systemctl list-timers "candle-forge-*-$environment*" --all
systemctl list-unit-files "candle-forge-*-$environment*"
```

For registry commands on the VPS, a transient service can read the same protected
configuration without sourcing it into an interactive shell or printing secrets.
Use the chosen environment variables above and the matching account.

```bash
market_cli() {
    sudo systemd-run --quiet --wait --pipe --collect \
        --property="User=$account" --property="Group=$account" \
        --property="EnvironmentFile=$config" \
        --property="WorkingDirectory=$base/market-data" \
        --setenv=DOTNET_ROOT=/opt/dotnet/current \
        /opt/dotnet/current/dotnet "$base/market-data/CandleForge.dll" "$@"
}
market_cli check-db
market_cli series list --json
```

## Staging cutover

Coordinate the maintenance window with Jenkins deployments and manual import jobs.
Keep the existing symbol timers running during registration and onboarding of
unrelated series. Use the actual staging baseline and documented market coverage
for BTCUSDT; do not assume the production history exists in staging. Adopt without
reimporting or resetting the cursor. Onboard a limited ETHUSDT range with verified
listing/coverage evidence and an explicit archive/REST handoff. Follow the
[series onboarding procedure](market-series-onboarding.md) for the exact commands.
Keep new series disabled until cutover. Record existing cursor, coverage, quality
and enabled legacy timers before changing scheduling.

If the original staging names omitted `-staging`, inventory and disable those
specific timers too and wait for their services and queued jobs to finish. The
cutover helper checks those older names before enabling staging timers. Use
`systemctl list-units 'candle-forge-*@*.service' --all` and
`systemctl list-unit-files 'candle-forge-*@*.timer'` to inspect legacy usage.

### Pause and drain per-symbol jobs

Run the helper as administrator with Bash on the target VPS. Use the complete list
of legacy symbols currently scheduled for the selected environment. The example
assumes the existing timer set tracks BTCUSDT only.

```bash
sudo bash "$helper" "$environment" pause legacy BTCUSDT
```

The helper disables/stops the explicit timers and waits for their oneshot services
and queued jobs to drain. It leaves in-flight operations to complete within their
existing limits; if draining fails or exceeds 65 minutes, investigate with the
journal while the timers remain disabled. Pause all manual maintenance invocations
as part of the same window. Run only one administrator cutover/rollback at a time.

Activate the two prepared staging series after reviewing each `series show` and
quality assessment. Use `--accept-unresolved --note` only for documented, reviewed
unresolved gaps. Unknown coverage or invalid data blocks activation.

```bash
market_cli series enable BTCUSDT
market_cli series enable ETHUSDT
market_cli series list --json
```

### Verify each central service manually

With legacy timers drained and the central timers still disabled, start each
service separately. Inspect its actual code and journal before the next operation.
A documented quality finding may return 2; code 1, 4 or 130 requires investigation.

```bash
for operation in sync verify repair status; do
    service="candle-forge-$operation-$environment.service"
    sudo systemctl start "$service" || true
    systemctl show "$service" -p Result -p ExecMainStatus -p ActiveState
    sudo journalctl -u "$service" -n 100 --no-pager
    # Review the result and continue with the next operation only after it is understood.
    read -r -p 'Continue after inspecting this operation (Enter, Ctrl+C to stop)? '
done
```

Confirm two selected/attempted series where applicable, the shared completed
cutoff and daily boundaries, per-series counts and the persisted maintenance
rows. An empty clipped daily window can be NoWork. Check that the cursor advances
only through completed pages and that repair reports remaining gaps. Full quality
reports remain in the journal and compact state is in `market_series_maintenance`.

### Enable central timers

```bash
sudo bash "$helper" "$environment" resume central
systemctl list-timers "candle-forge-*-$environment.timer" --all
systemctl list-unit-files "candle-forge-*-$environment@*.timer"
```

The resume guard refuses enablement if any opposing legacy unit or template instance is enabled,
active, transitioning or queued, including an unlisted symbol. `Persistent=true`
can trigger a missed schedule immediately. Observe the first scheduled runs.

### Staging acceptance checklist

Record evidence in issue #63 before promoting to production.

- [ ] Jenkins artifact SHA, V13 Flyway status, API health and exact installed units verified.
- [ ] BTCUSDT adopted with previous checkpoints intact; limited ETHUSDT history onboarded and both activated.
- [ ] Four manual central services executed; both series and classifications visible in journals and durable metadata.
- [ ] Four central timers enabled; all opposing per-symbol timers disabled and services drained.
- [ ] Automatic sync and daily verify/repair/status observed with expected UTC boundaries.
- [ ] `market_cli series configure ETHUSDT --repair false` excludes ETHUSDT from subsequent repair runs; restore the flag and confirm selection. Disable and re-enable a series to exercise policy changes without unit edits.
- [ ] A controlled sync downtime/restart demonstrates bounded recovery from persisted progress; one series failure or busy result leaves the other eligible series progressing.
- [ ] Resource use, database metadata size, REST request load and scheduler budgets reviewed; adjust through the environment file if required.
- [ ] Rollback rehearsed on staging using the procedure below, with restored legacy timer/cursor progress and central scheduling re-enabled after review.

Inspect metadata using read-only queries in the selected database, for example

```sql
SELECT instrument, requested_start, enabled, onboarding_state,
       sync_enabled, verify_enabled, repair_enabled, status_enabled
FROM market_data_series ORDER BY instrument;

SELECT instrument, operation, outcome, child_exit_code, result_summary
FROM market_series_maintenance ORDER BY instrument, operation;

SELECT instrument, start_time, cursor_time, revision
FROM sync_progress ORDER BY instrument;
```

## Production rollout

After staging acceptance and the reviewed release from `main`, confirm the
production artifact, V13 migration, API health and historical BTCUSDT coverage.
Use the production variables (`environment=production`,
`account=candleforge-production-data`) and its own configuration. Adopt the
existing BTCUSDT history with the documented actual baseline
`2017-08-17T04:00:00Z`, check current findings and explicitly acknowledge known
unresolved intervals if appropriate. Repeat the same pause/drain, manual service
verification and resume sequence for production. Onboard additional production
instruments separately after reviewing disk capacity and historical ranges.

## Rollback

Coordinate with Jenkins so no deployment or manual operation races this procedure.
Keep the new release path and helper available even if a binary rollback is needed.
Record the previously enabled per-symbol timer instances before cutover, then restore
only those intended to resume. The example restores all four BTCUSDT timers.

1. Pause the central timers and drain their services and queued jobs.

   ```bash
   sudo bash "$helper" "$environment" pause central
   systemctl list-timers "candle-forge-*-$environment.timer" --all
   systemctl list-units "candle-forge-*-$environment.service" --all
   ```

2. For scheduling-only rollback, retain the current V13 CLI and legacy templates.
   If the binary itself must be reverted, select the recorded compatible release
   directory under `$base/market-data-releases`. Verify that it contains the CLI,
   runtime configuration, and `verify-window.sh` and `repair-window.py` needed by
   legacy timers. Check CLI help. Restore the active symlink atomically under the
   existing environment deployment lock as the Jenkins deployment account:

   ```bash
   previous='/opt/candleforge-staging/market-data-releases/<verified-previous-release>'
   sudo -u jenkins-agent bash -s -- "$base" "$previous" <<'ROLLBACK'
   set -euo pipefail
   base=$1
   previous=$(realpath -e "$2")
   case "$previous" in "$base"/market-data-releases/*) ;; *) exit 1 ;; esac
   for file in CandleForge.dll CandleForge.runtimeconfig.json verify-window.sh repair-window.py; do
       test -s "$previous/$file"
   done
   test -L "$base/market-data"
   /opt/dotnet/current/dotnet "$previous/CandleForge.dll" --help >/dev/null
   exec 9>"$base/.deploy.lock"
   flock --wait 120 9
   link_dir=$(mktemp -d "$base/.market-data-link-XXXXXX")
   ln -s "$previous" "$link_dir/current"
   mv -Tf "$link_dir/current" "$base/market-data"
   rmdir "$link_dir"
   ROLLBACK
   ```

   Keep the additive V13 schema and registry rows, candles, coverage, provenance,
   checkpoints and audits intact. Do not execute a down migration to change scheduling.

3. Restore the intended legacy timers only after verifying the CLI and legacy
   units. Reload systemd if the administrator changed unit files.

   ```bash
   sudo bash "$helper" "$environment" resume legacy BTCUSDT
   systemctl list-timers "candle-forge-*-$environment@BTCUSDT.timer" --all
   sudo journalctl -u "candle-forge-sync-$environment@BTCUSDT.service" -n 60 --no-pager
   ```

   For customized legacy operation schedules, enable the recorded subset explicitly
   after confirming all central services and queued jobs are stopped; the example
   helper enables all four operations for each specified symbol. Legacy timers use
   their explicit symbols independently of registry enablement. Additional series
   introduced after cutover retain their data and must be maintained according to
   the reviewed rollback plan. To return to central scheduling, repeat the cutover
   after restoring the V13-capable CLI and confirming registry state.

## Operations and recovery

```bash
systemctl list-timers 'candle-forge-*-staging.timer' --all
sudo journalctl -u candle-forge-sync-staging.service -n 60 --no-pager
systemctl show candle-forge-sync-staging.service -p Result -p ExecMainStatus
```

Batch exit 0 means success/no work, 1 operational failure, 2 unresolved/deferred,
4 busy and 130 cancellation. See the [batch result contract](market-series-maintenance.md#batch-results).
Persistent timers trigger a missed schedule once after restart. Daily verification
and repair select the previous UTC window at invocation time. After a multi-day
outage, verify and repair each missed day explicitly using bounded ranges. A sync
cursor establishes processed REST progress; documented coverage establishes the
expectations used by gap detection.

To pause maintenance for a registry-independent deployment, use the helper with
`pause central`, confirm the services are drained, deploy, and `resume central`.
For legacy scheduling use `pause legacy SYMBOL...` and `resume legacy SYMBOL...`.

## Verification status

Local verification on 2027-01-02 passed the Release build (zero warnings/errors),
Flyway V13 migrate/validate and all 434 .NET tests against disposable PostgreSQL
19.0. The Ubuntu systemd 255 tests checked all 16 central units and UTC calendars,
with the VPS executable substituted in offline verification only. The actual unit
paths, service accounts, sandboxing and timer linkage were separately asserted.
Real `systemctl --root` enable/disable checked central and legacy template links in
an isolated filesystem; guarded cutover and rollback tests used mocked runtime
states. The web and market-data deployment tests passed, including incomplete
artifacts, missing CLI commands, failed copies and atomic release rollback. A real
CLI publish and package inspection verified 32 central and legacy units, the helper
and four batch commands. The database and test fixtures were removed.

The original BTCUSDT staging timer and bounded recovery were verified by the
operator on 2026-12-31. The cursor advanced from 09:35 to 09:56 UTC with zero
missing opening minutes in the recovered range. Verify and repair returned 2 for
unknown coverage. The central units require the staging checklist above before
production activation.
