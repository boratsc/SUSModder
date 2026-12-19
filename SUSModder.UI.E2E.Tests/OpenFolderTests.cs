using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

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
        var folderName = Path.GetFileName(instanceDir!);

        var desktop = session.Automation.GetDesktop();
        AutomationElement[] Explorers() => desktop.FindAllChildren(cf => cf.ByClassName("CabinetWClass"));
        var before = Explorers().Select(w => w.Properties.NativeWindowHandle.ValueOrDefault).ToHashSet();

        session.WaitForAny("ModMoreButton").AsButton().Invoke();
        session.WaitForAny("ModOpenFolderMenuItem").AsMenuItem().Invoke();

        AutomationElement[] opened = [];
        try
        {
            var found = Retry.WhileFalse(() =>
            {
                opened = Explorers().Where(w => !before.Contains(w.Properties.NativeWindowHandle.ValueOrDefault)).ToArray();
                return opened.Any(w => w.Name.Contains(folderName, StringComparison.OrdinalIgnoreCase));
            }, TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(500), ignoreException: true).Result;
            Assert.True(found, $"no Explorer window for '{folderName}'; new windows: {string.Join(", ", opened.Select(w => w.Name))}");
        }
        finally
        {
            foreach (var w in opened) AppSession.CloseWindowOf(w);
        }
    }
}
