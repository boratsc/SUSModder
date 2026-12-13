#!/usr/bin/env bash
# SUS-64: runs non-launch E2E tests on the Windows VM vm201 for the current branch.
#
# 1. pushes HEAD to origin/<branch>,
# 2. on vm201 updates the dedicated clone C:\Development\SUSModder-e2e (created on first run;
#    never touches C:\Development\SUSModder or SUSModder-int),
# 3. copies the gitignored SUSModder.Core\Secrets.cs from C:\Development\SUSModder if missing,
# 4. runs SKRYPTY\Test\run-e2e-vm201.ps1 (state under C:\E2E-work),
# 5. copies the results back to ./TestResults/e2e-vm201/ and exits with the test exit code.
#
# Usage: SKRYPTY/Test/run-e2e-vm201.sh [dotnet-test-filter]   e.g. "FullyQualifiedName~Api"
# Env: E2E_HOST (default vm201), E2E_NO_PUSH=1 to skip git push.
set -euo pipefail

host="${E2E_HOST:-vm201}"
filter="${1:-}"
repo="$(git rev-parse --show-toplevel)"
branch="$(git -C "$repo" rev-parse --abbrev-ref HEAD)"
remote_url="$(git -C "$repo" remote get-url origin)"
[[ "$branch" == "HEAD" ]] && { echo "detached HEAD: checkout a branch first" >&2; exit 2; }
[[ "$filter" == *"'"* ]] && { echo "filter must not contain single quotes" >&2; exit 2; }

if [[ "${E2E_NO_PUSH:-}" != "1" ]]; then
  git -C "$repo" push -q origin "HEAD:refs/heads/$branch"
fi
commit="$(git -C "$repo" rev-parse HEAD)"

ssh_q() { ssh "$host" "$@" 2> >(grep -v -i 'post-quantum\|store now\|be upgraded' >&2); }

bootstrap="$(mktemp)"
trap 'rm -f "$bootstrap"' EXIT
cat >"$bootstrap" <<EOF
\$ErrorActionPreference = "Stop"
trap { Write-Host "[e2e] bootstrap error: \$_"; exit 2 }
\$clone = "C:\\Development\\SUSModder-e2e"
if (-not (Test-Path \$clone)) { git clone -q "$remote_url" \$clone; if (\$LASTEXITCODE) { exit 2 } }
git -C \$clone fetch -q origin "$branch"; if (\$LASTEXITCODE) { exit 2 }
# Plain checkout: refuses (instead of discarding) if someone left local changes in the clone.
git -C \$clone checkout -q --detach $commit; if (\$LASTEXITCODE) { exit 2 }
\$secrets = Join-Path \$clone "SUSModder.Core\\Secrets.cs"
if (-not (Test-Path \$secrets)) { Copy-Item "C:\\Development\\SUSModder\\SUSModder.Core\\Secrets.cs" \$secrets }
& (Join-Path \$clone "SKRYPTY\\Test\\run-e2e-vm201.ps1") -Filter '$filter'
exit \$LASTEXITCODE
EOF

ssh_q 'powershell -NoProfile -Command "New-Item -ItemType Directory -Force C:\E2E-work | Out-Null"'
scp -q "$bootstrap" "$host:C:/E2E-work/bootstrap.ps1" 2> >(grep -v -i 'post-quantum\|store now\|be upgraded' >&2)

set +e
ssh_q 'powershell -NoProfile -ExecutionPolicy Bypass -File C:\E2E-work\bootstrap.ps1' | tee /tmp/e2e-vm201-last.log
code=${PIPESTATUS[0]}
set -e

results="$(grep -o 'results=C:.*' /tmp/e2e-vm201-last.log | tail -1 | cut -d= -f2 | tr -d '\r')"
if [[ -n "$results" ]]; then
  mkdir -p "$repo/TestResults/e2e-vm201"
  scp -q -r "$host:${results//\\//}" "$repo/TestResults/e2e-vm201/" 2> >(grep -v -i 'post-quantum\|store now\|be upgraded' >&2) || true
  echo "[e2e] results copied to $repo/TestResults/e2e-vm201/$(basename "${results//\\//}")"
fi
echo "[e2e] vm201 exit code: $code"
exit "$code"
