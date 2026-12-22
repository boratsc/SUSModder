using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>Shell-09: przełącznik "Konsola deweloperska" otwiera okno konsoli z logami sesji i zamyka je.</summary>
[Trait("Area", "Shell")]
public class ConsoleTests
{
    [Fact]
    public void ConsoleToggle_ShowsLogBacklog_AndClosesWindow()
    {
        using var session = new AppSession("console");
        var main = session.CompleteFirstRun();
        ModFlows.OpenSettingsAdvanced(session, main);

        var toggle = session.WaitForAny("SettingsShowConsoleToggle").AsToggleButton();
        toggle.Toggle();
        var items = session.WaitForAny("LogItemsControl");
        // Bufor wsteczny: logi z uruchomienia aplikacji są widoczne od razu po otwarciu konsoli.
        var hasLogs = Retry.WhileFalse(() => items.FindAllChildren().Length > 0, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(250), ignoreException: true).Result;
        session.Artifact("uia-console.txt", session.DumpAll());
        Assert.True(hasLogs, "console window shows no log entries (see uia-console.txt)");

        toggle.Toggle();
        var closed = Retry.WhileTrue(() => session.FindAllAny("LogItemsControl").Length > 0, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(250)).Result;
        Assert.True(closed, "console window still open after switching the toggle off");
    }
}
