using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>Catalog-03: gwiazdka ulubionych, filtr "tylko ulubione" i trwałość po restarcie.</summary>
[Trait("Area", "Catalog")]
public class FavoritesTests
{
    [Fact]
    public void Favorite_FilterShowsOnlyIt_AndSurvivesRestart()
    {
        using var session = new AppSession("favorites");
        var main = session.CompleteFirstRun();

        var row = ModFlows.Row(session, main);
        // Inny wiersz katalogu (ma "Instaluj"), który filtr ulubionych ma ukryć.
        var other = main.FindAllDescendants(cf => cf.ByControlType(ControlType.ListItem))
            .Where(r => r.Name != ModFlows.ModName && r.FindFirstDescendant(cf => cf.ByAutomationId("RowInstallButton")) != null)
            .Select(r => r.Name).FirstOrDefault();
        Assert.True(other != null, $"no second catalog row\n{session.DumpAll()}");

        // Gwiazdka nieulubionego moda jest widoczna tylko przy najechaniu albo fokusie wiersza.
        row.Focus();
        session.WaitFor(row, "RowFavoriteStar").AsToggleButton().Toggle();
        Assert.True(Retry.WhileFalse(() => Star(session, main).ToggleState == ToggleState.On, TimeSpan.FromSeconds(10), ignoreException: true).Result,
            "star did not turn on");

        session.WaitFor(main, "BrowserFavoritesFilter").AsButton().Invoke();
        var hidden = Retry.WhileFalse(() => main.FindFirstDescendant(cf => cf.ByControlType(ControlType.ListItem).And(cf.ByName(other!))) == null,
            TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(250), ignoreException: true).Result;
        session.Artifact("uia-favorites-filter.txt", session.DumpAll());
        Assert.True(hidden, $"favorites filter still shows '{other}'");
        ModFlows.Row(session, main);

        main = session.Restart();
        Assert.True(Retry.WhileFalse(() => Star(session, main).ToggleState == ToggleState.On, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(1), ignoreException: true).Result,
            $"favorite lost after restart\n{session.DumpAll()}");
    }

    private static ToggleButton Star(AppSession session, AutomationElement main) =>
        session.WaitFor(ModFlows.Row(session, main), "RowFavoriteStar", TimeSpan.FromSeconds(5)).AsToggleButton();
}
