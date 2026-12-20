using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Tools-06: Narzędzia -> "Wczytaj konfigurację z pliku .txt" -> systemowy wybór pliku -> plik skopiowany do danych gry
/// (%USERPROFILE%\AppData\LocalLow\Innersloth\Among Us, poza izolacją testu: plik o unikalnej nazwie usuwany w finally).
/// </summary>
[Trait("Area", "Tools")]
public class ToolsLoadTxtTests
{
    [Fact]
    public void LoadTxt_PickFile_CopiedToGameData()
    {
        using var session = new AppSession("tools-txt");
        var main = session.CompleteFirstRun();
        var source = Path.Combine(session.RunDir, $"e2e-preset-{Guid.NewGuid():N}.txt");
        File.WriteAllText(source, "SUSModder UI E2E Tools-06");
        var copied = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"AppData\LocalLow\Innersloth\Among Us", Path.GetFileName(source));

        try
        {
            session.WaitFor(main, "MoreMenuButton").AsButton().Invoke();
            session.WaitForAny("FabToolsButton").AsButton().Invoke();
            session.WaitForAny("ToolsLoadTxtButton").AsButton().Invoke();

            var desktop = session.Automation.GetDesktop();
            AutomationElement? Dialog() => main.FindFirstChild(cf => cf.ByClassName("#32770")) ?? desktop.FindFirstChild(cf => cf.ByClassName("#32770"));
            var dialog = Retry.WhileNull(Dialog, TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(500), ignoreException: true).Result;
            Assert.True(dialog != null, $"no file picker after 'load from txt'\n{session.DumpAll()}");
            session.Artifact("uia-file-picker.txt", AppSession.DumpTree(dialog!));

            // Pole "Nazwa pliku" (1148) i "Otwórz" (1).
            var edit = dialog!.FindFirstDescendant(cf => cf.ByAutomationId("1148").And(cf.ByControlType(ControlType.Edit)))
                       ?? dialog.FindFirstDescendant(cf => cf.ByControlType(ControlType.Edit));
            Assert.True(edit != null, "no file name edit in the picker (see uia-file-picker.txt)");
            edit!.AsTextBox().Text = source;
            dialog.FindFirstChild(cf => cf.ByAutomationId("1"))!.AsButton().Invoke();

            var ok = Retry.WhileNull(() => session.FindAllAny("OkButton").FirstOrDefault() ?? session.FindAllAny("InlineDialogPrimaryButton").FirstOrDefault(),
                TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(500), ignoreException: true).Result;
            session.Artifact("uia-after-txt.txt", session.DumpAll());
            Assert.True(File.Exists(copied), $"{copied} not created (see uia-after-txt.txt)");
            Assert.Equal(File.ReadAllText(source), File.ReadAllText(copied));
            Assert.True(ok != null, "no confirmation after loading the txt (see uia-after-txt.txt)");
            ok!.AsButton().Invoke();
        }
        finally
        {
            File.Delete(copied);
        }
    }
}
