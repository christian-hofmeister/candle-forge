#!/usr/bin/env bash
set -euo pipefail

# The CLI must already have been published into artifacts/publish.
artifact=artifacts/publish
[[ -s "$artifact/CandleForge.dll" && -s "$artifact/CandleForge.runtimeconfig.json" ]]
cp deploy/systemd/verify-window.sh deploy/systemd/repair-window.py "$artifact/"
mkdir -p "$artifact/systemd"
cp deploy/systemd/maintenance-timers.sh "$artifact/systemd/"
for environment in staging production; do
    mkdir -p "$artifact/systemd/$environment"
    cp deploy/systemd/"$environment"/*.service deploy/systemd/"$environment"/*.timer \
        deploy/systemd/"$environment"/market-data.env.example "$artifact/systemd/$environment/"
done
