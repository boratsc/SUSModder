using System.Collections.ObjectModel;
using System.Reactive.Linq;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.ViewModels;

namespace SUSModder.Tests.Headless;

/// <summary>
/// SUS-70 partia 6: filtrowanie, ulubione, sortowanie i zakładki przeglądarki na prawdziwym MainWindowViewModel.
/// Przeglądarka nie ma osobnego widoku (lista i pasek filtrów są wprost w MainWindow, którego nie da się tu
/// zbudować bez całej aplikacji), więc testujemy efekt na kolekcjach Mods / DllMods / PackInstances i flagach,
/// z których korzysta widok. Samo dopasowanie tekstu pokrywa CatalogSearchMatchTests.
/// </summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class BrowserFilterFavoritesHeadlessTests : MainWindowHeadlessTestBase
{
    private const string Game = "Among Us";
    private const string Alpha = "Alpha";
    private const string Bravo = "Bravo";
    private const string Charlie = "Charlie";

    // Popularność: Charlie > Alpha, Bravo zainstalowany (grupa przed niezainstalowanymi).
    private ModConfiguration[] Catalog() => new[]
    {
        new ModConfiguration { Id = 100, ModName = Game, ModType = "Vanilla" },
        new ModConfiguration { Id = 1, ModName = Alpha, ModType = "full", Description = "stealth roles", Popularity30d = 10 },
        new ModConfiguration { Id = 2, ModName = Bravo, ModType = "full", Popularity30d = 50, InstallPath = Installed(Bravo) },
        new ModConfiguration { Id = 3, ModName = Charlie, ModType = "full", Popularity30d = 30 },
    };

    private string Installed(string name)
    {
        var path = Path.Combine(ModsRoot, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private FavoriteModsRepository Favorites => Services.GetRequiredService<FavoriteModsRepository>();

    private static string[] Names(IEnumerable<ModItem> mods) => mods.Select(m => m.Name).ToArray();

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        for (var i = 0; i < 400 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(condition(), $"Warunek nie został spełniony w limicie czasu: {what}.");
    }

    private static void Run(System.Windows.Input.ICommand command, object? parameter = null)
    {
        Assert.True(command.CanExecute(parameter));
        command.Execute(parameter);
        Dispatcher.UIThread.RunJobs();
    }

    private async Task<MainWindowViewModel> OpenAsync(params int[] favoriteIds)
    {
        // Baza musi istnieć przed utworzeniem VM, żeby ulubione były widoczne już przy pierwszym wczytaniu listy.
        await Db.InitializeAsync();
        foreach (var id in favoriteIds)
            Assert.True(Favorites.SetFavorite(id, true).Success);
        return await CreateViewModelAsync(Catalog());
    }

    [AvaloniaFact]
    public async Task Default_ListsVanillaThenInstalledThenByPopularity()
    {
        var vm = await OpenAsync();

        Assert.True(vm.IsCatalogTab);
        Assert.Equal(new[] { Game, Bravo, Charlie, Alpha }, Names(vm.Mods));
        Assert.False(vm.BrowserFavoritesOnly);
        Assert.False(vm.ShowBrowserNoResults);
        Assert.True(vm.IsBrowserGridVisible);
    }

    [AvaloniaFact]
    public async Task NotInstalledSeparator_SitsOnFirstNotInstalledRow()
    {
        var vm = await OpenAsync();

        Assert.Equal(new[] { false, false, true, false }, vm.Mods.Select(m => m.ShowNotInstalledSeparator).ToArray());

        vm.BrowserSearchText = Alpha;
        Dispatcher.UIThread.RunJobs();
        // Po filtrze zostają same niezainstalowane: nie ma grupy nad nimi, więc nagłówka nie ma.
        Assert.Equal(new[] { Alpha }, Names(vm.Mods));
        Assert.False(vm.Mods.Single().ShowNotInstalledSeparator);
    }

    [AvaloniaFact]
    public async Task Search_NarrowsListAndKeepsOrder()
    {
        var vm = await OpenAsync();

        vm.BrowserSearchText = "a";
        Dispatcher.UIThread.RunJobs();

        // "a" jest w Among Us, Alpha, Bravo i Charlie; porządek grup nie zależy od filtra.
        Assert.Equal(new[] { Game, Bravo, Charlie, Alpha }, Names(vm.Mods));

        vm.BrowserSearchText = "stealth";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { Alpha }, Names(vm.Mods));
        Assert.False(vm.ShowBrowserNoResults);
    }

    [AvaloniaFact]
    public async Task Search_NoMatch_ShowsNoResultsAndHidesGrid()
    {
        var vm = await OpenAsync();

        vm.BrowserSearchText = "zzz";
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(vm.Mods);
        Assert.True(vm.ShowBrowserNoResults);
        Assert.False(vm.IsBrowserGridVisible);
    }

    [AvaloniaFact]
    public async Task Search_WhitespaceOnly_IsIgnored()
    {
        var vm = await OpenAsync();

        vm.BrowserSearchText = "   ";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(4, vm.Mods.Count);
        Assert.False(vm.ShowBrowserNoResults);
    }

    [AvaloniaFact]
    public async Task ClearFiltersCommand_RestoresFullListAndResetsFlags()
    {
        var vm = await OpenAsync(1);
        vm.BrowserSearchText = "zzz";
        vm.BrowserFavoritesOnly = true;
        Assert.True(vm.ShowBrowserNoResults);

        Run(vm.ClearBrowserFiltersCommand);

        Assert.Equal(string.Empty, vm.BrowserSearchText);
        Assert.False(vm.BrowserFavoritesOnly);
        Assert.Equal(new[] { Game, Bravo, Charlie, Alpha }, Names(vm.Mods));
        Assert.False(vm.ShowBrowserNoResults);
    }

    [AvaloniaFact]
    public async Task Search_ClearsSelectionOfFilteredOutMod()
    {
        var vm = await OpenAsync();
        vm.SelectedMod = vm.Mods.Single(m => m.Name == Alpha);

        vm.BrowserSearchText = Bravo;
        Dispatcher.UIThread.RunJobs();

        Assert.Null(vm.SelectedMod);
    }

    [AvaloniaFact]
    public async Task Search_KeepsSelectionOfModThatStaysOnList()
    {
        var vm = await OpenAsync();
        var bravo = vm.Mods.Single(m => m.Name == Bravo);
        vm.SelectedMod = bravo;

        vm.BrowserSearchText = Bravo;
        Dispatcher.UIThread.RunJobs();

        Assert.Same(bravo, vm.SelectedMod);
    }

    [AvaloniaFact]
    public async Task Favorites_SavedInRepositoryAreAppliedOnLoad()
    {
        var vm = await OpenAsync(1, 3);

        Assert.Equal(new[] { Charlie, Alpha }, Names(vm.Mods.Where(m => m.IsFavorite)));
        Assert.False(vm.Mods.Single(m => m.Name == Bravo).IsFavorite);
    }

    [AvaloniaFact]
    public async Task FavoritesOnly_ShowsOnlyFavoritesInSameOrder()
    {
        var vm = await OpenAsync(1, 3);

        vm.BrowserFavoritesOnly = true;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(new[] { Charlie, Alpha }, Names(vm.Mods));
        Assert.False(vm.ShowBrowserNoResults);
    }

    [AvaloniaFact]
    public async Task FavoritesOnly_WithoutFavorites_ShowsNoResults()
    {
        var vm = await OpenAsync();

        vm.BrowserFavoritesOnly = true;
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(vm.Mods);
        Assert.True(vm.ShowBrowserNoResults);
        Assert.False(vm.IsBrowserGridVisible);
    }

    [AvaloniaFact]
    public async Task FavoritesFilterCommand_TogglesFlag()
    {
        var vm = await OpenAsync(2);

        Run(vm.ToggleFavoritesFilterCommand);
        Assert.True(vm.BrowserFavoritesOnly);
        Assert.Equal(new[] { Bravo }, Names(vm.Mods));

        Run(vm.ToggleFavoritesFilterCommand);
        Assert.False(vm.BrowserFavoritesOnly);
        Assert.Equal(4, vm.Mods.Count);
    }

    [AvaloniaFact]
    public async Task FavoritesAndSearch_AreCombinedWithAnd()
    {
        var vm = await OpenAsync(1, 3);
        vm.BrowserFavoritesOnly = true;

        vm.BrowserSearchText = "char";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { Charlie }, Names(vm.Mods));

        // Bravo pasuje do tekstu, ale nie jest ulubiony.
        vm.BrowserSearchText = Bravo;
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(vm.Mods);
        Assert.True(vm.ShowBrowserNoResults);
    }

    [AvaloniaFact]
    public async Task ToggleFavorite_PersistsInRepositoryAndUpdatesFilteredList()
    {
        var vm = await OpenAsync();
        var charlie = vm.Mods.Single(m => m.Name == Charlie);

        Run(vm.ToggleFavoriteCommand, charlie);

        Assert.True(charlie.IsFavorite);
        Assert.Contains(3, Favorites.GetSnapshot().ModIds);

        vm.BrowserFavoritesOnly = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { Charlie }, Names(vm.Mods));
    }

    [AvaloniaFact]
    public async Task ToggleFavorite_Off_RemovesModFromFavoritesOnlyList()
    {
        var vm = await OpenAsync(1, 3);
        vm.BrowserFavoritesOnly = true;
        var charlie = vm.Mods.Single(m => m.Name == Charlie);

        Run(vm.ToggleFavoriteCommand, charlie);

        Assert.False(charlie.IsFavorite);
        Assert.DoesNotContain(3, Favorites.GetSnapshot().ModIds);
        Assert.Equal(new[] { Alpha }, Names(vm.Mods));
    }

    [AvaloniaFact]
    public async Task ToggleFavorite_ItemWithoutId_DoesNothing()
    {
        var vm = await OpenAsync(1);
        var detached = new ModItem { Id = 0, Name = "Bez id", ModType = "full" };

        Run(vm.ToggleFavoriteCommand, detached);

        Assert.False(detached.IsFavorite);
        Assert.Equal(new[] { 1 }, Favorites.GetSnapshot().ModIds.ToArray());
    }

    [AvaloniaFact]
    public async Task SortByNameAscending_KeepsGroupsAndOrdersWithinThem()
    {
        var vm = await OpenAsync();

        Run(vm.SelectModSortOptionCommand, vm.ModSortOptions.Single(o => o.Option == ModSortOption.NameAsc));

        Assert.Equal(new[] { Game, Bravo, Alpha, Charlie }, Names(vm.Mods));
        Assert.Equal(ModSortOption.NameAsc, vm.SelectedModSortOption!.Option);
    }

    [AvaloniaFact]
    public async Task SortByNameDescending_ReversesNotInstalledGroup()
    {
        var vm = await OpenAsync();

        Run(vm.SelectModSortOptionCommand, vm.ModSortOptions.Single(o => o.Option == ModSortOption.NameDesc));

        Assert.Equal(new[] { Game, Bravo, Charlie, Alpha }, Names(vm.Mods));
    }

    [AvaloniaFact]
    public async Task SortByPopularityAscending_ReversesNotInstalledGroup()
    {
        var vm = await OpenAsync();

        Run(vm.SelectModSortOptionCommand, vm.ModSortOptions.Single(o => o.Option == ModSortOption.PopularityAsc));

        Assert.Equal(new[] { Game, Bravo, Alpha, Charlie }, Names(vm.Mods));
    }

    [AvaloniaFact]
    public async Task Sort_KeepsSelectionAndActiveFilter()
    {
        var vm = await OpenAsync(1, 3);
        vm.BrowserFavoritesOnly = true;
        var alpha = vm.Mods.Single(m => m.Name == Alpha);
        vm.SelectedMod = alpha;

        Run(vm.SelectModSortOptionCommand, vm.ModSortOptions.Single(o => o.Option == ModSortOption.NameAsc));

        Assert.Equal(new[] { Alpha, Charlie }, Names(vm.Mods));
        Assert.Same(alpha, vm.SelectedMod);
    }

    [AvaloniaFact]
    public async Task SortOption_IsMarkedSelectedInMenuItems()
    {
        var vm = await OpenAsync();

        Run(vm.SelectModSortOptionCommand, vm.ModSortOptions.Single(o => o.Option == ModSortOption.NameDesc));

        Assert.Equal(new[] { ModSortOption.NameDesc }, vm.ModSortOptions.Where(o => o.IsSelected).Select(o => o.Option).ToArray());
    }

    [AvaloniaFact]
    public async Task SwitchingToMyPacks_ClearsCatalogSelectionAndFilterButRestoresThemBack()
    {
        var vm = await OpenAsync(1);
        vm.BrowserSearchText = "alp";
        vm.BrowserFavoritesOnly = true;
        var alpha = vm.Mods.Single();
        vm.SelectedMod = alpha;

        Run(vm.SelectBrowserTabCommand, MainWindowViewModel.ModBrowserTab.MyPacks);

        Assert.True(vm.IsMyPacksTab);
        Assert.False(vm.IsCatalogTab);
        Assert.Null(vm.SelectedMod);
        // Każda zakładka ma własny filtr.
        Assert.Equal(string.Empty, vm.BrowserSearchText);
        Assert.False(vm.BrowserFavoritesOnly);

        Run(vm.SelectBrowserTabCommand, MainWindowViewModel.ModBrowserTab.Catalog);

        Assert.True(vm.IsCatalogTab);
        Assert.Equal("alp", vm.BrowserSearchText);
        Assert.True(vm.BrowserFavoritesOnly);
        Assert.Equal(new[] { Alpha }, Names(vm.Mods));
        await Task.Delay(200);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task SelectingActiveTabAgain_KeepsFilterAndList()
    {
        var vm = await OpenAsync();
        vm.BrowserSearchText = Alpha;

        Run(vm.SelectBrowserTabCommand, MainWindowViewModel.ModBrowserTab.Catalog);

        Assert.Equal(Alpha, vm.BrowserSearchText);
        Assert.Equal(new[] { Alpha }, Names(vm.Mods));
    }

    [AvaloniaFact]
    public async Task MyPacksTab_ListsPacksFromRepositoryAndFiltersThem()
    {
        var vm = await OpenAsync();
        var repo = Services.GetRequiredService<IModInstanceRepository>();
        repo.AddInstance(new ModInstance
        {
            InstanceId = "p1", DisplayName = "Zestaw Ala", BaseModName = Alpha, Origin = ModInstanceOrigins.Manual,
            InstallPath = Installed("p1"), UpdatedAt = "2026-12-02T10:00:00Z"
        });
        repo.AddInstance(new ModInstance
        {
            InstanceId = "p2", DisplayName = "Zestaw Basia", BaseModName = Bravo, Origin = ModInstanceOrigins.Manual,
            InstallPath = Installed("p2"), UpdatedAt = "2026-12-01T10:00:00Z"
        });

        Run(vm.SelectBrowserTabCommand, MainWindowViewModel.ModBrowserTab.MyPacks);
        await WaitUntilAsync(() => vm.PackInstances.Count == 2, "lista zestawów");

        Assert.Equal(new[] { "Zestaw Ala", "Zestaw Basia" }, vm.PackInstances.Select(p => p.DisplayName).ToArray());
        Assert.False(vm.ShowPackInstancesEmptyState);

        vm.BrowserSearchText = "basia";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { "Zestaw Basia" }, vm.PackInstances.Select(p => p.DisplayName).ToArray());

        vm.BrowserSearchText = "zzz";
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(vm.PackInstances);
        Assert.True(vm.ShowBrowserNoResults);
        Assert.False(vm.ShowPackInstancesEmptyState);
        await Task.Delay(200);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task MyPacksTab_WithoutPacks_ShowsEmptyStateNotNoResults()
    {
        var vm = await OpenAsync();

        Run(vm.SelectBrowserTabCommand, MainWindowViewModel.ModBrowserTab.MyPacks);
        await WaitUntilAsync(() => vm.ShowPackInstancesEmptyState, "pusty stan zestawów");

        Assert.False(vm.ShowBrowserNoResults);
        await Task.Delay(200);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task DllTab_ListsDllModsFromCatalogAndFiltersThem()
    {
        await Db.InitializeAsync();
        Assert.True(Favorites.SetFavorite(21, true).Success);
        var catalog = Catalog().Concat(new[]
        {
            new ModConfiguration { Id = 20, ModName = "Dll Jeden", ModType = "dll", ModVersion = "1.0.0" },
            new ModConfiguration { Id = 21, ModName = "Dll Dwa", ModType = "dll", ModVersion = "2.0.0" },
        }).ToArray();
        var vm = await CreateViewModelAsync(catalog);

        Run(vm.SelectBrowserTabCommand, MainWindowViewModel.ModBrowserTab.DllAddons);
        await WaitUntilAsync(() => vm.DllMods.Count == 2, "lista DLL");

        Assert.True(vm.IsDllAddonsTab);
        Assert.Equal(new[] { "Dll Dwa", "Dll Jeden" }, Names(vm.DllMods).OrderBy(n => n).ToArray());

        vm.BrowserSearchText = "jeden";
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { "Dll Jeden" }, Names(vm.DllMods));

        vm.BrowserSearchText = string.Empty;
        vm.BrowserFavoritesOnly = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(new[] { "Dll Dwa" }, Names(vm.DllMods));

        vm.BrowserSearchText = "jeden";
        Dispatcher.UIThread.RunJobs();
        Assert.Empty(vm.DllMods);
        Assert.True(vm.ShowBrowserNoResults);
        Assert.False(vm.ShowDllAddonsEmptyState);
        await Task.Delay(200);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task NoRequestsLeaveFakeHost()
    {
        var vm = await OpenAsync(1);
        vm.BrowserSearchText = Alpha;
        vm.BrowserFavoritesOnly = true;
        Run(vm.SelectBrowserTabCommand, MainWindowViewModel.ModBrowserTab.MyPacks);
        Run(vm.SelectBrowserTabCommand, MainWindowViewModel.ModBrowserTab.Catalog);

        await Task.Delay(300);
        Assert.All(Http.Requests, uri => Assert.Equal(FakeHost, uri.Host));
    }
}
