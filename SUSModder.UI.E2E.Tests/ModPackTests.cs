using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Modpacks-01 (kod -> podgląd -> instalacja), PackInstance-05 (naprawa) i Modpacks-12 (deep link do działającej aplikacji) na stałym zestawie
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
        var instance = InstallPackByCode(session, main);

        var listed = Retry.WhileNull(() => main.FindFirstDescendant(cf => cf.ByName(PackName)),
            TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        session.Artifact("uia-after-pack-install.txt", session.DumpAll());
        Assert.NotEmpty(ModFlows.PluginFiles(instance));
        Assert.True(listed != null, $"pack '{PackName}' not listed in My packs (see uia-after-pack-install.txt)");
    }

    /// <summary>
    /// PackInstance-05: instancja zestawu z inną wersją gry niż wymaga mod (rekord instancji zmieniony przy zamkniętej
    /// aplikacji) -> "Napraw" w szufladzie zestawu -> zgoda -> naprawa -> rekord ma wymaganą wersję, akcja naprawy znika.
    /// </summary>
    [Fact]
    public void GameVersionMismatch_RepairWithConsent_FixesInstance()
    {
        const string StaleAmongVersion = "2025.3.31";
        using var session = new AppSession("pack-repair");
        var main = session.CompleteFirstRun();
        InstallPackByCode(session, main);
        var db = Path.Combine(session.DataRoot, "Roaming", "SUSModder", "susmodder.db");

        main = session.Restart(whileClosed: () => SetInstanceAmongVersion(db, StaleAmongVersion));
        session.WaitFor(main, "MyPacksTabButton").AsButton().Invoke();
        var item = Retry.WhileNull(() => main.FindFirstDescendant(cf => cf.ByName(PackName)),
            TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(1), ignoreException: true).Result
            ?? throw new TimeoutException($"pack '{PackName}' not listed after restart\n{session.DumpAll()}");
        // Bez myszy (rozłączona sesja RDP odrzuca SendInput): zaznaczenie elementu listy przez UI Automation.
        var listItem = item;
        while (listItem != null && listItem.ControlType != FlaUI.Core.Definitions.ControlType.ListItem) listItem = listItem.Parent;
        Assert.True(listItem != null, $"'{PackName}' is not inside a list item\n{session.DumpAll()}");
        listItem!.AsListBoxItem().Select();

        session.WaitForAny("PackRepairButton", TimeSpan.FromMinutes(2)).AsButton().Invoke();
        session.WaitForAny("InlineDialogPrimaryButton", TimeSpan.FromSeconds(60)).AsButton().Invoke();

        var repaired = Retry.WhileFalse(() => InstanceAmongVersion(db) != StaleAmongVersion && session.FindAllAny("PackRepairButton").Length == 0,
            TimeSpan.FromMinutes(15), TimeSpan.FromSeconds(2), ignoreException: true).Result;
        session.Artifact("uia-after-repair.txt", session.DumpAll());
        Assert.True(repaired, $"repair did not finish: instance still on {InstanceAmongVersion(db)} (see uia-after-repair.txt)");
    }

    /// <summary>"Moje zestawy" -> "Wklej kod" -> podgląd -> "Zainstaluj" -> komunikat o sukcesie; zwraca katalog instancji.</summary>
    private static string InstallPackByCode(AppSession session, AutomationElement main)
    {
        session.WaitFor(main, "MyPacksTabButton").AsButton().Invoke();
        session.WaitForAny("HintEnterPackCodeButton").AsButton().Invoke();
        session.WaitForAny("PackCodeBox").AsTextBox().Text = PackCode;
        session.WaitForAny("PackCodeOkButton").AsButton().Invoke();
        session.WaitForAny("PackPreviewInstallButton", TimeSpan.FromSeconds(60)).AsButton().Invoke();

        var instance = Retry.WhileNull(() => ModFlows.FindInstance(session.ModsRoot), TimeSpan.FromMinutes(15), TimeSpan.FromSeconds(2)).Result;
        Assert.True(instance != null, $"no pack instance under {session.ModsRoot}\n{session.DumpAll()}");
        // "Zestaw zainstalowany pomyślnie!" w dialogu okna głównego; lista odświeża się po jego zamknięciu.
        session.WaitForAny("InlineDialogPrimaryButton", TimeSpan.FromMinutes(2)).AsButton().Invoke();
        return instance!;
    }

    private static void SetInstanceAmongVersion(string db, string version)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Pooling=False");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE mod_instances SET among_version = $v";
        cmd.Parameters.AddWithValue("$v", version);
        Assert.True(cmd.ExecuteNonQuery() > 0, "no pack instance row to change");
    }

    private static string? InstanceAmongVersion(string db)
    {
        using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={db};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT among_version FROM mod_instances LIMIT 1";
        return cmd.ExecuteScalar() as string;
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
