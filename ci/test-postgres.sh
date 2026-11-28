#!/usr/bin/env bash
set -euo pipefail
# Jenkins normally echoes shell commands; never echo the generated password.
set +x

cleanup() {
    if [[ -s .ci-postgres.cid ]]; then
        local container
        container=$(cat .ci-postgres.cid)
        if docker container inspect "$container" > /dev/null 2>&1; then
            docker rm --force --volumes "$container" > /dev/null
        fi
        rm -f .ci-postgres.cid
    fi
}
trap cleanup EXIT

export POSTGRES_PASSWORD
POSTGRES_PASSWORD=$(python3 -c 'import secrets; print(secrets.token_hex(32))')
docker run --detach --cidfile .ci-postgres.cid \
    --publish 127.0.0.1::5432 \
    --env POSTGRES_PASSWORD \
    --env POSTGRES_USER=candleforge \
    --env POSTGRES_DB=candleforge_test \
    --health-cmd 'pg_isready -U candleforge -d candleforge_test' \
    --health-interval 2s --health-timeout 3s --health-retries 30 \
    postgres:19.0 > /dev/null
container=$(cat .ci-postgres.cid)
ready=false
for attempt in $(seq 1 60); do
    status=$(docker inspect --format '{{.State.Health.Status}}' "$container")
    if [[ "$status" == healthy ]]; then
        ready=true
        break
    fi
    if [[ "$status" == unhealthy ]]; then
        break
    fi
    sleep 1
done
if [[ "$ready" != true ]]; then
    echo 'The disposable PostgreSQL database did not become healthy.' >&2
    exit 1
fi

port=$(docker port "$container" 5432/tcp)
port=${port##*:}
export CANDLE_FORGE_TEST_DATABASE="Host=127.0.0.1;Port=$port;GSS Encryption Mode=Disable;Database=candleforge_test;Username=candleforge;Password=$POSTGRES_PASSWORD"
export FLYWAY_URL="jdbc:postgresql://127.0.0.1:$port/candleforge_test"
export FLYWAY_USER=candleforge
export FLYWAY_PASSWORD="$POSTGRES_PASSWORD"
# Override inherited Flyway settings that could redirect these checks.
export FLYWAY_SCHEMAS=public
export FLYWAY_DEFAULT_SCHEMA=public
export FLYWAY_LOCATIONS=filesystem:database/migrations
export FLYWAY_CLEAN_DISABLED=true
export FLYWAY_BASELINE_ON_MIGRATE=false
unset FLYWAY_TARGET

# CLI diagnostics may include connection details. Report exit codes only.
if ! flyway migrate > /dev/null 2>&1; then
    echo 'Flyway migration failed for the disposable test database.' >&2
    exit 1
fi
if ! flyway validate > /dev/null 2>&1; then
    echo 'Flyway validation failed for the disposable test database.' >&2
    exit 1
fi

unset CANDLE_FORGE_TEST_DATABASE

dotnet test CandleForge.slnx --configuration Release --no-build \
    --filter 'FullyQualifiedName~CandleForge.Tests.PostgresTests' \
    --logger 'trx;LogFileName=postgres.trx' --results-directory TestResults/postgres
python3 ci/verify-test-results.py TestResults/postgres/postgres.trx
