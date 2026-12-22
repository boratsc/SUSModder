using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;

namespace SUSModder.UI.E2E.Tests;

/// <summary>Settings-02: przełączniki zapisane w ustawieniach są takie same po restarcie.</summary>
[Trait("Area", "Settings")]
public class SettingsPersistenceTests
{
    private static readonly string[] Toggles = ["SettingsMinimizeToTrayToggle", "SettingsTelemetryToggle"];

    [Fact]
    public void SavedToggles_SurviveRestart()
    {
        using var session = new AppSession("settings-persistence");
        var main = session.CompleteFirstRun();

        ModFlows.OpenSettingsAdvanced(session, main); // telemetria jest w sekcji "Zaawansowane"
        var expected = new Dictionary<string, ToggleState>();
        foreach (var id in Toggles)
        {
            var toggle = session.WaitForAny(id).AsToggleButton();
            toggle.Toggle();
            expected[id] = toggle.ToggleState;
        }
        session.WaitForAny("SettingsSaveButton").AsButton().Invoke();
        Thread.Sleep(2000); // zapis do pliku ustawień kończy się po kliknięciu, zanim restart zamknie proces

        main = session.Restart();
        ModFlows.OpenSettingsAdvanced(session, main); // telemetria jest w sekcji "Zaawansowane"
        var actual = Toggles.ToDictionary(id => id, id => session.WaitForAny(id).AsToggleButton().ToggleState);
        session.Artifact("uia-settings-after-restart.txt", session.DumpAll());
        Assert.Equal(expected, actual);
    }
}
