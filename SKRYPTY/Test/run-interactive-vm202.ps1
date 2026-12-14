# SUS-64: starts a command in the INTERACTIVE console session of -User on test VM 202 (needs a logged-on desktop),
# from an SSH session without a desktop. Used for UAC consent, real windows and screenshots taken from the Proxmox host:
#   ssh 192.168.1.100 'echo "screendump /tmp/s202.ppm" | sudo qm monitor 202'
# Never run on vm201. Output of the command goes to -Log (C:\E2E-work\interactive.log by default).
# File is ASCII on purpose: Windows PowerShell 5.1 reads BOM-less scripts as ANSI.
#
# Usage: .\run-interactive-vm202.ps1 -Command 'dotnet test ...' [-User e2e] [-Log C:\E2E-work\x.log] [-TimeoutSec 300]
param(
    [Parameter(Mandatory)][string]$Command,
    [string]$User = "e2e",
    [string]$Log = "C:\E2E-work\interactive.log",
    [int]$TimeoutSec = 300
)
$ErrorActionPreference = "Stop"
if (-not (Get-Item Env:SUSMODDER_E2E_ISOLATED_VM -ErrorAction SilentlyContinue) -and $env:COMPUTERNAME -notmatch '202|TEST') {
    Write-Host "[interactive] refusing: set SUSMODDER_E2E_ISOLATED_VM=1 to confirm this is the isolated test VM"; exit 2
}
if (-not (query session 2>$null | Select-String "console\s+$User\s+\d+\s+Active|$User\s+\d+\s+Active")) {
    Write-Host "[interactive] user '$User' has no active console session (log in at the VM console first)"; exit 2
}
New-Item -ItemType Directory -Force (Split-Path $Log) | Out-Null
Remove-Item $Log, "$Log.done" -ErrorAction SilentlyContinue
$wrapper = Join-Path (Split-Path $Log) "interactive-wrapper.ps1"
@"
`$env:SUSMODDER_E2E_ISOLATED_VM = '1'
& { $Command } *>&1 | Out-File -Encoding utf8 '$Log'
`$LASTEXITCODE | Out-File '$Log.done'
"@ | Set-Content -Encoding ASCII $wrapper
$tn = "E2EInteractive"
schtasks /create /tn $tn /tr "powershell -NoProfile -ExecutionPolicy Bypass -File `"$wrapper`"" /sc once /st 00:00 /ru $User /it /f | Out-Null
schtasks /run /tn $tn | Out-Null
$deadline = (Get-Date).AddSeconds($TimeoutSec)
while (-not (Test-Path "$Log.done") -and (Get-Date) -lt $deadline) { Start-Sleep 2 }
schtasks /delete /tn $tn /f | Out-Null
if (Test-Path $Log) { Get-Content $Log }
if (Test-Path "$Log.done") { $c = [int](Get-Content "$Log.done"); Write-Host "[interactive] exit code: $c"; exit $c }
Write-Host "[interactive] timeout after ${TimeoutSec}s"; exit 124
