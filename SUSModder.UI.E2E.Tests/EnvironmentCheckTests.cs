using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>Repair-07: test środowiska z propozycji po pierwszej konfiguracji daje raport z wynikami i zamyka się.</summary>
[Trait("Area", "Repair")]
public class EnvironmentCheckTests
{
    [Fact]
    public void EnvironmentCheck_ShowsReport_AndCloses()
    {
        using var session = new AppSession("environment-check");
        session.CompleteFirstRun(runEnvironmentCheck: true);

        var results = session.WaitForAny("ResultsList", TimeSpan.FromMinutes(3));
        string[] Titles() => results.FindAllDescendants(cf => cf.ByControlType(ControlType.Text))
            .Select(t => t.Name).Where(n => !string.IsNullOrWhiteSpace(n)).ToArray();
        var filled = Retry.WhileFalse(() => Titles().Length >= 3, TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        session.Artifact("uia-environment-report.txt", session.DumpAll());
        Assert.True(filled, $"environment report has too few results: {string.Join(" | ", Titles())}");

        session.WaitForAny("CloseButton").AsButton().Invoke();
        var closed = Retry.WhileTrue(() => session.FindAllAny("ResultsList").Length > 0, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(250)).Result;
        Assert.True(closed, "environment report still open after Close");
    }
}
