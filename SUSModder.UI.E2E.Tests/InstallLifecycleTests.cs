using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Install-01/02 i Install-10 na prawdziwym API i CDN: instalacja full moda z wiersza katalogu (Steam, vanilla z paczki),
/// sprawdzenie plików w izolowanym katalogu modów, potem odinstalowanie z szuflady moda z potwierdzeniem.
/// </summary>
[Trait("Area", "Install")]
public class InstallLifecycleTests
{
    [Fact]
    public void InstallFromCatalog_ThenUninstall_RemovesInstance()
    {
        using var session = new AppSession("install-lifecycle");
        var main = session.CompleteFirstRun();

        ModFlows.InstallFromRow(session, main);
        session.WaitFor(main, "PostInstallDismissButton").AsButton().Invoke();
        // Zaznaczony zainstalowany mod: szuflada pokazuje "Uruchom" (wiersz zaznaczonego moda ukrywa swoje akcje).
        session.WaitForAny("ModLaunchButton");

        var instanceDir = ModFlows.FindInstance(session.ModsRoot);
        Assert.True(instanceDir != null, $"no instance with Among Us.exe and BepInEx under {session.ModsRoot}");
        Assert.NotEmpty(ModFlows.PluginFiles(instanceDir!));

        session.WaitForAny("ModMoreButton").AsButton().Invoke();
        session.WaitForAny("ModUninstallMenuItem").AsMenuItem().Invoke();
        session.WaitForAny("ConfirmButton").AsButton().Invoke();

        var removed = Retry.WhileFalse(() => !Directory.Exists(instanceDir), TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        session.Artifact("uia-after-uninstall.txt", session.DumpAll());
        Assert.True(removed, $"instance directory still exists: {instanceDir}");
        session.WaitForAny("InstallVersionSplit");
    }
}
