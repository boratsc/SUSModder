#!/usr/bin/env bash
# SUS-64: runs E2E tests on the dedicated isolated test VM 202 (ssh win11-test, clone C:\Development\SUSModder-int).
# The VM is disposable: roll it back afterwards (ssh 192.168.1.100 'sudo qm stop 202; sudo qm rollback 202 clean-baseline').
# NEVER point this at vm201 (real Steam/Epic with the game). Launch tests are not run here (no game, no interactive session).
#
# Usage: SKRYPTY/Test/run-e2e-vm202.sh [dotnet-test-filter]   e.g. "FullyQualifiedName~Elevation"
# Env: E2E_NO_PUSH=1 skips git push. Sets SUSMODDER_E2E_ISOLATED_VM=1 (tests may change machine state: cert store, real %APPDATA%).
set -euo pipefail

host="${E2E_HOST:-win11-test}"
filter="${1:-}"
repo="$(git rev-parse --show-toplevel)"
branch="$(git -C "$repo" rev-parse --abbrev-ref HEAD)"
[[ "$branch" == "HEAD" ]] && { echo "detached HEAD: checkout a branch first" >&2; exit 2; }
[[ "$filter" == *"'"* ]] && { echo "filter must not contain single quotes" >&2; exit 2; }

if [[ "${E2E_NO_PUSH:-}" != "1" ]]; then
  git -C "$repo" push -q origin "HEAD:refs/heads/$branch"
fi
commit="$(git -C "$repo" rev-parse HEAD)"

ssh_q() { ssh "$host" "$@" 2> >(grep -v -i 'post-quantum\|store now\|be upgraded' >&2); }

bootstrap="$(mktemp)"
trap 'rm -f "$bootstrap"' EXIT
cat >"$bootstrap" <<PS
\$ErrorActionPreference = "Stop"
trap { Write-Host "[e2e] bootstrap error: \$_"; exit 2 }
\$clone = "C:\\Development\\SUSModder-int"
git -C \$clone fetch -q origin "$branch"; if (\$LASTEXITCODE) { exit 2 }
git -C \$clone checkout -q --detach $commit; if (\$LASTEXITCODE) { exit 2 }
\$env:SUSMODDER_E2E_ISOLATED_VM = "1"
& (Join-Path \$clone "SKRYPTY\\Test\\run-e2e-vm201.ps1") -Filter '$filter'
exit \$LASTEXITCODE
PS

ssh_q 'powershell -NoProfile -Command "New-Item -ItemType Directory -Force C:\E2E-work | Out-Null"'
scp -q "$bootstrap" "$host:C:/E2E-work/bootstrap.ps1" 2> >(grep -v -i 'post-quantum\|store now\|be upgraded' >&2)

set +e
ssh_q 'powershell -NoProfile -ExecutionPolicy Bypass -File C:\E2E-work\bootstrap.ps1' | tee /tmp/e2e-vm202-last.log
code=${PIPESTATUS[0]}
set -e

results="$(grep -o 'results=C:.*' /tmp/e2e-vm202-last.log | tail -1 | cut -d= -f2 | tr -d '\r')"
if [[ -n "$results" ]]; then
  mkdir -p "$repo/TestResults/e2e-vm202"
  scp -q -r "$host:${results//\\//}" "$repo/TestResults/e2e-vm202/" 2> >(grep -v -i 'post-quantum\|store now\|be upgraded' >&2) || true
  echo "[e2e] results copied to $repo/TestResults/e2e-vm202/$(basename "${results//\\//}")"
fi
echo "[e2e] vm202 exit code: $code"
exit "$code"
