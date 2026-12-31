#!/usr/bin/env bash
set -euo pipefail
# Flyway configuration and diagnostics can contain credentials. Also disable caller-supplied tracing.
set +x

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
        api_dir=/opt/candleforge-production/api
        frontend_dir=/var/www/candleforge
        service=candleforge-api.service
        api_url=http://127.0.0.1:5080
        public_url=https://candleforge.blackwidow.work
        ;;
    *) echo 'Usage: deploy-web.sh staging|production' >&2; exit 1 ;;
esac

for tool in rsync curl systemctl sudo flock flyway grep; do
    command -v "$tool" > /dev/null
done
test -s artifacts/api/CandleForge.Api.dll
test -s artifacts/api/CandleForge.Api.runtimeconfig.json
test -s artifacts/api/flyway.conf
test -d artifacts/api/database/migrations
shopt -s nullglob
migrations=(artifacts/api/database/migrations/V*__*.sql)
if (( ${#migrations[@]} == 0 )); then
    echo 'The API artifact must include versioned database migrations.' >&2
    exit 1
fi
if [[ -z "${FLYWAY_DEPLOY_CONFIG:-}" || ! -r "$FLYWAY_DEPLOY_CONFIG" || ! -s "$FLYWAY_DEPLOY_CONFIG" ]]; then
    echo 'Bind the environment-specific Flyway secret-file credential before deployment.' >&2
    exit 1
fi
# Require explicit connection keys rather than falling back to an agent's default database.
for setting in url user password; do
    if ! grep -Eq "^flyway\.$setting=.+" "$FLYWAY_DEPLOY_CONFIG"; then
        echo 'The Flyway secret file must define flyway.url, flyway.user and flyway.password.' >&2
        exit 1
    fi
done
api_artifact=$(cd artifacts/api && pwd)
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
# Do not deploy new binaries or restart the old service after a failed/partial schema upgrade.
(
    migration_config=$FLYWAY_DEPLOY_CONFIG
    # Environment variables override config files. Test-database or agent settings must not redirect deployment.
    for variable in "${!FLYWAY_@}"; do
        unset "$variable"
    done
    for action in migrate validate; do
        if ! flyway "-configFiles=$api_artifact/flyway.conf,$migration_config" \
            "-locations=filesystem:$api_artifact/database/migrations" \
            -target=latest -baselineOnMigrate=false -cleanDisabled=true \
            -validateOnMigrate=true -validateMigrationNaming=true -failOnMissingLocations=true \
            "$action" > /dev/null 2>&1; then
            echo "Flyway $action failed for $1. The service remains stopped; no new files were deployed." >&2
            exit 1
        fi
    done
)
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
