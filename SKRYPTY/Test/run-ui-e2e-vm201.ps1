# SUS-92: UI E2E (FlaUI) on vm201. Builds SUSModder.exe and SUSModder.UI.E2E.Tests, then runs the tests as the
# logged-in user via a scheduled task: UI Automation needs the interactive desktop, which an SSH shell does not have.
# App data goes to <Root>\runs\<run>\data (SUSMODDER_DATA_ROOT), never to the account's %APPDATA%.
# Usage (on vm201, from the repo clone): .\SKRYPTY\Test\run-ui-e2e-vm201.ps1 [-Root C:\E2E-work\ui] [-Filter ...] [-Base origin/4.1.0] [-TimeoutMin 30]
# -User runs the tests in another account's desktop session (vm202: "e2e", logged on at the console); default: the caller.
# -Base picks areas from git diff Base...HEAD (select-e2e-areas.py); -Filter wins when both are given.
# File is ASCII on purpose: Windows PowerShell 5.1 reads BOM-less scripts as ANSI.
param([string]$Root = "C:\E2E-work\ui", [string]$Filter = "", [string]$Base = "", [int]$TimeoutMin = 30, [string]$User = "")
$ErrorActionPreference = "Stop"
$repo = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
if (Get-Process SUSModder -ErrorAction SilentlyContinue) { Write-Host "[ui-e2e] SUSModder is running, close it first"; exit 2 }
if (Get-Process "Among Us" -ErrorAction SilentlyContinue) { Write-Host "[ui-e2e] Among Us is running (real game?), close it first"; exit 2 }
if ($Base -and -not $Filter) {
    git -C $repo fetch -q origin; if ($LASTEXITCODE) { exit 2 }
    # cmd merges stderr (the reason) into stdout: PS 5.1 with "Stop" turns native stderr into a terminating error.
    $out = @(cmd /c "python `"$PSScriptRoot\select-e2e-areas.py`" $Base 2>&1"); if ($LASTEXITCODE) { $out | Write-Host; exit 2 }
    $out | Select-Object -SkipLast 1 | Write-Host
    $selected = $out[-1]
    if ($selected -eq "NONE") { Write-Host "[ui-e2e] no app changes since $Base, nothing to run"; exit 0 }
    if ($selected -ne "ALL") { $Filter = $selected }
}
Write-Host "[ui-e2e] filter: $(if ($Filter) { $Filter } else { 'ALL' })"

dotnet build "$repo\SUSModder\SUSModder.csproj" -c Debug -v q -nologo; if ($LASTEXITCODE) { exit 2 }
dotnet build "$repo\SUSModder.UI.E2E.Tests\SUSModder.UI.E2E.Tests.csproj" -c Debug -v q -nologo; if ($LASTEXITCODE) { exit 2 }
$exe = Get-ChildItem "$repo\SUSModder\bin\Debug" -Recurse -Filter SUSModder.exe | Select-Object -First 1
if (-not $exe) { Write-Host "[ui-e2e] SUSModder.exe not found"; exit 2 }

$stamp = Get-Date -Format "yyyyMMdd-HHmmss"
New-Item -ItemType Directory -Force -Path $Root | Out-Null
# The test account (e.g. e2e on vm202) is not the one that runs this script: give local Users write access to the work root.
icacls $Root /grant "*S-1-5-32-545:(OI)(CI)M" /Q | Out-Null
$results = Join-Path $Root "results\$stamp"
New-Item -ItemType Directory -Force -Path $results | Out-Null
Remove-Item (Join-Path $Root "runs") -Recurse -Force -ErrorAction SilentlyContinue
$log = Join-Path $results "task.log"
$filterArg = if ($Filter) { "'/TestCaseFilter:$Filter'" } else { "" }
$dll = "$repo\SUSModder.UI.E2E.Tests\bin\Debug\net10.0-windows\SUSModder.UI.E2E.Tests.dll"
# dotnet vstest, not dotnet test: in a scheduled-task desktop session dotnet test printed nothing and exited 0 (SUS-64, vm202).
$inner = @"
`$env:SUSMODDER_UI_E2E_EXE = '$($exe.FullName)'
`$env:SUSMODDER_UI_E2E_ROOT = '$Root\runs'
`$env:DOTNET_NOLOGO = '1'
$((Get-ChildItem Env:SUSMODDER_* | Where-Object Name -notlike 'SUSMODDER_UI_E2E_EXE' | ForEach-Object { "`$env:$($_.Name) = '$($_.Value)'" }) -join "`n")
`$env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
dotnet vstest '$dll' $filterArg '/logger:trx;LogFileName=ui-e2e.trx' '/ResultsDirectory:$results'
exit `$LASTEXITCODE
"@
$innerPath = Join-Path $results "inner.ps1"
Set-Content -Encoding ASCII -Path $innerPath -Value $inner

# Launch tests start the game, which keeps player prefs in LocalLow\Innersloth shared with the real install.
$prefsDir = Join-Path $env:USERPROFILE "AppData\LocalLow\Innersloth"
$prefsBackup = Join-Path $Root "prefs-backup"
if (Test-Path $prefsBackup) { Remove-Item -Recurse -Force $prefsBackup }
if (Test-Path $prefsDir) { Copy-Item -Recurse $prefsDir $prefsBackup }

$name = "SUSModderUiE2E"
Unregister-ScheduledTask -TaskName $name -Confirm:$false -ErrorAction SilentlyContinue
$arg = "-NoProfile -ExecutionPolicy Bypass -Command `"& '$innerPath' *>&1 | Out-File -Encoding utf8 '$log'; exit `$LASTEXITCODE`""
$action = New-ScheduledTaskAction -Execute "powershell.exe" -Argument $arg
if (-not $User) { $User = whoami }
$principal = New-ScheduledTaskPrincipal -UserId $User -LogonType Interactive
Register-ScheduledTask -TaskName $name -Action $action -Principal $principal | Out-Null
Start-ScheduledTask -TaskName $name
$deadline = (Get-Date).AddMinutes($TimeoutMin)
do { Start-Sleep 5; $t = Get-ScheduledTask -TaskName $name } while ($t.State -eq "Running" -and (Get-Date) -lt $deadline)
$info = Get-ScheduledTaskInfo -TaskName $name
if ($t.State -eq "Running") { Stop-ScheduledTask -TaskName $name; Write-Host "[ui-e2e] timed out" }
Unregister-ScheduledTask -TaskName $name -Confirm:$false
Get-Process SUSModder -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$repo*" } | Stop-Process -Force
# Only game processes started from the isolated runs; the real game was not running when we began.
Get-Process "Among Us" -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$Root\runs\*" } | Stop-Process -Force
if (Test-Path $prefsBackup) {
    Start-Sleep 2
    Remove-Item -Recurse -Force $prefsDir -ErrorAction SilentlyContinue
    Copy-Item -Recurse $prefsBackup $prefsDir
    Write-Host "[ui-e2e] LocalLow\Innersloth restored from backup"
}

# Artifacts of every run (UIA tree dumps, app logs) next to the trx; the rest (game copies, ~1 GB per install) is dropped.
$runs = Join-Path $Root "runs"
if (Test-Path $runs) {
    Get-ChildItem $runs -Recurse -File -Include *.txt, *.log | ForEach-Object {
        $dest = Join-Path (Join-Path $results "runs") $_.FullName.Substring($runs.Length + 1)
        New-Item -ItemType Directory -Force -Path (Split-Path $dest) | Out-Null
        Copy-Item -LiteralPath $_.FullName -Destination $dest
    }
    Remove-Item $runs -Recurse -Force -ErrorAction SilentlyContinue
}
if (Test-Path $log) { Get-Content $log -Tail 40 }
Write-Host "results=$results"
Write-Host "[ui-e2e] exit=$($info.LastTaskResult)"
exit $info.LastTaskResult
