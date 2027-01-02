#!/usr/bin/env bash
set -euo pipefail

repository=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
temporary_root=$(cd "${TMPDIR:-/tmp}" && pwd -P)
fixture=$(mktemp -d "$temporary_root/candle-forge-systemd.XXXXXXXX")
cleanup() {
    case "$fixture" in
        "$temporary_root"/candle-forge-systemd.*) rm -rf -- "$fixture" ;;
        *) echo 'Refusing to remove a fixture outside the test temporary directory.' >&2; return 1 ;;
    esac
}
trap cleanup EXIT
mkdir -p "$fixture/bin" "$fixture/units"

# Check the actual VPS contracts before substituting the executable for offline verification.
python3 - "$repository/deploy/systemd" <<'PY'
import configparser
from pathlib import Path
import sys

root = Path(sys.argv[1])
operations = {
    "sync": ("*-*-* *:00/5:00 UTC", "15min"),
    "verify": ("*-*-* 02:15:00 UTC", "15min"),
    "repair": ("*-*-* 02:45:00 UTC", "30min"),
    "status": ("*-*-* 03:30:00 UTC", "60min"),
}

def unit(path, strict=True):
    config = configparser.ConfigParser(interpolation=None, strict=strict)
    config.optionxform = str
    with path.open() as file:
        config.read_file(file)
    return config

for environment, account in (("staging", "candleforge-data"), ("production", "candleforge-production-data")):
    directory = root / environment
    base = f"/opt/candleforge-{environment}/market-data"
    for operation, (schedule, timeout) in operations.items():
        name = f"candle-forge-{operation}-{environment}"
        service = unit(directory / f"{name}.service")
        legacy = unit(directory / f"{name}@.service", strict=False)
        assert dict(service["Service"]) == {
            "Type": "oneshot", "User": account, "Group": account,
            "WorkingDirectory": base,
            "EnvironmentFile": f"/etc/candleforge-{environment}/market-data.env",
            "Environment": "DOTNET_ROOT=/opt/dotnet/current",
            "ExecStart": f"/opt/dotnet/current/dotnet {base}/CandleForge.dll {operation}-all",
            "TimeoutStartSec": timeout, "MemoryMax": "512M", "CPUQuota": "50%",
            "NoNewPrivileges": "true", "PrivateTmp": "true", "ProtectSystem": "strict", "ProtectHome": "true",
        }
        assert service["Unit"]["Wants"] == service["Unit"]["After"] == "network-online.target"
        assert legacy["Service"]["TimeoutStartSec"] == timeout
        timer = unit(directory / f"{name}.timer")
        legacy_timer = unit(directory / f"{name}@.timer")
        expected = {"OnCalendar": schedule, "Persistent": "true", "Unit": f"{name}.service"}
        if operation == "sync":
            expected["AccuracySec"] = "1s"
        assert dict(timer["Timer"]) == expected
        assert timer["Install"]["WantedBy"] == "timers.target"
        assert legacy_timer["Timer"]["OnCalendar"] == schedule
        assert legacy_timer["Timer"]["Unit"] == f"{name}@%i.service"
print("Central service/timer configuration contracts passed.")
PY

# CI has no VPS dotnet path. Substitute only that executable in a temporary copy;
# systemd still parses the real directive set, service linkage and calendars.
for environment in staging production; do
    for operation in sync verify repair status; do
        name="candle-forge-$operation-$environment"
        sed 's|^ExecStart=/opt/dotnet/current/dotnet |ExecStart=/usr/bin/true |' \
            "$repository/deploy/systemd/$environment/$name.service" > "$fixture/units/$name.service"
        cp "$repository/deploy/systemd/$environment/$name.timer" "$fixture/units/"
    done
done
chmod 0644 "$fixture/units/"*.service "$fixture/units/"*.timer
systemd-analyze verify "$fixture/units/"*.service "$fixture/units/"*.timer
for schedule in '*-*-* *:00/5:00 UTC' '*-*-* 02:15:00 UTC' '*-*-* 02:45:00 UTC' '*-*-* 03:30:00 UTC'; do
    systemd-analyze calendar "$schedule" > /dev/null
done

# Exercise real systemctl enable/disable and wildcard detection in a disposable
# filesystem root. No running manager, host service or timer is changed.
unit_root="$fixture/root/etc/systemd/system"
mkdir -p "$unit_root"
printf '[Unit]\nDescription=Fixture timers\n' > "$unit_root/timers.target"
for environment in staging production; do
    install -m 0644 "$repository/deploy/systemd/$environment/"*.service "$unit_root/"
    install -m 0644 "$repository/deploy/systemd/$environment/"*.timer "$unit_root/"
    legacy="candle-forge-sync-$environment@BTCUSDT.timer"
    systemctl --root="$fixture/root" enable "$legacy"
    inventory=$(systemctl --root="$fixture/root" list-unit-files --no-legend)
    grep -Eq "candle-forge-sync-$environment@\.timer[[:space:]]+indirect" <<< "$inventory"
    [[ "$(systemctl --root="$fixture/root" is-enabled "$legacy")" == enabled ]]
    systemctl --root="$fixture/root" disable "$legacy"
    inventory=$(systemctl --root="$fixture/root" list-unit-files --no-legend)
    grep -Eq "candle-forge-sync-$environment@\.timer[[:space:]]+disabled" <<< "$inventory"
    for operation in sync verify repair status; do
        timer="candle-forge-$operation-$environment.timer"
        systemctl --root="$fixture/root" enable "$timer"
        [[ -L "$unit_root/timers.target.wants/$timer" ]]
        systemctl --root="$fixture/root" disable "$timer"
        [[ ! -L "$unit_root/timers.target.wants/$timer" ]]
    done
done

cat > "$fixture/bin/systemctl" <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
printf '%s\n' "$*" >> "$TIMER_TEST_EVENTS"
case "$1" in
    disable|enable) [[ "$2" == --now ]] ;;
    show)
        if [[ "$2" == --property=Job ]]; then
            if [[ "${TIMER_TEST_PENDING:-}" == yes && ! -f "$TIMER_TEST_STATE" ]]; then
                touch "$TIMER_TEST_STATE"
                echo 99
            fi
        elif [[ "${TIMER_TEST_STATE_FAILURE:-}" == yes ]]; then
            exit 1
        elif [[ "${TIMER_TEST_RUNNING:-}" == yes && ! -f "$TIMER_TEST_STATE" ]]; then
            touch "$TIMER_TEST_STATE"
            echo activating
        else
            echo inactive
        fi
        ;;
    list-unit-files) printf '%s' "${TIMER_TEST_ENABLED:-}" ;;
    list-units) printf '%s' "${TIMER_TEST_ACTIVE:-}" ;;
    list-jobs) printf '%s' "${TIMER_TEST_QUEUED:-}" ;;
    *) exit 1 ;;
esac
STUB
printf '#!/usr/bin/env bash\nexit 0\n' > "$fixture/bin/sleep"
chmod +x "$fixture/bin/"*
export PATH="$fixture/bin:$PATH" TIMER_TEST_EVENTS="$fixture/events" TIMER_TEST_STATE="$fixture/state"
helper="$repository/deploy/systemd/maintenance-timers.sh"

for environment in staging production; do
    : > "$TIMER_TEST_EVENTS"
    rm -f "$TIMER_TEST_STATE"
    TIMER_TEST_RUNNING=yes bash "$helper" "$environment" pause legacy BTCUSDT ETHUSDT
    [[ "$(head -n 1 "$TIMER_TEST_EVENTS")" == "disable --now candle-forge-sync-$environment@BTCUSDT.timer candle-forge-sync-$environment@ETHUSDT.timer candle-forge-verify-$environment@BTCUSDT.timer candle-forge-verify-$environment@ETHUSDT.timer candle-forge-repair-$environment@BTCUSDT.timer candle-forge-repair-$environment@ETHUSDT.timer candle-forge-status-$environment@BTCUSDT.timer candle-forge-status-$environment@ETHUSDT.timer" ]]
    [[ "$(grep -c 'show --property=ActiveState' "$TIMER_TEST_EVENTS")" == 9 ]]
    bash "$helper" "$environment" resume central
    [[ "$(tail -n 1 "$TIMER_TEST_EVENTS")" == "enable --now candle-forge-sync-$environment.timer candle-forge-verify-$environment.timer candle-forge-repair-$environment.timer candle-forge-status-$environment.timer" ]]

    : > "$TIMER_TEST_EVENTS"
    rm -f "$TIMER_TEST_STATE"
    TIMER_TEST_PENDING=yes bash "$helper" "$environment" pause central
    [[ "$(grep -c 'show --property=Job' "$TIMER_TEST_EVENTS")" == 5 ]]
    bash "$helper" "$environment" resume legacy BTCUSDT
    [[ "$(tail -n 1 "$TIMER_TEST_EVENTS")" == "enable --now candle-forge-sync-$environment@BTCUSDT.timer candle-forge-verify-$environment@BTCUSDT.timer candle-forge-repair-$environment@BTCUSDT.timer candle-forge-status-$environment@BTCUSDT.timer" ]]

    # Refuse to resume when even one opposing unit is enabled, active or queued.
    for variable in TIMER_TEST_ENABLED TIMER_TEST_ACTIVE TIMER_TEST_QUEUED; do
        : > "$TIMER_TEST_EVENTS"
        case "$variable" in
            TIMER_TEST_ENABLED) opposing="candle-forge-sync-$environment@.timer indirect enabled" ;;
            TIMER_TEST_ACTIVE) opposing="candle-forge-sync-$environment@SOLUSDT.service loaded active running" ;;
            TIMER_TEST_QUEUED) opposing="42 candle-forge-sync-$environment@SOLUSDT.service start waiting" ;;
        esac
        if env "$variable=$opposing" bash "$helper" "$environment" resume central; then
            echo "Resume accepted opposing $variable state." >&2
            exit 1
        fi
        ! grep -q '^enable ' "$TIMER_TEST_EVENTS"
    done
    : > "$TIMER_TEST_EVENTS"
    if TIMER_TEST_ACTIVE="candle-forge-status-$environment.service active running" bash "$helper" "$environment" resume legacy BTCUSDT; then
        echo 'Rollback accepted a running central service.' >&2
        exit 1
    fi
    ! grep -q '^enable ' "$TIMER_TEST_EVENTS"
    if TIMER_TEST_STATE_FAILURE=yes bash "$helper" "$environment" pause central; then
        echo 'Drain accepted an unavailable service state.' >&2
        exit 1
    fi
done

: > "$TIMER_TEST_EVENTS"
if bash "$helper" staging resume legacy btcusdt; then exit 1; fi
[[ ! -s "$TIMER_TEST_EVENTS" ]]
echo 'Systemd verification, cutover, drain and rollback guards passed.'
