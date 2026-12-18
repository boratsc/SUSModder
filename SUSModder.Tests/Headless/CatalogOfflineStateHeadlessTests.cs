using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SUSModder.Core.Configuration;
using SUSModder.Models;
using SUSModder.ViewModels;

namespace SUSModder.Tests.Headless;

/// <summary>SUS-97: katalog bez modów przy niedostępnym API pokazuje stan braku połączenia zamiast pustej listy.</summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class CatalogOfflineStateHeadlessTests : MainWindowHeadlessTestBase
{
    private static ModConfiguration Vanilla => new() { Id = 100, ModName = "Among Us", ModType = "Vanilla" };

    private async Task<MainWindowViewModel> OpenAsync(params ModConfiguration[] catalog)
    {
        await Db.InitializeAsync();
        var vm = await CreateViewModelAsync(catalog);
        Dispatcher.UIThread.RunJobs();
        return vm;
    }

    [AvaloniaFact]
    public async Task OnlyVanilla_ApiOffline_ShowsOfflineState()
    {
        var vm = await OpenAsync(Vanilla);

        vm.ApiStatus = ApiConnectionStatus.Offline;
        Assert.True(vm.ShowCatalogOfflineState);

        vm.ApiStatus = ApiConnectionStatus.Online;
        Assert.False(vm.ShowCatalogOfflineState);
    }

    [AvaloniaFact]
    public async Task CachedCatalog_ApiOffline_NoOfflineState()
    {
        var vm = await OpenAsync(Vanilla, new ModConfiguration { Id = 1, ModName = "Alpha", ModType = "full" });

        vm.ApiStatus = ApiConnectionStatus.Offline;
        Assert.False(vm.ShowCatalogOfflineState);
    }

    [AvaloniaFact]
    public async Task OtherTab_ApiOffline_NoOfflineState()
    {
        var vm = await OpenAsync(Vanilla);
        vm.ApiStatus = ApiConnectionStatus.Offline;

        vm.ActiveBrowserTab = MainWindowViewModel.ModBrowserTab.DllAddons;
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.ShowCatalogOfflineState);
    }
}
