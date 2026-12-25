#!/usr/bin/env bash
set -euo pipefail

# Keep destinations fixed: --delete must only touch dedicated build directories.
case "${1:-}" in
    staging)
        api_dir=/opt/candleforge-staging/api
        frontend_dir=/var/www/candleforge-staging
        service=candleforge-staging-api.service
        api_url=http://127.0.0.1:5081
        public_url=https://candleforge-staging.blackwidow.work
        ;;
    production)
        api_dir=/opt/candleforge/api
        frontend_dir=/var/www/candleforge
        service=candleforge-api.service
        api_url=http://127.0.0.1:5080
        public_url=https://candleforge.blackwidow.work
        ;;
    *) echo 'Usage: deploy-web.sh staging|production' >&2; exit 1 ;;
esac

for tool in rsync curl systemctl sudo flock; do
    command -v "$tool" > /dev/null
done
test -s artifacts/api/CandleForge.Api.dll
test -s artifacts/api/CandleForge.Api.runtimeconfig.json
test -s src/CandleForge.Admin/dist/index.html
for directory in "$api_dir" "$frontend_dir"; do
    test -d "$directory"
    test -w "$directory"
    test ! -L "$directory"
done
test "$(systemctl show --property=LoadState --value "$service")" = loaded

# Tag jobs have separate Jenkins workspaces; serialize writes to the same target.
exec 9>"$(dirname "$api_dir")/.deploy.lock"
flock --wait 120 9

# Configuration and secrets belong outside these synchronized directories.
sudo -n systemctl stop "$service"
rsync -a --no-owner --no-group --delete --chmod=D755,F644 artifacts/api/ "$api_dir/"
sudo -n systemctl start "$service"

curl --fail --silent --show-error --retry 10 --retry-connrefused \
    --retry-delay 2 --connect-timeout 2 --max-time 5 "$api_url/api/health"

# Publish the UI only after the new API is responding.
rsync -a --no-owner --no-group --delete --chmod=D755,F644 \
    src/CandleForge.Admin/dist/ "$frontend_dir/"
curl --fail --silent --show-error --connect-timeout 5 --max-time 15 \
    "$public_url/api/health"
curl --fail --silent --show-error --connect-timeout 5 --max-time 15 \
    --output /dev/null "$public_url/"
