# SUS-92: AppUpdate-09 + AppUpdate-02 (InstallerUpgradeTests) on test VM 202 only: installs over the real profile of the
# desktop account (e2e). Downloads the public 3.1.5 Setup, builds this branch's Setup as 4.0.1 (lower than production, so the
# self-update has something to install), then runs run-ui-e2e-vm201.ps1 -User e2e -Filter Area=AppUpdate.
# Roll the VM back to clean-baseline afterwards. File is ASCII on purpose (Windows PowerShell 5.1).
# Usage (on VM 202, from the repo clone): .\SKRYPTY\Test\run-installer-e2e-vm202.ps1 [-User e2e] [-Version 4.0.1]
param([string]$User = "e2e", [string]$Version = "4.0.1", [string]$Root = "C:\E2E-work\ui")
$ErrorActionPreference = "Stop"
if ($env:COMPUTERNAME -notmatch '202|TEST') { Write-Host "[installer-e2e] refusing: VM 202 only (installs over the real profile)"; exit 2 }
$repo = (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
$installers = Join-Path $Root "installers"
New-Item -ItemType Directory -Force -Path $installers | Out-Null

$setup3x = Join-Path $installers "SUSModder-release-Setup-3.1.5.exe"
if (-not (Test-Path $setup3x)) {
    Write-Host "[installer-e2e] downloading 3.1.5 Setup (~104 MB)"
    Invoke-WebRequest "https://github.com/boratsc/SUSModder/releases/download/v3.1.5-release/SUSModder-release-Setup.exe" -OutFile $setup3x -UseBasicParsing
}

# build-dual-channel.ps1 is UTF-8 without BOM; Windows PowerShell 5.1 needs a BOM copy (CI uses pwsh).
$build = Join-Path $repo "SKRYPTY\Build\build-dual-channel.ps1"
$bom = Join-Path $repo "SKRYPTY\Build\build-dual-channel.bom.ps1"
[IO.File]::WriteAllText($bom, [IO.File]::ReadAllText($build), (New-Object Text.UTF8Encoding $true))
Remove-Item (Join-Path $repo "releases-release") -Recurse -Force -ErrorAction SilentlyContinue
$ErrorActionPreference = "Continue"
& $bom -Version $Version -SkipBeta 2>&1 | Select-Object -Last 10 | ForEach-Object { "$_" }
$ErrorActionPreference = "Stop"
Remove-Item $bom
$setup4x = Get-ChildItem (Join-Path $repo "releases-release") -Filter "*Setup.exe" -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $setup4x) { Write-Host "[installer-e2e] no Setup.exe from build-dual-channel"; exit 2 }
Copy-Item $setup4x.FullName (Join-Path $installers "SUSModder-Setup-$Version.exe") -Force

$env:SUSMODDER_E2E_ISOLATED_VM = "1"
$env:SUSMODDER_UI_E2E_SETUP_3X = $setup3x
$env:SUSMODDER_UI_E2E_SETUP_4X = Join-Path $installers "SUSModder-Setup-$Version.exe"
& (Join-Path $PSScriptRoot "run-ui-e2e-vm201.ps1") -Root $Root -User $User -Filter "Area=AppUpdate" -TimeoutMin 40
exit $LASTEXITCODE
