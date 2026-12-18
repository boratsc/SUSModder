using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Modpacks-01 (kod -> podgląd -> instalacja), PackInstance-05 (naprawa) i Modpacks-12 (deep link do działającej aplikacji)
/// na zestawie z bieżącym Town of Us, tworzonym w przebiegu przez PackFixtures.
/// </summary>
[Trait("Area", "Modpacks")]
public class ModPackTests
{
    // Kod przed otwarciem sesji testu: PackFixtures tworzy zestaw we własnej sesji (aplikacja jest jednoinstancyjna).
    private static string PackCode => PackFixtures.Code(PackVariant.Current);
    private static readonly string PackName = PackFixtures.Specs[PackVariant.Current].Name;

    [Fact]
    public void EnterCode_Preview_Install_PackInMyPacks()
    {
        var code = PackCode;
        using var session = new AppSession("pack-code");
        var main = session.CompleteFirstRun();
        var map = ModFlows.InstallPackByCode(session, main, code, PackName);

        var listed = Retry.WhileNull(() => main.FindFirstDescendant(cf => cf.ByName(PackName)),
            TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        session.Artifact("uia-after-pack-install.txt", session.DumpAll());
        Assert.NotEmpty(ModFlows.PluginFiles(Path.GetDirectoryName(map)!));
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
        var code = PackCode;
        using var session = new AppSession("pack-repair");
        var main = session.CompleteFirstRun();
        ModFlows.InstallPackByCode(session, main, code, PackName);
        var db = Path.Combine(session.DataRoot, "Roaming", "SUSModder", "susmodder.db");

        main = session.Restart(whileClosed: () => SetInstanceAmongVersion(db, StaleAmongVersion));
        session.WaitFor(main, "MyPacksTabButton").AsButton().Invoke();
        // Zestaw w panelu bocznym (podpozycja "Moje zestawy") otwiera szufladę zestawu; Invoke działa bez myszy.
        (Retry.WhileNull(() => main.FindFirstDescendant(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Button).And(cf.ByName(PackName))),
                TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(1), ignoreException: true).Result
            ?? throw new TimeoutException($"pack '{PackName}' not in the sidebar after restart\n{session.DumpAll()}"))
            .AsButton().Invoke();

        session.WaitForAny("PackRepairButton", TimeSpan.FromMinutes(2)).AsButton().Invoke();
        session.WaitForAny("InlineDialogPrimaryButton", TimeSpan.FromSeconds(60)).AsButton().Invoke();

        var repaired = Retry.WhileFalse(() => InstanceAmongVersion(db) != StaleAmongVersion && session.FindAllAny("PackRepairButton").Length == 0,
            TimeSpan.FromMinutes(15), TimeSpan.FromSeconds(2), ignoreException: true).Result;
        session.Artifact("uia-after-repair.txt", session.DumpAll());
        Assert.True(repaired, $"repair did not finish: instance still on {InstanceAmongVersion(db)} (see uia-after-repair.txt)");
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
        var code = PackCode;
        using var session = new AppSession("pack-deeplink");
        session.CompleteFirstRun();

        using var second = session.StartSecondInstance($"susmodder://pack/{code}");
        var preview = Retry.WhileNull(() => session.FindAllAny("PackPreviewInstallButton").FirstOrDefault(),
            TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        session.Artifact("uia-after-deeplink.txt", session.DumpAll());
        Assert.True(preview != null, "deep link did not open the pack preview in the running app (see uia-after-deeplink.txt)");
        Assert.True(second.WaitForExit(TimeSpan.FromSeconds(30)), "the second instance did not exit after handing over the link");
        Assert.False(session.App.HasExited, "the first instance exited");
    }
}
