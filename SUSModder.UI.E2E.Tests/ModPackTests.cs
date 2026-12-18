using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Modpacks-01 (kod -> podgląd -> instalacja) i Modpacks-12 (deep link do działającej aplikacji) na stałym zestawie
/// testowym z produkcji: SUSMODDER_UI_E2E_PACK_CODE, domyślnie WXBD-VGMQ-E5N5 ("SUS-92 E2E", Town of Us; ModPackCreateTests).
/// </summary>
[Trait("Area", "Modpacks")]
public class ModPackTests
{
    private static readonly string PackCode = Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_PACK_CODE") ?? "WXBD-VGMQ-E5N5";
    private const string PackName = "SUS-92 E2E";

    [Fact]
    public void EnterCode_Preview_Install_PackInMyPacks()
    {
        using var session = new AppSession("pack-code");
        var main = session.CompleteFirstRun();

        session.WaitFor(main, "MyPacksTabButton").AsButton().Invoke();
        session.WaitForAny("HintEnterPackCodeButton").AsButton().Invoke();
        session.WaitForAny("PackCodeBox").AsTextBox().Text = PackCode;
        session.WaitForAny("PackCodeOkButton").AsButton().Invoke();
        session.WaitForAny("PackPreviewInstallButton", TimeSpan.FromSeconds(60)).AsButton().Invoke();

        // Koniec instalacji zestawu: instancja z BepInEx na dysku i zestaw na liście "Moje zestawy".
        var instance = Retry.WhileNull(() => ModFlows.FindInstance(session.ModsRoot), TimeSpan.FromMinutes(15), TimeSpan.FromSeconds(2)).Result;
        // "Zestaw zainstalowany pomyślnie!" w dialogu okna głównego; lista odświeża się po jego zamknięciu.
        session.WaitForAny("InlineDialogPrimaryButton", TimeSpan.FromMinutes(2)).AsButton().Invoke();
        var listed = Retry.WhileNull(() => main.FindFirstDescendant(cf => cf.ByName(PackName)),
            TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        session.Artifact("uia-after-pack-install.txt", session.DumpAll());
        Assert.True(instance != null, $"no pack instance under {session.ModsRoot} (see uia-after-pack-install.txt)");
        Assert.NotEmpty(ModFlows.PluginFiles(instance!));
        Assert.True(listed != null, $"pack '{PackName}' not listed in My packs (see uia-after-pack-install.txt)");
    }

    [Fact]
    public void DeepLinkToRunningApp_OpensPreviewInFirstInstance()
    {
        using var session = new AppSession("pack-deeplink");
        session.CompleteFirstRun();

        using var second = session.StartSecondInstance($"susmodder://pack/{PackCode}");
        var preview = Retry.WhileNull(() => session.FindAllAny("PackPreviewInstallButton").FirstOrDefault(),
            TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        session.Artifact("uia-after-deeplink.txt", session.DumpAll());
        Assert.True(preview != null, "deep link did not open the pack preview in the running app (see uia-after-deeplink.txt)");
        Assert.True(second.WaitForExit(TimeSpan.FromSeconds(30)), "the second instance did not exit after handing over the link");
        Assert.False(session.App.HasExited, "the first instance exited");
    }
}
