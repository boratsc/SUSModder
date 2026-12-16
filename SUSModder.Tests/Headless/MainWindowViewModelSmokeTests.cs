using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using FluentIcons.Avalonia;
using SUSModder.Core.Configuration;
using SUSModder.ViewModels;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>Testy dymne szwu SUS-70: prawdziwy MainWindowViewModel bez sieci, prawdziwej bazy użytkownika i okna głównego.</summary>
public sealed class MainWindowViewModelSmokeTests : MainWindowHeadlessTestBase
{
    private static ModConfiguration FullMod(int id, string name, string? installPath = null) =>
        new() { Id = id, ModName = name, ModType = "full", InstallPath = installPath };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(25);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(condition(), "Warunek nie został spełniony w limicie czasu.");
    }

    [AvaloniaFact]
    public async Task Constructor_LoadLibrary_Dispose_StayInsideSandbox()
    {
        var vm = await CreateViewModelAsync(FullMod(1, "TestMod"));

        Assert.Single(vm.Mods);
        Assert.StartsWith(Root, AppData);
        Assert.StartsWith(Root, ModsRoot);
        Assert.StartsWith(Root, Db.DatabasePath);
        Assert.Equal(AppData, SUSModder.Core.Services.UserSettingsService.GetAppDataFolder());

        vm.Dispose();
        // Zadania z konstruktora (preloader Discorda) mogą jeszcze dobiec: dajemy im chwilę przed asercją hosta.
        await Task.Delay(300);
        Assert.All(Http.Requests, uri => Assert.Equal(FakeHost, uri.Host));
    }

    [AvaloniaFact]
    public async Task BulkModeChip_ToggleCommand_SwitchesChipState()
    {
        var vm = await CreateViewModelAsync(FullMod(1, "TestMod"));
        var chip = new BulkModeChip { DataContext = vm };
        var window = Host(chip);

        var button = ButtonFor(chip, vm.ToggleBulkSelectionModeCommand);
        var icons = All<SymbolIcon>(chip).Where(i => i.Parent is Panel).Take(2).ToList();
        Assert.False(vm.IsBulkSelectionMode);
        Assert.False(button.Classes.Contains("active"));
        Assert.True(icons[0].IsVisible);
        Assert.False(icons[1].IsVisible);

        Press(button);
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm.IsBulkSelectionMode);
        Assert.True(button.Classes.Contains("active"));
        Assert.False(icons[0].IsVisible);
        Assert.True(icons[1].IsVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Uninstall_PathOutsideModsRoot_ShowsGuardDialogAndKeepsFiles()
    {
        // Sama lokalizacja poza ModsRoot nie jest blokowana (własne ścieżki instalacji są dozwolone);
        // straż odrzuca ją dopiero, gdy w ścieżce lub nad nią leży instalacja gry (plik exe gry).
        var outside = Path.Combine(Root, "outside", "game");
        Directory.CreateDirectory(outside);
        var marker = Path.Combine(outside, SUSModder.Core.GameIntegration.AmongUsPathDiscovery.GameExeName);
        File.WriteAllText(marker, "x");
        var vm = await CreateViewModelAsync(FullMod(1, "TestMod", outside));
        vm.SelectedMod = vm.Mods.Single();

        var run = vm.UninstallCommand.Execute().ToTask();
        await WaitUntilAsync(() => vm.IsInlineDialogVisible);
        Assert.StartsWith("ModOperations.UnsafeUninstallPath", vm.InlineDialogMessage);

        vm.ResolveInlineDialog(true);
        await WaitUntilAsync(() => run.IsCompleted);

        Assert.True(File.Exists(marker));
    }
}
