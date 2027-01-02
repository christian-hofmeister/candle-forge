#!/usr/bin/env bash
set -euo pipefail

case "${1:-}" in
    staging) base=/opt/candleforge-staging ;;
    production) base=/opt/candleforge-production ;;
    *) echo 'Usage: deploy-market-data.sh staging|production' >&2; exit 1 ;;
esac

destination="$base/market-data"
releases="$base/market-data-releases"
artifact=artifacts/publish

for tool in rsync flock dotnet; do
    command -v "$tool" > /dev/null
done
for file in CandleForge.dll CandleForge.runtimeconfig.json COMMIT verify-window.sh repair-window.py systemd/maintenance-timers.sh; do
    if [[ ! -s "$artifact/$file" ]]; then
        echo "Missing market-data artifact: $file" >&2
        exit 1
    fi
done
# Require a complete portable unit set, including the legacy rollback templates.
for environment in staging production; do
    for operation in sync verify repair status; do
        for suffix in .service .timer @.service @.timer; do
            file="systemd/$environment/candle-forge-$operation-$environment$suffix"
            if [[ ! -s "$artifact/$file" ]]; then
                echo "Missing market-data artifact: $file" >&2
                exit 1
            fi
        done
    done
    if [[ ! -s "$artifact/systemd/$environment/market-data.env.example" ]]; then
        echo "Missing market-data configuration example for $environment" >&2
        exit 1
    fi
done
if [[ ! -L "$destination" || ! -d "$destination" || ! -d "$releases" || ! -w "$releases" || ! -w "$base" ]]; then
    echo "Provision $releases and the $destination symlink before deployment." >&2
    exit 1
fi
commit=$(cat "$artifact/COMMIT")
if [[ ! "$commit" =~ ^[0-9a-f]{40}$ ]]; then
    echo 'Invalid artifact commit identifier.' >&2
    exit 1
fi

# Share the web deployment lock across Jenkins workspaces for this environment.
exec 9>"$base/.deploy.lock"
flock --wait 120 9

# Publish into a new directory. Existing jobs can continue using the previous release.
release=$(mktemp -d "$releases/${commit}-XXXXXX")
rsync -a --no-owner --no-group --chmod=D755,F644 "$artifact/" "$release/"
chmod 755 "$release"
# Help does not connect to the database or import data.
help=$(dotnet "$release/CandleForge.dll" --help)
for operation in sync verify repair status; do
    if ! grep -Fq "$operation-all" <<< "$help"; then
        echo "Market-data CLI is missing $operation-all." >&2
        exit 1
    fi
done
link_dir=$(mktemp -d "$base/.market-data-link-XXXXXX")
ln -s "$release" "$link_dir/current"
mv -Tf "$link_dir/current" "$destination"
rmdir "$link_dir"
echo "Market-data CLI deployed to $destination ($commit)."
