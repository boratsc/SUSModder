# SUS-64: E2E tests (API, download, extraction, install) without launching the game.
# Runs on the Windows test VM (vm201) inside a dedicated clone, normally via run-e2e-vm201.sh.
#
# All test state lives under -Root (SUSMODDER_E2E_ROOT). Launch tests are never run here:
# they need Steam/Epic and would touch the real game install.
#
# Usage: .\SKRYPTY\Test\run-e2e-vm201.ps1 [-Root C:\E2E-work] [-Filter "FullyQualifiedName~Api"]
# Exit code: 0 = all selected tests passed, otherwise dotnet test exit code (or 2 on setup error).
# File is ASCII on purpose: Windows PowerShell 5.1 reads BOM-less scripts as ANSI.

param(
    [string]$Root = "C:\E2E-work",
    [string]$Filter = "",
    [switch]$Launch   # only Launch tests: starts the game from the isolated install in -Root (needs an interactive session)
)

$ErrorActionPreference = "Stop"
trap { Write-Host "[e2e] setup error: $_"; exit 2 }
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)

$fullRoot = [IO.Path]::GetFullPath($Root).TrimEnd('\')
$forbidden = @($env:ProgramFiles, ${env:ProgramFiles(x86)}, $env:windir, $env:APPDATA) | Where-Object { $_ }
foreach ($f in $forbidden) {
    if ($fullRoot.StartsWith($f.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)) {
        Write-Error "Unsafe E2E root (under $f): $fullRoot"; exit 2
    }
}
if ($fullRoot -match '\\steamapps\\|Epic Games' -or $fullRoot.Length -le 3) {
    Write-Error "Unsafe E2E root: $fullRoot"; exit 2
}
if (-not (Test-Path (Join-Path $repoRoot "SUSModder.Core\Secrets.cs"))) {
    Write-Error "SUSModder.Core\Secrets.cs missing (gitignored, copy it first)"; exit 2
}

$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
$testsRoot = Join-Path $fullRoot "tests"
$resultsDir = Join-Path $fullRoot "results\$stamp"

# Previous run's installs are big; results/ is kept for history.
if (Test-Path $testsRoot) { Remove-Item -Recurse -Force $testsRoot }
New-Item -ItemType Directory -Force -Path $testsRoot, $resultsDir | Out-Null

$env:SUSMODDER_E2E_ROOT = $testsRoot
$env:SUSMODDER_E2E_NO_CLEANUP = "1"   # keep per-suite reports; testsRoot is wiped at the next run
Remove-Item Env:SUSMODDER_E2E_LAUNCH -ErrorAction SilentlyContinue

# Launch tests only with -Launch (run-e2e-launch-vm201.ps1 adds the guards below), never by filter.
$testFilter = "FullyQualifiedName!~SUSModder.E2E.Tests.Launch"
$prefsDir = Join-Path $env:USERPROFILE "AppData\LocalLow\Innersloth"
$prefsBackup = Join-Path $fullRoot "prefs-backup"
if ($Launch) {
    # The game keeps player prefs in LocalLow\Innersloth shared with the real install: back it up, restore after.
    if (Get-Process "Among Us" -ErrorAction SilentlyContinue) { Write-Error "Among Us is already running (real game?), aborting"; exit 2 }
    if (Test-Path $prefsBackup) { Remove-Item -Recurse -Force $prefsBackup }
    if (Test-Path $prefsDir) { Copy-Item -Recurse $prefsDir $prefsBackup }
    $env:SUSMODDER_E2E_LAUNCH = "1"
    $testFilter = "FullyQualifiedName~SUSModder.E2E.Tests.Launch"
}
if ($Filter) { $testFilter = "$testFilter&$Filter" }

Write-Host "[e2e] repo=$repoRoot commit=$(git -C $repoRoot rev-parse --short HEAD)"
Write-Host "[e2e] root=$testsRoot filter=$testFilter"

$project = Join-Path $repoRoot "SUSModder.E2E.Tests\SUSModder.E2E.Tests.csproj"
$started = Get-Date
# PS 5.1 turns native stderr into error records; with "Stop" that would abort the run mid-test.
$ErrorActionPreference = "Continue"
& dotnet test $project -c Release --filter $testFilter `
    --logger "trx;LogFileName=e2e.trx" --logger "console;verbosity=normal" `
    --results-directory $resultsDir 2>&1 | ForEach-Object { "$_" } | Tee-Object -FilePath (Join-Path $resultsDir "dotnet-test.log")
$code = $LASTEXITCODE
$ErrorActionPreference = "Stop"

if ($Launch) {
    # Only processes started from the isolated root; the real game was not running when we began.
    Get-Process "Among Us" -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$testsRoot\*" } | Stop-Process -Force
    if (Test-Path $prefsBackup) {
        Remove-Item -Recurse -Force $prefsDir -ErrorAction SilentlyContinue
        Copy-Item -Recurse $prefsBackup $prefsDir
        Write-Host "[e2e] LocalLow\Innersloth restored from backup"
    }
}

# Collect per-suite reports (markdown/json/txt) next to the trx.
Get-ChildItem $testsRoot -Recurse -File -Include *.md, *.txt, *.json |
    Where-Object { $_.DirectoryName -like "*\artifacts" } |
    ForEach-Object {
        $parts = $_.FullName.Substring($testsRoot.Length + 1).Split('\')   # suite\run\artifacts\file
        Copy-Item $_.FullName (Join-Path $resultsDir "$($parts[0])-$($parts[1].Substring($parts[1].Length - 8))-$($_.Name)")
    }

$elapsed = [int]((Get-Date) - $started).TotalSeconds
Write-Host "[e2e] exit=$code elapsed=${elapsed}s results=$resultsDir"
exit $code
