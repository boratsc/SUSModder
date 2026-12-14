# SUS-64: Launch E2E on vm201. Runs run-e2e-vm201.ps1 -Launch as the logged-in user via a scheduled task,
# because the game needs the interactive (RDP) session, which an SSH shell does not have.
# Usage: .\SKRYPTY\Test\run-e2e-launch-vm201.ps1 [-Root C:\E2E-work] [-TimeoutMin 40]
# File is ASCII on purpose: Windows PowerShell 5.1 reads BOM-less scripts as ANSI.
param([string]$Root = "C:\E2E-work", [int]$TimeoutMin = 40)
$ErrorActionPreference = "Stop"
$script = Join-Path $PSScriptRoot "run-e2e-vm201.ps1"
$log = Join-Path $Root "launch-task.log"
New-Item -ItemType Directory -Force -Path $Root | Out-Null
Remove-Item $log -ErrorAction SilentlyContinue
$name = "SUSModderE2ELaunch"
Unregister-ScheduledTask -TaskName $name -Confirm:$false -ErrorAction SilentlyContinue
$arg = "-NoProfile -ExecutionPolicy Bypass -Command `"& '$script' -Root '$Root' -Launch *>&1 | Out-File -Encoding utf8 '$log'; exit `$LASTEXITCODE`""
$action = New-ScheduledTaskAction -Execute "powershell.exe" -Argument $arg
$principal = New-ScheduledTaskPrincipal -UserId "$env:USERDOMAIN\$env:USERNAME" -LogonType Interactive
Register-ScheduledTask -TaskName $name -Action $action -Principal $principal | Out-Null
Start-ScheduledTask -TaskName $name
$deadline = (Get-Date).AddMinutes($TimeoutMin)
do { Start-Sleep 10; $t = Get-ScheduledTask -TaskName $name } while ($t.State -eq "Running" -and (Get-Date) -lt $deadline)
$info = Get-ScheduledTaskInfo -TaskName $name
if ($t.State -eq "Running") { Stop-ScheduledTask -TaskName $name; Write-Host "[e2e] launch timed out" }
if (Test-Path $log) { Get-Content $log -Tail 60 }
Unregister-ScheduledTask -TaskName $name -Confirm:$false
Write-Host "[e2e] launch task exit=$($info.LastTaskResult)"
exit $info.LastTaskResult
