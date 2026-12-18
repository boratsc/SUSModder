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
    internal static readonly string UpdateMod = Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_UPDATE_MOD") ?? "Endless Host Roles";

    [Fact]
    public void InstallOlderVersion_ThenUpdate_ReplacesModFiles()
    {
        using var session = new AppSession("mod-update");
        var (main, instanceDir, olderVersion) = PrepareOlderUnpinnedInstall(session);
        var oldPlugins = ModFlows.PluginsFingerprint(instanceDir);

        // Start aplikacji wymusza sprawdzenie aktualizacji modów.
        session.WaitForAny("ModUpdateButton", TimeSpan.FromMinutes(3)).AsButton().Invoke();
        // Potwierdzenie z listą zmian (UpdateModConfirmDialog) pojawia się tylko w części ścieżek; z szuflady aktualizacja rusza od razu.
        Retry.WhileNull(() => session.FindAllAny("ConfirmButton").FirstOrDefault(), TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(500), ignoreException: true)
            .Result?.AsButton().Invoke();

        // Koniec aktualizacji: szuflada zamienia "Aktualizuj" na "Uruchom".
        var updated = Retry.WhileFalse(() =>
                session.FindAllAny("ModLaunchButton").Length > 0 && session.FindAllAny("ModUpdateButton").Length == 0,
            TimeSpan.FromMinutes(15), TimeSpan.FromSeconds(2), ignoreException: true).Result;
        session.Artifact("uia-after-update.txt", session.DumpAll());
        Assert.True(updated, $"update from {olderVersion} did not finish (see uia-after-update.txt)");
        Assert.NotEqual(oldPlugins, ModFlows.PluginsFingerprint(ModFlows.FindInstance(session.ModsRoot)!));
        }

    /// <summary>
    /// Pierwsza konfiguracja, instalacja starszej wersji z listy przy "Instaluj" (ta sama wersja gry, bez bety), zdjęcie
    /// przypięcia w mapie instalacji przy zamkniętej aplikacji i restart; zwraca okno, katalog instancji i wersję.
    /// Wersja wybrana z listy jest przypięta (bez propozycji aktualizacji, zamierzone); scenariusz dotyczy starej instalacji
    /// bez przypięcia, gdy w katalogu pojawiła się nowsza wersja (auto-aktualizacja wyłączona, inaczej start zaktualizowałby po cichu).
    /// </summary>
    internal static (AutomationElement Main, string InstanceDir, string OlderVersion) PrepareOlderUnpinnedInstall(AppSession session)
    {
        var main = session.CompleteFirstRun();
        ModFlows.Row(session, main, UpdateMod).AsListBoxItem().Select();
        var split = session.WaitForAny("InstallVersionSplit");
        split.FindFirstDescendant(cf => cf.ByAutomationId("PART_SecondaryButton"))!.AsButton().Invoke();

        // Lista wersji ładuje się z API po otwarciu flyoutu; pierwsza pozycja to bieżąca wersja.
        var versions = Retry.WhileEmpty(() => session.FindAllAny("InstallVersionItem"),
            TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1), ignoreException: true).Result ?? [];
        var listing = string.Join("\n", versions.Select(v => $"{v.Name} | Among Us {v.HelpText}"));
        session.Artifact("versions.txt", listing);
        Assert.True(versions.Length > 1, $"'{UpdateMod}' has no older versions to update from:\n{listing}");
        var older = versions.Skip(1).FirstOrDefault(v => v.HelpText == versions[0].HelpText
                                                         && !v.Name.Contains("beta", StringComparison.OrdinalIgnoreCase));
        Assert.True(older != null,
            $"no older non-beta version of '{UpdateMod}' for Among Us {versions[0].HelpText}; pick another mod (SUSMODDER_UI_E2E_UPDATE_MOD):\n{listing}");

        var olderVersion = older!.Name;
        older.AsButton().Invoke();
        ModFlows.ExpectInstallSuccess(session, main, "uia-after-old-install.txt");
        session.WaitFor(main, "PostInstallDismissButton").AsButton().Invoke();
        var instanceDir = ModFlows.FindInstance(session.ModsRoot)!;

        main = session.Restart(whileClosed: () => UnpinInstall(instanceDir));
        ModFlows.Row(session, main, UpdateMod).AsListBoxItem().Select();
        return (main, instanceDir, olderVersion);
    }

    private static void UnpinInstall(string instanceDir)
    {
        var mapPath = Path.Combine(instanceDir, ".susmodder-install.json");
        var map = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(mapPath))!;
        var fullMod = map["fullMod"]!;
        fullMod["pinnedInstallVersion"] = null;
        fullMod["disableAutoUpdatePrompt"] = false;
        fullMod["autoUpdateEnabled"] = false;
        File.WriteAllText(mapPath, map.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    }
}
