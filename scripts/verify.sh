#!/usr/bin/env bash
# Full acceptance suite for Linux servers. Mirrors scripts/verify.ps1.
# Stop any running judge first: it locks the published files.
set -euo pipefail
cd "$(dirname "$0")/.."

command -v dotnet >/dev/null 2>&1 || { echo "Missing dependency: dotnet. See docs/deploy.md."; exit 1; }
command -v g++ >/dev/null 2>&1 || { echo "Missing dependency: g++. See docs/deploy.md."; exit 1; }

# Frontend first: the server serves the SPA from web/dist, so the UI checks need a fresh build.
if command -v pnpm >/dev/null 2>&1; then
  (cd web && pnpm install --frozen-lockfile && pnpm test && pnpm build)
else
  echo "NOTE: pnpm not found; skipping frontend build (deploy a prebuilt web/dist)."
fi

dotnet publish src/Judge.Server/Judge.Server.csproj -c Release -o artifacts/server
dotnet publish src/Judge.Worker/Judge.Worker.csproj -c Release -o artifacts/worker

dotnet run --project tests/Judge.Smoke/Judge.Smoke.csproj -c Release
dotnet run --project tests/Judge.MultiprocessTests/Judge.MultiprocessTests.csproj -c Release
dotnet run --project tests/Judge.ApiTests/Judge.ApiTests.csproj -c Release
dotnet run --project tests/Judge.FlowTests/Judge.FlowTests.csproj -c Release

# Housekeeping must never turn a green run into a failed one.
# Every suite leaves a timestamped evidence folder (artifacts/<suite>-<timestamp>); keep the newest 5.
for suite in api smoke multiprocess flow; do
  ls -1d artifacts/"$suite"-* 2>/dev/null | sort -r | tail -n +6 | xargs -r rm -rf -- || true
done
# Build tools drop random empty temp folders under artifacts/tmp when TEMP points there.
find artifacts/tmp -mindepth 1 -type d -empty -delete 2>/dev/null || true

echo "ALL CHECKS PASSED"
