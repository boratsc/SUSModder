using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>Settings-05: "Przeglądaj" otwiera systemowy wybór folderu, wybrany katalog trafia do pola ścieżki modów.</summary>
[Trait("Area", "Settings")]
public class SettingsBrowseTests
{
    [Fact]
    public void Browse_PickFolder_PathInField()
    {
        using var session = new AppSession("settings-browse");
        var main = session.CompleteFirstRun();
        var target = Path.Combine(session.RunDir, "picked-mods");
        Directory.CreateDirectory(target);

        session.WaitFor(main, "SettingsSidebarButton").AsButton().Invoke();
        session.WaitForAny("SettingsBrowseModsPathButton").AsButton().Invoke();

        // Systemowy dialog (#32770) należy do okna głównego; w UIA bywa jego dzieckiem albo oknem na pulpicie.
        var desktop = session.Automation.GetDesktop();
        AutomationElement? Dialog() => main.FindFirstChild(cf => cf.ByClassName("#32770")) ?? desktop.FindFirstChild(cf => cf.ByClassName("#32770"));
        var dialog = Retry.WhileNull(Dialog, TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(500), ignoreException: true).Result;
        Assert.True(dialog != null, $"no folder picker after Browse\n{session.DumpAll()}");
        session.Artifact("uia-folder-picker.txt", AppSession.DumpTree(dialog!));

        // Pole "Folder:" (1152) i "Wybierz folder" (1); pierwsze kliknięcie po wpisaniu ścieżki może tylko do niej przejść.
        var edit = dialog!.FindFirstDescendant(cf => cf.ByAutomationId("1152").And(cf.ByControlType(FlaUI.Core.Definitions.ControlType.Edit)))
                   ?? dialog.FindFirstDescendant(cf => cf.ByControlType(FlaUI.Core.Definitions.ControlType.Edit));
        Assert.True(edit != null, "no folder edit in the picker (see uia-folder-picker.txt)");
        edit!.AsTextBox().Text = target;
        for (var i = 0; i < 3 && Dialog() != null; i++)
        {
            Dialog()?.FindFirstChild(cf => cf.ByAutomationId("1"))?.AsButton().Invoke();
            Thread.Sleep(1500);
        }
        Assert.True(Dialog() == null, $"folder picker still open\n{session.DumpAll()}");

        var box = session.WaitForAny("SettingsModsPathBox").AsTextBox();
        var picked = Retry.WhileFalse(() => string.Equals(box.Text.TrimEnd('\\'), target, StringComparison.OrdinalIgnoreCase),
            TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(500), ignoreException: true).Result;
        Assert.True(picked, $"mods path field is '{box.Text}', expected '{target}'");
    }
}
