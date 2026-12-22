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

        // Koniec sprawdzania: znacznik czasu. Wyniki bez problemów są w zwiniętym "Pokaż pozostałe szczegóły".
        session.WaitForAny("TimestampText", TimeSpan.FromMinutes(3));
        session.FindAllAny("RestExpander").FirstOrDefault()?.FindFirstDescendant(cf => cf.ByAutomationId("ExpanderHeader"))?.AsToggleButton().Toggle();
        string[] Titles() => session.FindAllAny("ResultsList").Concat(session.FindAllAny("RestList"))
            .SelectMany(l => l.FindAllDescendants(cf => cf.ByControlType(ControlType.Text)))
            .Select(t => t.Name).Where(n => !string.IsNullOrWhiteSpace(n)).ToArray();
        var filled = Retry.WhileFalse(() => Titles().Length >= 3, TimeSpan.FromSeconds(15), TimeSpan.FromMilliseconds(500), ignoreException: true).Result;
        session.Artifact("uia-environment-report.txt", session.DumpAll());
        Assert.True(filled, $"environment report has too few results: {string.Join(" | ", Titles())}");
        Assert.DoesNotContain(session.FindAllAny("ErrorText"), e => !e.IsOffscreen && !string.IsNullOrWhiteSpace(e.Name));

        session.WaitForAny("CloseButton").AsButton().Invoke();
        var closed = Retry.WhileTrue(() => session.FindAllAny("ResultsList").Length > 0, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(250)).Result;
        Assert.True(closed, "environment report still open after Close");
    }
}
