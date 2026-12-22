#!/usr/bin/env bash
# SUS-92: rolls VM 202 back to clean-baseline, starts it and prepares a desktop session for UI E2E:
# local admin "e2e" with an empty password, auto-logon, reboot, wait until explorer runs in its session.
# Everything disappears with the next rollback. Then: run-ui-e2e-vm201.ps1 -User e2e / run-installer-e2e-vm202.ps1.
# Usage: SKRYPTY/Test/prepare-ui-vm202.sh [branch]   (checks out origin/<branch> in C:\Development\SUSModder-int)
set -euo pipefail
branch="${1:-$(git rev-parse --abbrev-ref HEAD)}"
q() { "$@" 2> >(grep -v -i 'post-quantum\|store now\|be upgraded' >&2); }

q ssh 192.168.1.100 'sudo qm stop 202 >/dev/null 2>&1; sudo qm rollback 202 clean-baseline && sudo qm start 202'
until q ssh -o ConnectTimeout=5 -o BatchMode=yes win11-test 'echo up' 2>/dev/null | grep -q up; do sleep 5; done
q ssh win11-test 'New-LocalUser -Name e2e -NoPassword -AccountNeverExpires | Out-Null; Set-LocalUser -Name e2e -PasswordNeverExpires $true; Add-LocalGroupMember -SID S-1-5-32-544 -Member e2e;
  $k = "HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
  Set-ItemProperty $k AutoAdminLogon "1"; Set-ItemProperty $k DefaultUserName "e2e"; Set-ItemProperty $k DefaultPassword "";
  Set-ItemProperty $k DefaultDomainName $env:COMPUTERNAME'
# Separate call: the last command of a multi-line PowerShell over SSH got lost.
q ssh win11-test 'shutdown /r /t 2' || true
sleep 30
until q ssh -o ConnectTimeout=5 -o BatchMode=yes win11-test 'query session' 2>/dev/null | grep -qi 'e2e.*Active'; do sleep 5; done
until q ssh -o BatchMode=yes win11-test '(Get-Process explorer -IncludeUserName -ErrorAction SilentlyContinue | ? UserName -like "*e2e").Count' 2>/dev/null | grep -q '[1-9]'; do sleep 3; done
q ssh win11-test "git -C C:\\Development\\SUSModder-int fetch -q origin $branch; git -C C:\\Development\\SUSModder-int checkout -q --detach FETCH_HEAD; git -C C:\\Development\\SUSModder-int log --oneline -1"
echo "[prepare-vm202] e2e desktop session ready"
