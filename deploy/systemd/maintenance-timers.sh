#!/usr/bin/env bash
set -euo pipefail

usage() {
    echo 'Usage: maintenance-timers.sh staging|production pause|resume central|legacy [SYMBOL ...]' >&2
    exit 1
}

[[ $# -ge 3 ]] || usage
environment=$1
action=$2
mode=$3
shift 3
case "$environment" in staging|production) ;; *) usage ;; esac
case "$action" in pause|resume) ;; *) usage ;; esac
case "$mode" in
    central) [[ $# == 0 ]] || usage ;;
    legacy) [[ $# -gt 0 ]] || usage ;;
    *) usage ;;
esac

operations=(sync verify repair status)
timers=()
services=()
opposite=()
for operation in "${operations[@]}"; do
    prefix="candle-forge-$operation-$environment"
    if [[ "$mode" == central ]]; then
        timers+=("$prefix.timer")
        services+=("$prefix.service")
        opposite+=("$prefix@*.timer" "$prefix@*.service")
    else
        for symbol in "$@"; do
            [[ "$symbol" =~ ^[A-Z0-9]{2,}$ ]] || usage
            timers+=("$prefix@$symbol.timer")
            services+=("$prefix@$symbol.service")
        done
        opposite+=("$prefix.timer" "$prefix.service")
    fi
    # Older staging installations may still have pre-environment instance names.
    if [[ "$environment" == staging ]]; then
        opposite+=("candle-forge-$operation@*.timer" "candle-forge-$operation@*.service")
    fi
done

if [[ "$action" == pause ]]; then
    # Disabling timers stops future dispatch without interrupting running child jobs.
    systemctl disable --now "${timers[@]}"
    deadline=$((SECONDS + 3900))
    for service in "${services[@]}"; do
        while true; do
            state=$(systemctl show --property=ActiveState --value "$service")
            case "$state" in
                inactive|failed)
                    job=$(systemctl show --property=Job --value "$service")
                    [[ -z "$job" || "$job" == 0 ]] && break
                    ;;
                active|activating|deactivating|reloading|refreshing) ;;
                *) echo "Unknown service state for $service: $state" >&2; exit 1 ;;
            esac
            if (( SECONDS >= deadline )); then
                echo "Timed out draining $service. Timers remain disabled." >&2
                exit 1
            fi
            sleep 2
        done
    done
    echo "Paused and drained $environment $mode maintenance."
    exit 0
fi

# Inventory all opposing instances, including symbols not listed by the operator.
# An enabled timer can fire after reboot even if it is currently inactive.
# systemd reports a template as indirect when an instance has an enablement link.
unit_files=$(systemctl list-unit-files --no-legend --no-pager --type=service,timer)
for pattern in "${opposite[@]}"; do
    while read -r unit state remainder; do
        if [[ "$unit" == $pattern && "$state" =~ ^(enabled|enabled-runtime|indirect)$ ]]; then
            echo "Opposing maintenance unit is enabled: $unit ($state)" >&2
            exit 1
        fi
    done <<< "$unit_files"
done
running=$(systemctl list-units --plain --no-legend --no-pager --state=active,activating,deactivating,reloading "${opposite[@]}")
queued=$(systemctl list-jobs --no-legend --no-pager)
for pattern in "${opposite[@]}"; do
    while read -r job unit remainder; do
        if [[ "$unit" == $pattern ]]; then
            echo "Opposing maintenance job is queued: $unit" >&2
            exit 1
        fi
    done <<< "$queued"
done
if [[ -n "$running" ]]; then
    echo "Opposing maintenance units are still active for $environment:" >&2
    printf '%s\n' "$running" >&2
    exit 1
fi
systemctl enable --now "${timers[@]}"
echo "Enabled $environment $mode maintenance timers."
