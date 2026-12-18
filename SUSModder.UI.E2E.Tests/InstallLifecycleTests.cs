using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Install-01/02 i Install-10 na prawdziwym API i CDN: instalacja full moda z wiersza katalogu (Steam, vanilla z paczki),
/// sprawdzenie plików w izolowanym katalogu modów, potem odinstalowanie z szuflady moda z potwierdzeniem.
/// Mod wybiera SUSMODDER_UI_E2E_MOD (domyślnie "Town of Us").
/// </summary>
[Trait("Area", "Install")]
public class InstallLifecycleTests
{
    private static readonly string ModName = Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_MOD") ?? "Town of Us";

    [Fact]
    public void InstallFromCatalog_ThenUninstall_RemovesInstance()
    {
        using var session = new AppSession("install-lifecycle");
        var main = session.CompleteFirstRun();

        Row(session, main).FindFirstDescendant(cf => cf.ByAutomationId("RowInstallButton"))!.AsButton().Invoke();

        // Koniec instalacji: panel sukcesu albo porażki (pobranie vanilli i moda trwa kilka minut).
        var result = Retry.WhileNull(() => main.FindFirstDescendant(cf =>
                    cf.ByClassName("PostInstallSuccessView").Or(cf.ByClassName("PostInstallFailureView"))),
            TimeSpan.FromMinutes(15), TimeSpan.FromSeconds(2)).Result;
        session.Artifact("uia-after-install.txt", session.DumpAll());
        Assert.True(result != null, "no post-install panel within 15 min (see uia-after-install.txt)");
        Assert.True(result!.ClassName == "PostInstallSuccessView", "install failed (see uia-after-install.txt)");
        session.WaitFor(main, "PostInstallDismissButton").AsButton().Invoke();
        // Zaznaczony zainstalowany mod: szuflada pokazuje "Uruchom" (wiersz zaznaczonego moda ukrywa swoje akcje).
        session.WaitForAny("ModLaunchButton");

        var instanceDir = FindInstance(session.ModsRoot);
        Assert.True(instanceDir != null, $"no instance with Among Us.exe and BepInEx under {session.ModsRoot}");
        Assert.True(Directory.EnumerateFiles(Path.Combine(instanceDir!, "BepInEx", "plugins"), "*.dll", SearchOption.AllDirectories).Any(),
            "BepInEx/plugins has no mod DLL");

        Row(session, main).AsListBoxItem().Select();
        session.WaitForAny("ModMoreButton").AsButton().Invoke();
        session.WaitForAny("ModUninstallMenuItem").AsMenuItem().Invoke();
        session.WaitForAny("ConfirmButton").AsButton().Invoke();

        var removed = Retry.WhileFalse(() => !Directory.Exists(instanceDir), TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(1)).Result;
        session.Artifact("uia-after-uninstall.txt", session.DumpAll());
        Assert.True(removed, $"instance directory still exists: {instanceDir}");
        session.WaitForAny("InstallVersionSplit");
    }

    private static AutomationElement Row(AppSession session, AutomationElement main) =>
        Retry.WhileNull(() => main.FindFirstDescendant(cf => cf.ByControlType(ControlType.ListItem).And(cf.ByName(ModName))),
            TimeSpan.FromSeconds(60), TimeSpan.FromMilliseconds(500)).Result
        ?? throw new TimeoutException($"catalog row '{ModName}' not found\n{session.DumpAll()}");

    private static string? FindInstance(string modsRoot) =>
        Directory.Exists(modsRoot)
            ? Directory.EnumerateFiles(modsRoot, "Among Us.exe", SearchOption.AllDirectories)
                .Select(Path.GetDirectoryName)
                .FirstOrDefault(d => Directory.Exists(Path.Combine(d!, "BepInEx")))
            : null;
}
