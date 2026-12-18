using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Settings-13: Ustawienia -> reset fabryczny -> potwierdzenie -> aplikacja kasuje katalog modów i dane, restartuje się
/// i startuje od pierwszej konfiguracji. Na izolowanym katalogu danych; uruchamiany na vm202 (warstwa D).
/// </summary>
[Trait("Area", "Settings")]
public class FactoryResetTests
{
    [Fact]
    public void FactoryReset_WipesModsAndData_RestartsIntoOnboarding()
    {
        using var session = new AppSession("factory-reset");
        var main = session.CompleteFirstRun();
        var marker = Path.Combine(session.ModsRoot, "e2e-marker");
        Directory.CreateDirectory(marker);
        File.WriteAllText(Path.Combine(marker, "keep-me.txt"), "factory reset must remove the whole mods root");

        session.WaitFor(main, "SettingsSidebarButton").AsButton().Invoke();
        // Reset jest w zwiniętej sekcji "Zaawansowane".
        session.WaitForAny("SettingsAdvancedExpander").FindFirstDescendant(cf => cf.ByAutomationId("ExpanderHeader"))!
            .AsToggleButton().Toggle();
        session.WaitForAny("FactoryResetButton").AsButton().Invoke();
        session.WaitForAny("ResetButton", TimeSpan.FromSeconds(60)).AsButton().Invoke();

        session.AttachRestartedApp(TimeSpan.FromMinutes(2));
        var splash = session.MainWindow(TimeSpan.FromSeconds(90));
        session.Artifact("uia-after-reset.txt", session.DumpAll());
        Assert.NotNull(session.WaitFor(splash, "LanguagePolish", TimeSpan.FromSeconds(90)));
        Assert.False(Directory.Exists(marker), $"mods root content survived the reset: {marker}");
    }
}
