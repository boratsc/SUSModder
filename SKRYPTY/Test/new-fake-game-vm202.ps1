# SUS-64: creates a DUMMY "Among Us" install (no Steam/Epic, no real game files) for UI/Launch checks on test VM 202.
#   <Root>\Among Us\Among Us.exe              console stub: writes BepInEx\LogOutput.log, stays alive -LifetimeSec, exits 0
#   <Root>\Among Us\Among Us_Data\globalgamemanagers   contains the Unity-style version string read by GameLocator
# Usage: .\new-fake-game-vm202.ps1 [-Root C:\E2E-work\fakegame] [-Version 2025.9.9] [-LifetimeSec 60]
# Never point -Root at a real game library. File is ASCII on purpose (Windows PowerShell 5.1).
param([string]$Root = "C:\E2E-work\fakegame", [string]$Version = "2025.9.9", [int]$LifetimeSec = 60)
$ErrorActionPreference = "Stop"
if ($Root -match 'steamapps|Epic Games|Program Files') { Write-Host "[fakegame] refusing real-looking root: $Root"; exit 2 }
$game = Join-Path $Root "Among Us"
New-Item -ItemType Directory -Force (Join-Path $game "Among Us_Data") | Out-Null
$src = @"
using System; using System.IO; using System.Threading;
using System.Reflection;
[assembly: AssemblyFileVersion("$Version.0")]
[assembly: AssemblyVersion("$Version.0")]
public static class FakeAmongUs {
  public static int Main(string[] args) {
    string dir = AppDomain.CurrentDomain.BaseDirectory;
    string log = Path.Combine(dir, "BepInEx", "LogOutput.log");
    Directory.CreateDirectory(Path.GetDirectoryName(log));
    File.WriteAllText(log, "[Message:   BepInEx] BepInEx 6.0.0 - Among Us (fake)\r\n[Info   :   BepInEx] Loading [FakeMod 1.0.0]\r\n[Message:   BepInEx] Chainloader startup complete\r\n");
    File.WriteAllText(Path.Combine(dir, "launched-args.txt"), string.Join(" ", args));
    Thread.Sleep($LifetimeSec * 1000);
    return 0;
  }
}
"@
$exe = Join-Path $game "Among Us.exe"
if (Test-Path $exe) { Remove-Item $exe -Force }
Add-Type -TypeDefinition $src -OutputAssembly $exe -OutputType ConsoleApplication
[IO.File]::WriteAllBytes((Join-Path $game "Among Us_Data\globalgamemanagers"), [Text.Encoding]::ASCII.GetBytes("`0`0$Version`0`0"))
Write-Host "[fakegame] $exe version $Version"
