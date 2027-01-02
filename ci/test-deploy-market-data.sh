#!/usr/bin/env bash
set -euo pipefail

repository=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
temporary_root=$(cd "${TMPDIR:-/tmp}" && pwd -P)
fixture=$(mktemp -d "$temporary_root/candle-forge-market-deploy.XXXXXXXX")
cleanup() {
    case "$fixture" in
        "$temporary_root"/candle-forge-market-deploy.*) rm -rf -- "$fixture" ;;
        *) echo 'Refusing to remove a fixture outside the test temporary directory.' >&2; return 1 ;;
    esac
}
trap cleanup EXIT
mkdir -p "$fixture/bin" "$fixture/work/artifacts/publish" "$fixture/work/deploy"
cp -r "$repository/deploy/systemd" "$fixture/work/deploy/"
sed -e "s|/opt/candleforge-staging|$fixture/staging|g" \
    -e "s|/opt/candleforge-production|$fixture/production|g" \
    "$repository/ci/deploy-market-data.sh" > "$fixture/deploy-market-data.sh"

for environment in staging production; do
    mkdir -p "$fixture/$environment/market-data-releases/initial"
    ln -s "$fixture/$environment/market-data-releases/initial" "$fixture/$environment/market-data"
done

cat > "$fixture/bin/dotnet" <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
[[ $# == 2 && -f "$1" && "$2" == --help ]]
[[ "${MARKET_DEPLOY_FAIL:-}" != help ]]
if [[ "${MARKET_DEPLOY_FAIL:-}" == legacy ]]; then
    echo 'Usage: CandleForge sync SYMBOL'
else
    echo 'Usage: CandleForge sync-all | verify-all | repair-all | status-all'
fi
STUB
real_rsync=$(command -v rsync)
cat > "$fixture/bin/rsync" <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
[[ "${MARKET_DEPLOY_FAIL:-}" != copy ]]
exec "$REAL_RSYNC" "$@"
STUB
chmod +x "$fixture/bin/"*
export REAL_RSYNC="$real_rsync" PATH="$fixture/bin:$PATH"
cd "$fixture/work"
artifact=artifacts/publish
printf 'fixture\n' > "$artifact/CandleForge.dll"
printf 'fixture\n' > "$artifact/CandleForge.runtimeconfig.json"
printf '%040d\n' 1 > "$artifact/COMMIT"
bash "$repository/ci/package-market-data.sh"

# Verify every release file came from the reviewed templates, including rollback scripts.
for environment in staging production; do
    diff -r "$repository/deploy/systemd/$environment" "$artifact/systemd/$environment"
done
cmp "$repository/deploy/systemd/maintenance-timers.sh" "$artifact/systemd/maintenance-timers.sh"
cmp "$repository/deploy/systemd/repair-window.py" "$artifact/repair-window.py"
cmp "$repository/deploy/systemd/verify-window.sh" "$artifact/verify-window.sh"

for environment in staging production; do
    destination="$fixture/$environment/market-data"
    previous=$(readlink "$destination")
    bash "$fixture/deploy-market-data.sh" "$environment"
    current=$(readlink "$destination")
    [[ "$current" != "$previous" && -d "$previous" ]]
    diff -r "$artifact" "$current"

    for failure in copy help legacy; do
        if MARKET_DEPLOY_FAIL="$failure" bash "$fixture/deploy-market-data.sh" "$environment"; then
            echo "Deployment unexpectedly succeeded after $failure failure." >&2
            exit 1
        fi
        [[ "$(readlink "$destination")" == "$current" ]]
    done

    # An incomplete unit or wrapper set cannot activate a new release.
    for file in systemd/production/candle-forge-status-production.timer \
        systemd/staging/candle-forge-sync-staging@.service systemd/maintenance-timers.sh repair-window.py; do
        mv "$artifact/$file" "$artifact/$file.saved"
        if bash "$fixture/deploy-market-data.sh" "$environment"; then
            echo "Deployment unexpectedly succeeded with missing $file." >&2
            exit 1
        fi
        [[ "$(readlink "$destination")" == "$current" ]]
        mv "$artifact/$file.saved" "$artifact/$file"
    done

    # Rehearse the documented atomic symlink rollback using the retained release.
    rollback=$(mktemp -d "$fixture/$environment/.market-data-link-XXXXXX")
    ln -s "$previous" "$rollback/current"
    mv -Tf "$rollback/current" "$destination"
    rmdir "$rollback"
    [[ "$(readlink "$destination")" == "$previous" && -d "$current" ]]
done

echo 'Market-data packaging, deployment failure isolation and symlink rollback tests passed.'
