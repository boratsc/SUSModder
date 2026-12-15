using System.Diagnostics;
using SUSModder.Core.Utilities;

namespace SUSModder.E2E.Tests.Elevation;

/// <summary>
/// SUS-57: skrypty PowerShell uruchamiane przez -EncodedCommand z Verb=runas (UseShellExecute), dokładnie jak w
/// produkcji (FileSystemUtilities.DeleteWithElevatedPermissionsWindows, naprawa certyfikatów). Testy sprawdzają to,
/// czego nie widzą testy jednostkowe: że linia poleceń z Base64 działa z runas, że proces jest naprawdę
/// podwyższony, że ścieżki z apostrofem, '[', '%', '&amp;' i typograficznym cudzysłowem trafiają w DOBRY katalog.
/// Wymaga Windows z kontem administratora (na VM 202 sesja ssh jest podwyższona, więc UAC nie pyta).
/// Test importu certyfikatów zmienia magazyn LocalMachine\Root: tylko gdy SUSMODDER_E2E_ISOLATED_VM=1.
/// </summary>
public sealed class ElevatedPowerShellTests : IDisposable
{
    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(90);

    // Nazwa z wszystkimi znakami, które psuły ścieżki w PowerShell/cmd (poza '"', którego Windows nie dopuszcza).
    private const string NastyName = "it's [ab] & 100% ‘q’ zażółć";

    private readonly E2ETestContext _ctx = new("elevation");

    public void Dispose() => _ctx.Dispose();

    private static bool IsWindows => OperatingSystem.IsWindows();

    // Dokładnie ProcessStartInfo z produkcji, plus limit czasu (bez desktopu UAC wisiałby bez końca).
    private static int RunElevated(string script)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = FileSystemUtilities.BuildPowerShellEncodedArguments(script),
            UseShellExecute = true,
            Verb = "runas",
            CreateNoWindow = true,
        };
        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Process.Start zwrócił null");
        if (!process.WaitForExit(ProcessTimeout))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"Podwyższony PowerShell nie zakończył się w {ProcessTimeout.TotalSeconds}s (czeka UAC?)");
        }
        return process.ExitCode;
    }

    [Fact]
    public void EncodedCommand_WithRunas_RunsElevated()
    {
        Assert.SkipUnless(IsWindows, "Tylko Windows");
        var marker = Path.Combine(_ctx.ArtifactsDir, NastyName + ".txt");
        var script = $@"
            $p = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
            Set-Content -LiteralPath '{FileSystemUtilities.EscapePowerShellSingleQuoted(marker)}' -Value $p.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator) -Encoding ascii
            exit 7";

        var exit = RunElevated(script);

        Assert.Equal(7, exit); // kod wyjścia przechodzi przez runas + EncodedCommand
        Assert.True(File.Exists(marker), "Skrypt nie zapisał pliku o nazwie z apostrofem/[/%/&");
        Assert.Equal("True", File.ReadAllText(marker).Trim());
    }

    [Fact]
    public void ElevatedDelete_WithNastyPath_DeletesOnlyTheLiteralDirectory()
    {
        Assert.SkipUnless(IsWindows, "Tylko Windows");
        var target = Path.Combine(_ctx.ArtifactsDir, "d" + NastyName + "[ab]");
        // 'd[ab]' jako -Path trafiłoby w "da" i "db": decoye muszą przeżyć.
        var decoyA = Path.Combine(_ctx.ArtifactsDir, "d" + NastyName + "a");
        var decoyB = Path.Combine(_ctx.ArtifactsDir, "d" + NastyName + "b");
        foreach (var d in new[] { target, decoyA, decoyB })
        {
            Directory.CreateDirectory(Path.Combine(d, "sub"));
            File.WriteAllText(Path.Combine(d, "sub", "f.txt"), "x");
        }
        // plik tylko do odczytu: Remove-Item -Force ma go usunąć
        File.SetAttributes(Path.Combine(target, "sub", "f.txt"), FileAttributes.ReadOnly);

        RunElevated(FileSystemUtilities.BuildElevatedDeleteScript(target));

        Assert.False(Directory.Exists(target), "Docelowy katalog powinien zostać usunięty");
        Assert.True(Directory.Exists(decoyA), "Katalog dopasowany wildcardem został usunięty (regresja -Path)");
        Assert.True(Directory.Exists(decoyB), "Katalog dopasowany wildcardem został usunięty (regresja -Path)");
    }

    [Fact]
    public void ElevatedDelete_PathWithPercentVariable_IsNotExpanded()
    {
        Assert.SkipUnless(IsWindows, "Tylko Windows");
        // Katalog nazwany dosłownie %TEMP_E2E%: usunięcie ma trafić w niego, nie w rozwinięcie zmiennej.
        var target = Path.Combine(_ctx.ArtifactsDir, "%TEMP_E2E%");
        var expanded = Path.Combine(_ctx.ArtifactsDir, "EXPANDED");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(expanded);
        Environment.SetEnvironmentVariable("TEMP_E2E", expanded);
        try
        {
            RunElevated(FileSystemUtilities.BuildElevatedDeleteScript(target));
        }
        finally
        {
            Environment.SetEnvironmentVariable("TEMP_E2E", null);
        }

        Assert.False(Directory.Exists(target));
        Assert.True(Directory.Exists(expanded), "Zmienna %TEMP_E2E% została rozwinięta: usunięto obcy katalog");
    }

    [Fact]
    public async Task ElevatedDelete_UacDenied_ReturnsFalseAndKeepsDirectory()
    {
        Assert.SkipUnless(IsWindows, "Tylko Windows");
        Assert.SkipUnless(Environment.GetEnvironmentVariable("SUSMODDER_E2E_UAC_DENY") == "1",
            "Wymaga interaktywnej sesji i odmowy w oknie UAC (SKRYPTY/Test/uac-answer-vm202.sh deny)");
        var target = Path.Combine(_ctx.ArtifactsDir, "uac-denied " + NastyName);
        Directory.CreateDirectory(Path.Combine(target, "sub"));
        File.WriteAllText(Path.Combine(target, "sub", "f.txt"), "x");

        // Produkcyjna prywatna metoda: odmowa w UAC = Win32Exception 1223 z Process.Start, łapana i zamieniana w false.
        var method = typeof(FileSystemUtilities).GetMethod("DeleteWithElevatedPermissionsWindows",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var ok = await (Task<bool>)method.Invoke(null, new object?[] { target, null })!;

        Assert.False(ok);
        Assert.True(File.Exists(Path.Combine(target, "sub", "f.txt")), "Odmowa UAC nie może usuwać danych");
    }

    [Fact]
    public void CertificateRepair_CertutilThenImport_WorksWithNastyTempPath()
    {
        Assert.SkipUnless(IsWindows, "Tylko Windows");
        Assert.SkipUnless(Environment.GetEnvironmentVariable("SUSMODDER_E2E_ISOLATED_VM") == "1",
            "Zmienia Cert:\\LocalMachine\\Root: tylko na izolowanej VM (SUSMODDER_E2E_ISOLATED_VM=1)");

        var dir = Path.Combine(_ctx.ArtifactsDir, NastyName);
        Directory.CreateDirectory(dir);
        var sst = Path.Combine(dir, "roots.sst");

        // Krok 1 z produkcji: certutil bezpośrednio (bez cmd /c), runas.
        var certutil = new ProcessStartInfo
        {
            FileName = "certutil.exe",
            Arguments = $"-generateSSTFromWU \"{sst}\"",
            UseShellExecute = true,
            Verb = "runas",
            CreateNoWindow = true,
        };
        using (var p = Process.Start(certutil)!)
        {
            Assert.True(p.WaitForExit(ProcessTimeout), "certutil -generateSSTFromWU nie zakończył się");
            Assert.True(0 == p.ExitCode, $"certutil exit 0x{p.ExitCode:X} (brak dostępu do Windows Update?)");
        }
        Assert.True(File.Exists(sst) && new FileInfo(sst).Length > 0, "Brak pliku SST po certutil");

        // Krok 2: import przez -EncodedCommand + runas. Liczymy certyfikaty w magazynie przed i po.
        var countBefore = CountRootCerts();
        var exit = RunElevated(FileSystemUtilities.BuildCertificateImportScript(sst));
        var countAfter = CountRootCerts();

        Assert.Equal(0, exit);
        Assert.True(countAfter >= countBefore, $"Liczba certyfikatów spadła: {countBefore} -> {countAfter}");
        _ctx.WriteArtifact("cert-repair.txt", $"root certs before={countBefore} after={countAfter} sstBytes={new FileInfo(sst).Length}");
    }

    private static int CountRootCerts()
    {
        using var store = new System.Security.Cryptography.X509Certificates.X509Store(
            System.Security.Cryptography.X509Certificates.StoreName.Root,
            System.Security.Cryptography.X509Certificates.StoreLocation.LocalMachine);
        store.Open(System.Security.Cryptography.X509Certificates.OpenFlags.ReadOnly);
        return store.Certificates.Count;
    }
}
