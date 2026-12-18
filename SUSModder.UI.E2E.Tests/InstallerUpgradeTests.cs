using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// AppUpdate-09 + AppUpdate-02 na prawdziwych danych konta (tylko izolowana VM 202, SUSMODDER_E2E_ISOLATED_VM=1):
/// Setup 3.1.5 + baza zapisana przez 3.1.5 -> Setup 4.x tej gałęzi (zbudowany jako 4.0.1) nad nią -> aplikacja startuje
/// bez pierwszej konfiguracji, baza zmigrowana -> updater tej gałęzi proponuje nowszą wersję z produkcyjnego feedu
/// (kanał z bazy 3.1.5: beta) -> "Tak" -> po restarcie działa wersja wyższa niż 4.0.1.
/// Instalatory: SUSMODDER_UI_E2E_SETUP_3X, SUSMODDER_UI_E2E_SETUP_4X (przygotowuje run-installer-e2e-vm202.ps1).
/// </summary>
[Trait("Area", "AppUpdate")]
public class InstallerUpgradeTests
{
    [Fact]
    public void Upgrade3xWithInstaller_ThenSelfUpdateFromProductionFeed()
    {
        if (Environment.GetEnvironmentVariable("SUSMODDER_E2E_ISOLATED_VM") != "1")
            Assert.Skip("installs over the real profile: only on the isolated VM 202 (SUSMODDER_E2E_ISOLATED_VM=1)");
        var setup3x = Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_SETUP_3X") ?? throw new InvalidOperationException("SUSMODDER_UI_E2E_SETUP_3X");
        var setup4x = Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_SETUP_4X") ?? throw new InvalidOperationException("SUSMODDER_UI_E2E_SETUP_4X");
        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SUSModder");
        var db = Path.Combine(appData, "susmodder.db");
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SUSModder", "current", "SUSModder.exe");
        Assert.False(File.Exists(db), $"profile not clean ({db}): roll VM 202 back to clean-baseline");

        RunSetup(setup3x);
        Assert.StartsWith("3.1.5", Version(exe));
        Directory.CreateDirectory(appData);
        File.Copy(RepoFile("SUSModder.E2E.Tests", "Upgrade", "Fixtures", "susmodder-3.1.5.db"), db, overwrite: true);
        Assert.Equal(18, UserVersion(db));

        RunSetup(setup4x);
        Assert.StartsWith("4.0.1", Version(exe));

        using var session = new AppSession("installer-upgrade", exe: exe, isolated: false);
        using var cleanup = new KillOnDispose(exe); // po aktualizacji zostaje proces spoza sesji (restart Velopack)
        var main = Retry.WhileNull(() => session.TopLevelWindows().FirstOrDefault(w => w.ClassName == "MainWindow"),
            TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        session.Artifact("uia-after-upgrade.txt", session.DumpAll());
        Assert.True(main != null, "4.x did not reach the main window on the 3.1.5 profile (see uia-after-upgrade.txt)");
        Assert.Empty(session.FindAllAny("LanguagePolish")); // ustawienia z 3.1.5 zachowane: bez pierwszej konfiguracji
        Assert.True(UserVersion(db) > 18, $"database not migrated: user_version {UserVersion(db)}");

        // AppUpdate-02: start sprawdza feed Velopack i pokazuje VelopackUpdateDialog.
        session.WaitForAny("YesButton", TimeSpan.FromMinutes(3)).AsButton().Invoke();
        session.AttachRestartedApp(TimeSpan.FromMinutes(10));
        Assert.NotNull(Retry.WhileNull(() => session.TopLevelWindows().FirstOrDefault(w => w.ClassName == "MainWindow"),
            TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(1), ignoreException: true).Result);
        var updated = Version(exe);
        session.Artifact("versions.txt", $"after self-update: {updated}");
        Assert.True(System.Version.Parse(updated.Split('-', '+')[0]) > new Version(4, 0, 1), $"still on {updated} after the update");
    }

    private static void RunSetup(string setup)
    {
        using var p = Process.Start(new ProcessStartInfo(setup, "--silent") { UseShellExecute = false })!;
        Assert.True(p.WaitForExit(TimeSpan.FromMinutes(10)), $"{setup} did not finish in 10 min");
        Assert.Equal(0, p.ExitCode);
        // Starsze instalatory mogą mimo --silent uruchomić aplikację: test steruje nią sam.
        foreach (var app in Process.GetProcessesByName("SUSModder")) { app.Kill(); app.WaitForExit(10_000); }
    }

    /// <summary>Wersja zainstalowanego pakietu Velopack (current\sq.version); ProductVersion exe to 1.0.0 w 3.x.</summary>
    private static string Version(string exe) =>
        System.Xml.Linq.XDocument.Load(Path.Combine(Path.GetDirectoryName(exe)!, "sq.version"))
            .Descendants().First(e => e.Name.LocalName == "version").Value;

    private static int UserVersion(string db)
    {
        // Nagłówek SQLite: user_version to big-endian int pod offsetem 60.
        using var f = new FileStream(db, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var b = new byte[64];
        f.ReadExactly(b);
        return (b[60] << 24) | (b[61] << 16) | (b[62] << 8) | b[63];
    }

    private static string RepoFile(params string[] parts)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine([dir.FullName, .. parts]);
            if (File.Exists(candidate)) return candidate;
        }
        throw new FileNotFoundException(Path.Combine(parts));
    }

    private sealed class KillOnDispose(string exe) : IDisposable
    {
        public void Dispose()
        {
            foreach (var p in Process.GetProcessesByName("SUSModder"))
                try { if (string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase)) p.Kill(); }
                catch { /* proces zdążył się zakończyć */ }
        }
    }
}
