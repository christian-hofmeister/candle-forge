#!/usr/bin/env bash
set -euo pipefail

instrument="${1:?Instrument required}"
minutes="${VERIFY_MINUTES:-1440}"

if [[ ! "$minutes" =~ ^[1-9][0-9]{0,4}$ ]] || (( minutes > 10080 )); then
    echo "VERIFY_MINUTES must be between 1 and 10080." >&2
    exit 1
fi

end_epoch=$(date -u -d "$(date -u +%F) 00:00:00" +%s)
start_epoch=$(( end_epoch - minutes * 60 ))

start=$(date -u -d "@$start_epoch" '+%Y-%m-%dT%H:%M:%SZ')
end=$(date -u -d "@$end_epoch" '+%Y-%m-%dT%H:%M:%SZ')

exec /opt/dotnet/current/dotnet "$CANDLEFORGE_CLI" \
    verify binance-spot "$instrument" 60 "$start" "$end"
