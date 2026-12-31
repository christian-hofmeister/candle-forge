# Linux market data scheduling

The units in `deploy/systemd` target the staging installation on the VPS.
Each instance name is a Binance Spot symbol such as `BTCUSDT`. The service
uses the existing .NET CLI, PostgreSQL writer leases and REST throttling.

| Timer | Schedule in UTC | Operation |
| --- | --- | --- |
| `candle-forge-sync@BTCUSDT.timer` | Every five minutes | Resume sync from the committed cursor |
| `candle-forge-verify@BTCUSDT.timer` | 02:15 daily | Verify the previous UTC day |
| `candle-forge-repair@BTCUSDT.timer` | 02:45 daily | Verify the window and repair confirmed missing intervals |

`VERIFY_MINUTES=1440` selects the previous UTC day ending at midnight.
Smaller values select that many minutes before midnight. The repair script
skips unknown coverage and invalid values. It splits confirmed gaps into
requests of at most 1,000 minutes. Verification and repair return exit code
2 for unknown coverage or unresolved findings. systemd records these runs as
failed so operators can inspect the journal. A repair attempt can also return
2 after writing changes if verification still reports unknown coverage.

## Installation on staging

Apply Flyway through V8 to the staging database before starting jobs. Publish
the CLI for Linux with `dotnet publish src/CandleForge/CandleForge.csproj -c Release -r linux-x64 --self-contained false`.
The VPS needs the matching .NET runtime, Bash, Python 3 and GNU date. Place the
published files and `verify-window.sh` and `repair-window.py` under
`/opt/candleforge-staging/market-data`. Keep them owned by root and readable by
`candleforge-data`. Install the `.service` and `.timer` files from
`deploy/systemd` into `/etc/systemd/system` with mode 0644.

Create the unprivileged `candleforge-data` account. Store the staging
connection string in `Database__ConnectionString` in
`/etc/candleforge-staging/market-data.env`, owned by root with mode 0600.
Set `VERIFY_MINUTES=1440` for daily operation. Use database credentials scoped
to the required staging operations. Keep production credentials and units
separate. The staging units contain fixed staging paths.

Run `sudo systemctl daemon-reload` after installation. Initialize each series
once with `sync SYMBOL START_UTC` using the staging configuration and an
explicit baseline. Choose that baseline before enabling the timer. Subsequent
syncs use the stored cursor. Enable the three timer instances with
`sudo systemctl enable --now candle-forge-<operation>@BTCUSDT.timer`, replacing
`<operation>` with `sync`, `verify` and `repair` in separate commands.

## Operations and recovery

Use `systemctl list-timers 'candle-forge-*@*' --all` to inspect schedules and
`sudo journalctl -u candle-forge-sync@BTCUSDT.service -n 60 --no-pager` to
inspect a run. Substitute `verify` or `repair` for the other jobs. Inspect
`systemctl show UNIT -p Result -p ExecMainStatus` for the last result.

Use `sudo systemctl stop candle-forge-sync@BTCUSDT.timer` to pause scheduling.
Wait for any active sync service to finish. Start the service manually with
`sudo systemctl start candle-forge-sync@BTCUSDT.service`, inspect its journal
and the committed cursor, then start the timer again. A failed or interrupted
sync resumes from committed progress on the next attempt.

`Persistent=true` triggers a missed timer once after restart. Daily jobs
select the previous UTC day at invocation time. After a multi-day outage,
verify and repair each missed day explicitly using the CLI and bounded ranges.
Confirm the series baseline and documented coverage first. Unknown coverage
requires evidence before gaps can be identified. The sync cursor alone does
not establish completeness.

To roll back scheduling, stop and disable each affected timer with
`sudo systemctl disable --now UNIT.timer`. Inspect any running service before
replacing its files. Restore the previous published files and units, run
`sudo systemctl daemon-reload`, and review the schedule before enabling it.
Database changes already committed remain in place and retain their audits.

## Staging validation

The staging operator reported successful live REST sync and timer execution,
manual verify and repair runs, and a bounded recovery test on 2026-12-31.
The sync cursor advanced from 09:35 to 09:56 UTC after the pause. A query
confirmed zero missing opening minutes from 09:35 through 09:55 UTC.
The timer was restarted. Verify and repair returned 2 because coverage was
unknown; no confirmed gaps were available for the automatic repair. Daily
timer executions and production deployment still require observation.
