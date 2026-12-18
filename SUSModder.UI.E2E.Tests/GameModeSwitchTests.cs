using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Settings-06: Ustawienia -> tryb Epic -> Zapisz -> komunikat o restarcie -> aplikacja restartuje się w trybie Epic
/// (bez konta Epic pokazuje EpicLoginRequiredDialog) -> "Przełącz na Steam" -> okno główne w trybie Steam.
/// </summary>
[Trait("Area", "Settings")]
public class GameModeSwitchTests
{
    [Fact]
    public void SwitchSteamToEpic_RestartsInEpicMode_ThenBackToSteam()
    {
        using var session = new AppSession("game-mode-switch");
        var main = session.CompleteFirstRun();

        session.WaitFor(main, "SettingsSidebarButton").AsButton().Invoke();
        session.WaitForAny("GameModeEpic").AsRadioButton().IsChecked = true;
        session.WaitForAny("SettingsSaveButton").AsButton().Invoke();

        // Komunikat "trzeba uruchomić ponownie": inline dialog okna głównego albo MessageDialog.
        var ok = Retry.WhileNull(() => session.FindAllAny("InlineDialogPrimaryButton").FirstOrDefault() ?? session.FindAllAny("OkButton").FirstOrDefault(),
            TimeSpan.FromSeconds(60), TimeSpan.FromMilliseconds(500), ignoreException: true).Result;
        session.Artifact("uia-after-save.txt", session.DumpAll());
        Assert.True(ok != null, "no restart notice after switching to Epic (see uia-after-save.txt)");
        ok!.AsButton().Invoke();

        session.AttachRestartedApp(TimeSpan.FromMinutes(2));
        var switchToSteam = Retry.WhileNull(() => session.FindAllAny("SwitchToSteamButton").FirstOrDefault(),
            TimeSpan.FromMinutes(3), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        session.Artifact("uia-after-restart.txt", session.DumpAll());
        Assert.True(switchToSteam != null, "the app did not start in Epic mode (no EpicLoginRequiredDialog, see uia-after-restart.txt)");

        switchToSteam!.AsButton().Invoke();
        var steamMain = Retry.WhileNull(() => session.TopLevelWindows().FirstOrDefault(w => w.ClassName == "MainWindow"),
            TimeSpan.FromMinutes(2), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        Assert.True(steamMain != null, "no main window after switching back to Steam");
        Assert.EndsWith("steam", steamMain!.Title, StringComparison.OrdinalIgnoreCase);
    }
}
