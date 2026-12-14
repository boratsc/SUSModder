# SUS-48: smoke prawdziwej aplikacji 4.x na profilu po 3.1.5 (VM 202, tylko izolowana VM!).
# Kladzie baze zapisana przez kod 3.1.5 (SUSModder.E2E.Tests\Upgrade\Fixtures) do %APPDATA%\SUSModder, uruchamia zbudowany
# SUSModder.exe (sesja bez pulpitu: brak okna, ale proces, migracja DB i uslugi dzialaja), czeka i sprawdza:
# user_version 18 -> 24, "integrity_check: OK" w logu, proces zyje po oknie obserwacji, brak "Migracja ... nie powiodla".
# Po tescie zostawia stan do rollbacku VM (rejestruje m.in. protokol susmodder:// w HKCU).
# Uzycie: $env:SUSMODDER_E2E_ISOLATED_VM="1"; .\SKRYPTY\Test\smoke-upgrade-3x-vm202.ps1 [-ObserveSeconds 30]
# Plik ASCII (Windows PowerShell 5.1).
param([int]$ObserveSeconds = 30)
$ErrorActionPreference = "Stop"
trap { Write-Host "[smoke] error: $_"; exit 2 }
if ($env:SUSMODDER_E2E_ISOLATED_VM -ne "1") { Write-Host "[smoke] refusing: SUSMODDER_E2E_ISOLATED_VM=1 required (writes real %APPDATA%)"; exit 2 }
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$dir = Join-Path $env:APPDATA "SUSModder"
$db = Join-Path $dir "susmodder.db"
if (Test-Path $db) { Write-Host "[smoke] profile not clean ($db), roll the VM back first"; exit 2 }
if (Get-Process SUSModder -ErrorAction SilentlyContinue) { Write-Host "[smoke] SUSModder already running"; exit 2 }

$ErrorActionPreference = "Continue"
& dotnet build (Join-Path $repo "SUSModder\SUSModder.csproj") -c Release -v q 2>&1 | Select-Object -Last 3 | ForEach-Object { "$_" }
if ($LASTEXITCODE -ne 0) { Write-Host "[smoke] build failed"; exit 2 }
$ErrorActionPreference = "Stop"
$exe = Join-Path $repo "SUSModder\bin\Release\net10.0-windows\win-x64\SUSModder.exe"

function UserVersion($path) { $b = [IO.File]::ReadAllBytes($path); [int]($b[60] * 16777216 + $b[61] * 65536 + $b[62] * 256 + $b[63]) }
New-Item -ItemType Directory -Force $dir | Out-Null
Copy-Item (Join-Path $repo "SUSModder.E2E.Tests\Upgrade\Fixtures\susmodder-3.1.5.db") $db
$before = UserVersion $db
$p = Start-Process $exe -PassThru -WorkingDirectory (Split-Path $exe)
$log = Join-Path $dir "logs\susmodder.log"
$deadline = (Get-Date).AddSeconds(90)
while ((Get-Date) -lt $deadline -and -not $p.HasExited) {
    if ((Test-Path $log) -and (Select-String -Path $log -SimpleMatch "integrity_check: OK" -Quiet)) { break }
    Start-Sleep -Seconds 1
}
Start-Sleep -Seconds $ObserveSeconds
$alive = -not $p.HasExited
$responding = $alive -and $p.Responding
if ($alive) { $null = $p.CloseMainWindow(); Start-Sleep 3; if (-not $p.HasExited) { $p.Kill() } }
Start-Sleep -Seconds 2
$after = UserVersion $db
$logText = if (Test-Path $log) { Get-Content $log -Encoding UTF8 } else { @() }
$integrity = [bool]($logText | Select-String -SimpleMatch "integrity_check: OK")
$failed = @($logText | Select-String -Pattern "Migracja do v\d+ nie|\[DatabaseService/Error\]|Unhandled|FATAL")

Write-Host "[smoke] user_version $before -> $after, alive=$alive responding=$responding integrity_ok=$integrity failures=$($failed.Count)"
$failed | Select-Object -First 5 | ForEach-Object { Write-Host "[smoke] $($_.Line)" }
if ($before -eq 18 -and $after -eq 24 -and $alive -and $responding -and $integrity -and $failed.Count -eq 0) { Write-Host "[smoke] OK"; exit 0 }
Write-Host "[smoke] FAILED"; exit 1
