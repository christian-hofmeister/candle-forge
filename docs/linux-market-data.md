# Linux market data scheduling

The units in `deploy/systemd/staging` and `deploy/systemd/production`
target separate installations. Each instance name is a Binance Spot symbol
such as BTCUSDT. Both environments use the shared scripts in `deploy/systemd`.

| Setting | Staging | Production |
| --- | --- | --- |
| Unit suffix | -staging | -production |
| CLI directory | /opt/candleforge-staging/market-data | /opt/candleforge-production/market-data |
| Environment file | /etc/candleforge-staging/market-data.env | /etc/candleforge-production/market-data.env |
| Linux account | candleforge-data | candleforge-production-data |
| Database | candleforge_staging | candleforge |

| Operation | Schedule in UTC |
| --- | --- |
| Sync | Every five minutes |
| Verify | 02:15 daily |
| Repair | 02:45 daily |
| Status | 03:30 daily |

For example, the sync timers are named
`candle-forge-sync-staging@BTCUSDT.timer` and
`candle-forge-sync-production@BTCUSDT.timer`.
The service definitions load their own environment file and run under their
own Linux account. Each timer points to the service with the same name.

## Installation

Apply Flyway through V12 to the target database. Publish the CLI for Linux with
`dotnet publish src/CandleForge/CandleForge.csproj -c Release -r linux-x64 --self-contained false`.
The VPS needs the matching .NET runtime, Bash, Python 3 and GNU date.
Place the published files and the shared verify-window.sh and repair-window.py
scripts in the target CLI directory. Keep them owned by root and readable by
the corresponding service account.

Create the corresponding unprivileged Linux account if it does not exist.
For production, use the following command

```bash
sudo useradd --system --user-group --no-create-home --shell /usr/sbin/nologin candleforge-production-data
```

Copy the appropriate market-data.env.example values into the target
environment file and supply the actual database credentials securely.
Use root ownership and mode 0600. The examples use the current VPS database
host and port. Adjust them for the target installation. Never commit secrets.
Set VERIFY_MINUTES=1440 for daily operation. Smaller values select that many
minutes before midnight UTC.

Install the service and timer files from the target environment directory into
/etc/systemd/system with mode 0644. Run sudo systemctl daemon-reload.
Initialize each series once with sync SYMBOL START_UTC using the target
configuration and an explicit baseline. Subsequent syncs use the stored cursor.

For staging, enable the instances with

```bash
sudo systemctl enable --now candle-forge-sync-staging@BTCUSDT.timer
sudo systemctl enable --now candle-forge-verify-staging@BTCUSDT.timer
sudo systemctl enable --now candle-forge-repair-staging@BTCUSDT.timer
sudo systemctl enable --now candle-forge-status-staging@BTCUSDT.timer
```

Use the production names only after preparing the production installation,
account, database and configuration.

## Migrating existing staging timers

The earlier staging installation used names without -staging. Install the new
staging units and run sudo systemctl daemon-reload first. Stop and disable the
old timers for each instrument. Allow any running services to finish before
enabling the new timers.

```bash
sudo systemctl disable --now candle-forge-sync@BTCUSDT.timer
sudo systemctl disable --now candle-forge-verify@BTCUSDT.timer
sudo systemctl disable --now candle-forge-repair@BTCUSDT.timer
systemctl list-units 'candle-forge-*@BTCUSDT.service' --all
```

Enable the new staging timers using the commands above. Check their journals
and schedules before removing the old unit files. To revert, disable the new
timers before re-enabling the old ones. Persistent timers can trigger
immediately after a missed schedule.

## Operations and recovery

Use the following commands to inspect schedules and results

```bash
systemctl list-timers 'candle-forge-*-staging@*' --all
sudo journalctl -u candle-forge-sync-staging@BTCUSDT.service -n 60 --no-pager
systemctl show candle-forge-sync-staging@BTCUSDT.service -p Result -p ExecMainStatus
```

Substitute verify or repair for the other jobs. Verification and repair return
exit code 2 for unknown coverage or unresolved findings. systemd records these
runs as failed. Scheduled repair handles confirmed missing intervals in batches
of at most 1,000 minutes. It skips unknown coverage and invalid values.

To simulate a sync interruption, stop the timer and wait for any active sync
service to finish. Start the service manually, inspect its journal and the
committed cursor, then start the timer again. Interrupted syncs resume from
committed progress on the next attempt.

Persistent timers trigger a missed schedule once after restart. Daily jobs
select the previous UTC day at invocation time. After a multi-day outage,
verify and repair each missed day explicitly using bounded ranges. Document
coverage from evidence before expecting gap detection. A sync cursor alone
does not establish completeness.

To roll back scheduling, stop and disable each affected timer. Inspect running
services before replacing files. Restore the previous published files and
units, run sudo systemctl daemon-reload, and review the schedule before
re-enabling timers. Committed database changes retain their audits.

## Staging validation

The staging operator reported successful live REST sync and timer execution,
manual verify and repair runs, and a bounded recovery test on 2026-12-31.
The sync cursor advanced from 09:35 to 09:56 UTC after the pause. A query
confirmed zero missing opening minutes from 09:35 through 09:55 UTC.
The timer was restarted. Verify and repair returned 2 because coverage was
unknown; no confirmed gaps were available for automatic repair. Daily timer
execution and production deployment still require observation.
