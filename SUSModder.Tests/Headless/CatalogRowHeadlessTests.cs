using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Headless.XUnit;
using SUSModder.Controls;
using SUSModder.Core.Configuration;
using SUSModder.Core.Models;
using SUSModder.ViewModels;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>
/// SUS-51: wspólny wiersz katalogu (CatalogRowSummary, x:DataType CatalogRowItem) wiąże ikonę i kropki statusu
/// tak samo dla ModItem (mody, DLL) i ModInstanceItem (zestawy); tytuł, podtytuł i plakietkę podaje lista.
/// </summary>
public sealed class CatalogRowHeadlessTests : HeadlessViewTestBase
{
    private static CatalogRowSummary Row(CatalogRowItem item)
    {
        var row = new CatalogRowSummary { DataContext = item, Title = "Tytuł", Subtitle = "Podtytuł", Badge = "Plakietka" };
        Host(row);
        return row;
    }

    // Kolejność kropek w panelu: zajęty, aktualizacja, zainstalowany, niezainstalowany.
    private static bool[] Dots(Control row) => All<Ellipse>(row).Select(e => e.IsVisible).ToArray();

    [AvaloniaFact]
    public void ModRowShowsTextsAndUpdateDot()
    {
        var row = Row(new ModItem { ModType = "full", InstallPath = @"C:\g\mod", HasUpdateAvailable = true });

        Assert.Equal(new[] { "Tytuł", "Podtytuł", "Plakietka" }, Texts(row).ToArray());
        Assert.Equal(new[] { false, true, false, false }, Dots(row));
    }

    // Stan ustawiony przed pokazaniem wiersza. Przejścia między stanami nie są tu sprawdzane: część z nich
    // (np. IsInstalling przy niezainstalowanym modzie) nie zgłasza wszystkich kropek - stan sprzed SUS-51, opisany w PR.
    [AvaloniaTheory]
    [InlineData(false, false, false, new[] { false, false, false, true })]
    [InlineData(false, true, false, new[] { true, false, false, false })]
    [InlineData(true, false, false, new[] { false, false, true, false })]
    [InlineData(true, false, true, new[] { false, true, false, false })]
    public void ModRowDots(bool installed, bool installing, bool update, bool[] expected)
    {
        var row = Row(new ModItem
        {
            ModType = "full", InstallPath = installed ? @"C:\g\mod" : null, IsInstalling = installing, HasUpdateAvailable = update
        });
        Assert.Equal(expected, Dots(row));
    }

    [AvaloniaTheory]
    [InlineData(false, false, false, new[] { false, false, true, false })]
    [InlineData(false, true, false, new[] { false, true, false, false })]
    [InlineData(true, true, false, new[] { true, false, false, false })]
    [InlineData(false, true, true, new[] { false, false, false, false })]
    public void PackRowDots(bool busy, bool update, bool paused, bool[] expected)
    {
        var pack = new ModInstanceItem(new ModInstance
        {
            InstanceId = "i1", DisplayName = "Zestaw", BaseModName = "Town of Us", FullModVersion = "1.0.0",
            Origin = paused ? ModInstanceOrigins.RepairInProgress : ModInstanceOrigins.SharedPack, AutoUpdateEnabled = true
        }, "pack.png", 1, false) { IsBusy = busy, HasUpdateAvailable = update };
        Assert.Equal(expected, Dots(Row(pack)));
    }

    [AvaloniaFact]
    public void BusyDotFollowsLiveChange()
    {
        var mod = new ModItem { ModType = "full", InstallPath = @"C:\g\mod" };
        var row = Row(mod);
        mod.IsInstalling = true;
        Assert.True(Dots(row)[0]);

        var pack = new ModInstanceItem(new ModInstance { InstanceId = "i1", Origin = ModInstanceOrigins.SharedPack }, null, 0, false);
        var packRow = Row(pack);
        pack.IsBusy = true;
        Assert.Equal(new[] { true, false, false, false }, Dots(packRow));
    }

    [AvaloniaFact]
    public void FavoriteStarShowsForFavoriteAndHidesWithoutId()
    {
        // Gwiazdka czyta $parent[ListBoxItem] (hover/focus wiersza), więc hostujemy ją w elemencie listy.
        var favorite = new CatalogRowFavoriteStar { DataContext = new ModItem { Id = 5, IsFavorite = true } };
        Host(new ListBoxItem { Content = favorite });
        var toggle = All<ToggleButton>(favorite).Single();
        Assert.True(toggle.IsVisible);
        Assert.True(toggle.IsChecked);

        var noId = new CatalogRowFavoriteStar { DataContext = new ModItem { Id = 0, IsFavorite = true } };
        Host(new ListBoxItem { Content = noId });
        Assert.False(All<ToggleButton>(noId).Single().IsVisible);
    }
}
