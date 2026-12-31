#!/usr/bin/env python3
import json
import os
import subprocess
import sys
from datetime import datetime, timedelta, timezone
from pathlib import Path

DOTNET = "/opt/dotnet/current/dotnet"
CLI = os.environ["CANDLEFORGE_CLI"]
instrument = sys.argv[1]
verify_script = Path(__file__).with_name("verify-window.sh")

result = subprocess.run(
    ["/bin/bash", str(verify_script), instrument],
    capture_output=True,
    text=True,
)

if result.stderr:
    print(result.stderr, file=sys.stderr, end="")

if result.returncode not in (0, 2):
    sys.exit(result.returncode if result.returncode > 0 else 1)

report = json.loads(result.stdout)
print(result.stdout, flush=True)

if report["OmittedFindings"] != 0:
    print("Incomplete findings. Repair skipped.", file=sys.stderr)
    sys.exit(2)

repair_unresolved = False

for finding in report["Findings"]:
    if finding["Kind"] != "Missing":
        continue

    start = datetime.fromisoformat(finding["Start"])
    end = datetime.fromisoformat(finding["End"])

    while start < end:
        batch_end = min(start + timedelta(minutes=1000), end)

        def utc_text(value):
            return value.astimezone(timezone.utc).strftime(
                "%Y-%m-%dT%H:%M:%SZ"
            )

        repair = subprocess.run([
            DOTNET, CLI, "repair", instrument,
            utc_text(start), utc_text(batch_end),
        ])

        if repair.returncode not in (0, 2):
            sys.exit(1)

        repair_unresolved |= repair.returncode == 2
        start = batch_end

if repair_unresolved:
    sys.exit(2)

# Unresolved findings, including unknown coverage, remain visible.
sys.exit(result.returncode)