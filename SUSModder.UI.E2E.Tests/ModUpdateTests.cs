using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// ModUpdate-02: instalacja starszej wersji z listy wersji przy "Instaluj" (ta sama wersja Among Us, bez bety),
/// potem "Aktualizuj" -> potwierdzenie -> pliki moda podmienione, szuflada pokazuje "Uruchom".
/// Mod: SUSMODDER_UI_E2E_UPDATE_MOD, domyślnie "Endless Host Roles" (kilka wersji na tę samą wersję gry; Town of Us ma tylko jedną).
/// </summary>
[Trait("Area", "ModUpdate")]
public class ModUpdateTests
{
    private static readonly string UpdateMod = Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_UPDATE_MOD") ?? "Endless Host Roles";

    [Fact]
    public void InstallOlderVersion_ThenUpdate_ReplacesModFiles()
    {
        using var session = new AppSession("mod-update");
        var main = session.CompleteFirstRun();

        ModFlows.Row(session, main, UpdateMod).AsListBoxItem().Select();
        var split = session.WaitForAny("InstallVersionSplit");
        split.FindFirstDescendant(cf => cf.ByAutomationId("PART_SecondaryButton"))!.AsButton().Invoke();

        // Lista wersji ładuje się z API po otwarciu flyoutu; pierwsza pozycja to bieżąca wersja.
        var versions = Retry.WhileEmpty(() => session.FindAllAny("InstallVersionItem"),
            TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1)).Result ?? [];
        var listing = string.Join("\n", versions.Select(v => $"{v.Name} | Among Us {v.HelpText}"));
        session.Artifact("versions.txt", listing);
        Assert.True(versions.Length > 1, $"'{UpdateMod}' has no older versions to update from:\n{listing}");
        var older = versions.Skip(1).FirstOrDefault(v => v.HelpText == versions[0].HelpText
                                                         && !v.Name.Contains("beta", StringComparison.OrdinalIgnoreCase));
        Assert.True(older != null,
            $"no older non-beta version of '{UpdateMod}' for Among Us {versions[0].HelpText}; pick another mod (SUSMODDER_UI_E2E_UPDATE_MOD):\n{listing}");

        older!.AsButton().Invoke();
        ModFlows.ExpectInstallSuccess(session, main, "uia-after-old-install.txt");
        session.WaitFor(main, "PostInstallDismissButton").AsButton().Invoke();
        var instanceDir = ModFlows.FindInstance(session.ModsRoot)!;
        var oldPlugins = ModFlows.PluginsFingerprint(instanceDir);

        // Aplikacja sprawdza aktualizacje modów co 5 min (MainWindowViewModel.StatusBar), więc "Aktualizuj" pojawia się z opóźnieniem.
        session.WaitForAny("ModUpdateButton", TimeSpan.FromMinutes(7)).AsButton().Invoke();
        session.WaitForAny("ConfirmButton", TimeSpan.FromSeconds(60)).AsButton().Invoke();

        // Koniec aktualizacji: szuflada zamienia "Aktualizuj" na "Uruchom".
        var updated = Retry.WhileFalse(() =>
                session.FindAllAny("ModLaunchButton").Length > 0 && session.FindAllAny("ModUpdateButton").Length == 0,
            TimeSpan.FromMinutes(15), TimeSpan.FromSeconds(2)).Result;
        session.Artifact("uia-after-update.txt", session.DumpAll());
        Assert.True(updated, $"update from {older.Name} did not finish (see uia-after-update.txt)");
        Assert.NotEqual(oldPlugins, ModFlows.PluginsFingerprint(ModFlows.FindInstance(session.ModsRoot)!));
    }
}
