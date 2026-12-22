using FlaUI.Core.AutomationElements;

namespace SUSModder.UI.E2E.Tests;

/// <summary>Catalog-12: "Otwórz folder" w szufladzie zainstalowanego moda otwiera Eksplorator w katalogu instancji.</summary>
[Trait("Area", "Catalog")]
public class OpenFolderTests
{
    [Fact]
    public void OpenFolder_OpensExplorerInInstanceDir()
    {
        using var session = new AppSession("open-folder");
        var main = session.CompleteFirstRun();
        ModFlows.InstallFromRow(session, main);
        session.WaitFor(main, "PostInstallDismissButton").AsButton().Invoke();
        var instanceDir = ModFlows.FindInstance(session.ModsRoot);
        Assert.True(instanceDir != null, $"no instance under {session.ModsRoot}");

        ModFlows.ExpectExplorerOpens(session, Path.GetFileName(instanceDir!), () =>
        {
            session.WaitForAny("ModMoreButton").AsButton().Invoke();
            session.WaitForAny("ModOpenFolderMenuItem").AsMenuItem().Invoke();
        });
    }
}
