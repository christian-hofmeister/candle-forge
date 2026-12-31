#!/usr/bin/env bash
set -euo pipefail
set +x

# Exercise deployment ordering and failures without real services, credentials or fixed VPS directories.
repository=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
temporary_root=$(cd "${TMPDIR:-/tmp}" && pwd -P)
fixture=$(mktemp -d "$temporary_root/candle-forge-deploy.XXXXXXXX")
cleanup() {
    case "$fixture" in
        "$temporary_root"/candle-forge-deploy.*) rm -rf -- "$fixture" ;;
        *) echo 'Refusing to remove a fixture outside the deployment-test temporary directory.' >&2; return 1 ;;
    esac
}
trap cleanup EXIT
mkdir -p "$fixture/bin" "$fixture/work/artifacts/api/database/migrations" \
    "$fixture/work/src/CandleForge.Admin/dist" "$fixture/staging/api" "$fixture/production/api" \
    "$fixture/staging-ui" "$fixture/production-ui"

sed -e "s|/opt/candleforge-staging/api|$fixture/staging/api|g" \
    -e "s|/opt/candleforge-production/api|$fixture/production/api|g" \
    -e "s|/var/www/candleforge-staging|$fixture/staging-ui|g" \
    -e "s|/var/www/candleforge|$fixture/production-ui|g" \
    "$repository/ci/deploy-web.sh" > "$fixture/deploy-web.sh"

for artifact in CandleForge.Api.dll CandleForge.Api.runtimeconfig.json flyway.conf database/migrations/V1__Fixture.sql; do
    printf 'fixture\n' > "$fixture/work/artifacts/api/$artifact"
done
printf 'fixture\n' > "$fixture/work/src/CandleForge.Admin/dist/index.html"
for environment in staging production; do
    cat > "$fixture/$environment.conf" <<EOF
flyway.url=jdbc:postgresql://localhost/$environment
flyway.user=fixture
flyway.password=SECRET_SENTINEL
EOF
done

cat > "$fixture/bin/stub" <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
tool=${0##*/}
case "$tool" in
    systemctl)
        [[ "$*" == show* ]]
        printf 'loaded\n'
        ;;
    sudo)
        [[ "$1" == -n && "$2" == systemctl ]]
        printf '%s:%s\n' "$3" "$4" >> "$DEPLOY_TEST_EVENTS"
        ;;
    flock)
        printf 'lock\n' >> "$DEPLOY_TEST_EVENTS"
        ;;
    flyway)
        action=${!#}
        printf '%s\n' "$action" >> "$DEPLOY_TEST_EVENTS"
        # Connection/target variables from other pipeline stages must not override the credential file.
        [[ -z "${FLYWAY_URL+x}${FLYWAY_USER+x}${FLYWAY_PASSWORD+x}${FLYWAY_TARGET+x}${FLYWAY_LOCATIONS+x}${FLYWAY_SCHEMAS+x}${FLYWAY_CONFIG_FILES+x}" ]]
        [[ "$*" == *"$DEPLOY_TEST_CONFIG"* && "$*" == *'artifacts/api/database/migrations'* ]]
        [[ "$*" == *'-target=latest'* && "$*" == *'-baselineOnMigrate=false'* && "$*" == *'-cleanDisabled=true'* ]]
        if [[ "${DEPLOY_TEST_FAILURE:-}" == "$action" ]]; then
            echo 'SECRET_SENTINEL: connection details must not reach the deployment log' >&2
            exit 1
        fi
        ;;
    rsync)
        if [[ "$*" == *'artifacts/api/'* ]]; then
            printf 'copy-api\n' >> "$DEPLOY_TEST_EVENTS"
        else
            printf 'copy-ui\n' >> "$DEPLOY_TEST_EVENTS"
        fi
        ;;
    curl)
        printf 'health\n' >> "$DEPLOY_TEST_EVENTS"
        ;;
    *) exit 1 ;;
esac
STUB
for tool in systemctl sudo flock flyway rsync curl; do
    cp "$fixture/bin/stub" "$fixture/bin/$tool"
    chmod +x "$fixture/bin/$tool"
done

export PATH="$fixture/bin:$PATH"
export DEPLOY_TEST_EVENTS="$fixture/events"
export DEPLOY_TEST_FAILURE=''
# Deliberately hostile inherited settings stand in for stale integration-test/agent configuration.
export FLYWAY_URL=jdbc:postgresql://wrong-host/test FLYWAY_USER=wrong FLYWAY_PASSWORD=wrong
export FLYWAY_TARGET=1 FLYWAY_LOCATIONS=filesystem:wrong FLYWAY_SCHEMAS=wrong FLYWAY_CONFIG_FILES=wrong.conf
cd "$fixture/work"

run_deploy() {
    local environment=$1
    export DEPLOY_TEST_CONFIG="$fixture/$environment.conf"
    export FLYWAY_DEPLOY_CONFIG="$DEPLOY_TEST_CONFIG"
    : > "$DEPLOY_TEST_EVENTS"
    result=0
    # Caller tracing must not leak the credential file contents or Flyway diagnostics.
    bash -x "$fixture/deploy-web.sh" "$environment" > "$fixture/output" 2>&1 || result=$?
    if grep -q SECRET_SENTINEL "$fixture/output"; then
        echo 'Deployment leaked Flyway credentials or diagnostics.' >&2
        exit 1
    fi
}

assert_events() {
    local expected=$1
    if [[ "$(cat "$DEPLOY_TEST_EVENTS")" != "$expected" ]]; then
        echo 'Deployment command ordering did not match the expected outcome.' >&2
        cat "$DEPLOY_TEST_EVENTS" >&2
        exit 1
    fi
}

for environment in staging production; do
    service=candleforge-api.service
    if [[ "$environment" == staging ]]; then service=candleforge-staging-api.service; fi
    run_deploy "$environment"
    [[ "$result" == 0 ]]
    assert_events "$(printf 'lock\nstop:%s\nmigrate\nvalidate\ncopy-api\nstart:%s\nhealth\ncopy-ui\nhealth\nhealth' "$service" "$service")"
    for action in migrate validate; do
        export DEPLOY_TEST_FAILURE=$action
        run_deploy "$environment"
        [[ "$result" != 0 ]]
        expected=$(printf 'lock\nstop:%s\nmigrate' "$service")
        if [[ "$action" == validate ]]; then expected+=$'\nvalidate'; fi
        assert_events "$expected"
        grep -q "Flyway $action failed for $environment" "$fixture/output"
    done
    export DEPLOY_TEST_FAILURE=''
done

# Missing credentials, connection keys, migrations or API files fail before stopping the service.
mv "$fixture/staging.conf" "$fixture/staging.saved"
run_deploy staging
[[ "$result" != 0 ]]
assert_events ''
printf 'flyway.user=fixture\n' > "$fixture/staging.conf"
run_deploy staging
[[ "$result" != 0 ]]
assert_events ''
mv "$fixture/staging.saved" "$fixture/staging.conf"
mv artifacts/api/database/migrations/V1__Fixture.sql "$fixture/migration.saved"
run_deploy staging
[[ "$result" != 0 ]]
assert_events ''
mv "$fixture/migration.saved" artifacts/api/database/migrations/V1__Fixture.sql
rm artifacts/api/CandleForge.Api.dll
run_deploy staging
[[ "$result" != 0 ]]
assert_events ''
run_deploy invalid
[[ "$result" != 0 ]]
assert_events ''

echo 'Passed 11 deployment scenarios: both environments, migration/validation failures, credential isolation and preflight checks.'
