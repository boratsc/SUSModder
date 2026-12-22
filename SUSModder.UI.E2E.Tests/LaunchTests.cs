using System.Diagnostics;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Launch-01: "Uruchom grę" po instalacji -> proces gry z katalogu instancji, BepInEx kończy ładowanie wtyczek.
/// Uruchamia prawdziwą grę (Steam musi działać); runner robi kopię LocalLow\Innersloth i zamyka grę po teście.
/// Mod: SUSMODDER_UI_E2E_LAUNCH_MOD, domyślnie "Syzyfowy ToU" (Town of Us pada na vm201 przez limit pamięci wirtualnego GPU).
/// SUSMODDER_UI_E2E_LAUNCH_PLATFORM=epic: prawdziwa sesja Epic konta na vm201 (jak PackVariantTests). Epic pobiera grę dopiero
/// przy pierwszym starcie i przepina na nią wpis legendary: przed testem zrób kopię installed.json i przywróć ją po nim.
/// </summary>
[Trait("Area", "Launch")]
public class LaunchTests
{
    private static readonly string LaunchMod = Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_LAUNCH_MOD") ?? "Syzyfowy ToU";
    private static readonly bool Epic = Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_LAUNCH_PLATFORM") == "epic";

    [Fact]
    public void LaunchAfterInstall_StartsGameWithBepInEx()
    {
        using var session = new AppSession("launch", realEpicSession: Epic);
        var main = session.CompleteFirstRun(platformId: Epic ? "PlatformEpic" : "PlatformSteam");
        ModFlows.InstallFromRow(session, main, LaunchMod);
        var instanceDir = Epic ? session.ModsRoot : ModFlows.FindInstance(session.ModsRoot)!;

        session.WaitFor(main, "PostInstallLaunchButton").AsButton().Invoke();
        try
        {
            var game = Retry.WhileNull(() => GameProcess(instanceDir), TimeSpan.FromMinutes(Epic ? 12 : 2), TimeSpan.FromSeconds(1), ignoreException: true).Result;
            session.Artifact("uia-after-launch.txt", session.DumpAll());
            Assert.True(game != null, $"no Among Us process from {instanceDir} (see uia-after-launch.txt)");

            var bepLog = Path.Combine(Path.GetDirectoryName(game!.MainModule!.FileName)!, "BepInEx", "LogOutput.log");
            // BepInEx pisze do logu, gdy gra trzyma go otwartego: czytamy ze współdzieleniem zapisu.
            var loaded = Retry.WhileFalse(() => ReadShared(bepLog).Contains("Chainloader startup complete"),
                TimeSpan.FromMinutes(4), TimeSpan.FromSeconds(2), ignoreException: true).Result;
            session.Artifact("bepinex-LogOutput.log", ReadShared(bepLog));
            Assert.True(loaded, "BepInEx did not finish loading plugins (see bepinex-LogOutput.log)");
            Assert.False(game.HasExited, $"game exited early with code {(game.HasExited ? game.ExitCode : 0)}");
        }
        finally
        {
            GameProcess(instanceDir)?.Kill();
        }
    }

    private static Process? GameProcess(string instanceDir) =>
        Process.GetProcessesByName("Among Us").FirstOrDefault(p =>
        {
            try { return p.MainModule?.FileName.StartsWith(instanceDir, StringComparison.OrdinalIgnoreCase) == true; }
            catch { return false; }
        });

    private static string ReadShared(string path)
    {
        if (!File.Exists(path)) return "";
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new StreamReader(stream).ReadToEnd();
    }
}
