using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Shell-10: z włączonym "Minimalizuj do zasobnika" zamknięcie okna chowa je do tray, proces działa dalej.
/// FirstRun-12 (z tray): druga kopia exe przywraca schowane okno.
/// </summary>
[Trait("Area", "Shell")]
public class TrayTests
{
    [Fact]
    public void CloseWithTrayEnabled_HidesWindow_SecondInstanceRestoresIt()
    {
        using var session = new AppSession("tray");
        var main = session.CompleteFirstRun();
        session.WaitFor(main, "SettingsSidebarButton").AsButton().Invoke();
        var tray = session.WaitForAny("SettingsMinimizeToTrayToggle").AsToggleButton();
        // Zasobnik jest domyślnie włączony; zapis tylko po zmianie ("Zapisz" bez zmian jest nieaktywne).
        if (tray.ToggleState != ToggleState.On)
        {
            tray.Toggle();
            session.WaitForAny("SettingsSaveButton").AsButton().Invoke();
            Thread.Sleep(2000); // zamknięcie okna czyta ustawienie z pliku
        }

        var handle = main.Properties.NativeWindowHandle.Value;
        AppSession.CloseWindowOf(main);
        var hidden = Retry.WhileFalse(() => !Native.IsWindowVisible(handle), TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(250)).Result;
        Assert.False(session.App.HasExited, "the app exited instead of hiding to the tray");
        Assert.True(hidden, "main window still visible after closing with tray enabled");

        using var second = session.StartSecondInstance("");
        Assert.True(second.WaitForExit(TimeSpan.FromSeconds(30)), "second instance did not exit");
        var shown = Retry.WhileFalse(() => Native.IsWindowVisible(handle), TimeSpan.FromSeconds(15), TimeSpan.FromMilliseconds(250)).Result;
        session.Artifact("uia-after-restore.txt", session.DumpAll());
        Assert.True(shown, "second start did not restore the window from the tray");
    }
}
