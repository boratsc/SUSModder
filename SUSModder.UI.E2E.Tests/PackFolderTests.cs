using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>PackInstance-14: "Otwórz folder" w szufladzie zestawu otwiera Eksplorator w katalogu instancji zestawu.</summary>
[Trait("Area", "PackInstance")]
public class PackFolderTests
{
    [Fact]
    public void OpenPackFolder_OpensExplorerInInstanceDir()
    {
        var spec = PackFixtures.Specs[PackVariant.Current];
        var code = PackFixtures.Code(PackVariant.Current);
        using var session = new AppSession("pack-folder");
        var main = session.CompleteFirstRun();
        var map = ModFlows.InstallPackByCode(session, main, code, spec.Name);

        session.WaitFor(main, "MyPacksTabButton").AsButton().Invoke();
        (Retry.WhileNull(() => main.FindFirstDescendant(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Button).And(cf.ByName(spec.Name))),
                TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(1), ignoreException: true).Result
            ?? throw new TimeoutException($"pack '{spec.Name}' not in the sidebar\n{session.DumpAll()}"))
            .AsButton().Invoke();

        ModFlows.ExpectExplorerOpens(session, Path.GetFileName(Path.GetDirectoryName(map)!), () =>
        {
            session.WaitForAny("PackMoreButton").AsButton().Invoke();
            session.WaitForAny("PackOpenFolderMenuItem").AsMenuItem().Invoke();
        });
    }
}
