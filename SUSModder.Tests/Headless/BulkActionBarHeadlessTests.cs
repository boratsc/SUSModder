using System.Reflection;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SUSModder.Core.Configuration;
using SUSModder.ViewModels;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>
/// SUS-70 partia 5: BulkActionBar i BulkModeChip na prawdziwym MainWindowViewModel. Komend BulkInstall/Update/Uninstall
/// nigdy nie wykonujemy (uruchamiają prawdziwe instalacje): sprawdzamy tylko powiązanie, widoczność i CanExecute.
/// </summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class BulkActionBarHeadlessTests : MainWindowHeadlessTestBase
{
    private const string Fresh = "Fresh";
    private const string Installed = "Installed";
    private const string Outdated = "Outdated";

    private ModConfiguration Config(int id, string name, bool installed = false, string type = "full")
    {
        string? path = null;
        if (installed)
        {
            path = Path.Combine(ModsRoot, name);
            Directory.CreateDirectory(path);
        }
        return new ModConfiguration { Id = id, ModName = name, ModType = type, InstallPath = path };
    }

    private async Task<(MainWindowViewModel Vm, BulkActionBar Bar, Window Window)> OpenBarAsync(params ModConfiguration[] catalog)
    {
        if (catalog.Length == 0)
            catalog = new[] { Config(1, Fresh), Config(2, Installed, installed: true), Config(3, Outdated, installed: true) };
        var vm = await CreateViewModelAsync(catalog);
        if (vm.Mods.Any(m => m.Name == Outdated))
            vm.SyncModUpdateBadges(new[] { Outdated });
        var bar = new BulkActionBar { DataContext = vm };
        return (vm, bar, Host(bar));
    }

    private static ModItem Mod(MainWindowViewModel vm, string name) => vm.Mods.Single(m => m.Name == name);

    private static void Check(MainWindowViewModel vm, params string[] names)
    {
        foreach (var name in names)
            Mod(vm, name).IsCheckedForBulk = true;
        Dispatcher.UIThread.RunJobs();
    }

    private static void EnterBulkMode(MainWindowViewModel vm)
    {
        vm.ToggleBulkSelectionModeCommand.Execute().Subscribe();
        Dispatcher.UIThread.RunJobs();
    }

    private static Border Bar(BulkActionBar bar) => All<Border>(bar).Single(b => b.Classes.Contains("glass-bulk-bar"));

    private static string? Label(Button b) => b.Content?.ToString();

    [AvaloniaFact]
    public async Task Bar_AfterStart_IsHidden()
    {
        var (vm, bar, window) = await OpenBarAsync();

        Assert.False(vm.IsBulkSelectionMode);
        Assert.False(vm.IsBulkActionBarVisible);
        Assert.False(Bar(bar).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task ToggleCommand_EntersAndLeavesBulkMode_ShowsAndHidesBar()
    {
        var (vm, bar, window) = await OpenBarAsync();

        EnterBulkMode(vm);
        Assert.True(vm.IsBulkSelectionMode);
        Assert.True(Bar(bar).IsEffectivelyVisible);

        // Przycisk "Gotowe" w pasku jest tą samą komendą co chip: wyjście z trybu.
        Press(ButtonFor(bar, vm.ToggleBulkSelectionModeCommand));
        Dispatcher.UIThread.RunJobs();
        Assert.False(vm.IsBulkSelectionMode);
        Assert.False(Bar(bar).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task DoneButton_UsesDoneLabel()
    {
        var (vm, bar, window) = await OpenBarAsync();
        EnterBulkMode(vm);

        Assert.Equal("UI.Bulk.Done", Label(ButtonFor(bar, vm.ToggleBulkSelectionModeCommand)));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Bar_WhileQueueRunning_IsVisibleEvenOutsideSelectionMode()
    {
        var (vm, bar, window) = await OpenBarAsync();

        // Setter jest prywatny: kolejkę uruchamia dopiero prawdziwa instalacja zbiorcza, której nie wykonujemy.
        typeof(MainWindowViewModel).GetProperty(nameof(MainWindowViewModel.IsBulkQueueRunning))!
            .GetSetMethod(nonPublic: true)!.Invoke(vm, new object[] { true });
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.IsBulkSelectionMode);
        Assert.True(vm.IsBulkActionBarVisible);
        Assert.True(Bar(bar).IsEffectivelyVisible);
        // Bez trybu zaznaczania nie ma przycisków akcji, jest tylko status kolejki.
        Assert.All(All<Button>(bar), b => Assert.False(b.IsEffectivelyVisible));
        window.Close();
    }

    [AvaloniaFact]
    public async Task QueueStatusText_HiddenWhenQueueIdle()
    {
        var (vm, bar, window) = await OpenBarAsync();
        EnterBulkMode(vm);

        var status = All<TextBlock>(bar).Single(t => Equals(t.Text, vm.BulkQueueStatusText));
        Assert.False(vm.IsBulkQueueRunning);
        Assert.False(status.IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task SelectedCountText_FollowsCheckedMods()
    {
        var (vm, bar, window) = await OpenBarAsync();
        EnterBulkMode(vm);
        Assert.Contains("UI.Bulk.SelectedCount|0", Texts(bar));

        Check(vm, Fresh, Installed);

        Assert.Equal(2, vm.BulkSelectedCount);
        Assert.Contains("UI.Bulk.SelectedCount|2", Texts(bar));
        window.Close();
    }

    [AvaloniaFact]
    public async Task NoSelection_HidesAllActionButtons()
    {
        var (vm, bar, window) = await OpenBarAsync();
        EnterBulkMode(vm);

        Assert.False(ButtonFor(bar, vm.BulkInstallSelectedCommand).IsEffectivelyVisible);
        Assert.False(ButtonFor(bar, vm.BulkUpdateSelectedCommand).IsEffectivelyVisible);
        Assert.False(ButtonFor(bar, vm.BulkUninstallSelectedCommand).IsEffectivelyVisible);
        Assert.False(ButtonFor(bar, vm.BulkOpenSelectedDllInspectorCommand).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task NotInstalledSelection_ShowsOnlyInstall()
    {
        var (vm, bar, window) = await OpenBarAsync();
        EnterBulkMode(vm);
        Check(vm, Fresh);

        var install = ButtonFor(bar, vm.BulkInstallSelectedCommand);
        Assert.True(install.IsEffectivelyVisible);
        Assert.Equal("UI.Bulk.InstallSelected|1", Label(install));
        Assert.True(install.IsEnabled);
        Assert.False(ButtonFor(bar, vm.BulkUpdateSelectedCommand).IsEffectivelyVisible);
        Assert.False(ButtonFor(bar, vm.BulkUninstallSelectedCommand).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task InstalledSelection_ShowsOnlyUninstall()
    {
        var (vm, bar, window) = await OpenBarAsync();
        EnterBulkMode(vm);
        Check(vm, Installed);

        var uninstall = ButtonFor(bar, vm.BulkUninstallSelectedCommand);
        Assert.True(uninstall.IsEffectivelyVisible);
        Assert.Equal("UI.Bulk.UninstallSelected|1", Label(uninstall));
        Assert.True(uninstall.IsEnabled);
        Assert.False(ButtonFor(bar, vm.BulkInstallSelectedCommand).IsEffectivelyVisible);
        Assert.False(ButtonFor(bar, vm.BulkUpdateSelectedCommand).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task OutdatedSelection_ShowsUpdateAndUninstall()
    {
        var (vm, bar, window) = await OpenBarAsync();
        EnterBulkMode(vm);
        Check(vm, Outdated);

        var update = ButtonFor(bar, vm.BulkUpdateSelectedCommand);
        Assert.True(update.IsEffectivelyVisible);
        Assert.Equal("UI.Bulk.UpdateSelected|1", Label(update));
        Assert.True(update.IsEnabled);
        Assert.True(ButtonFor(bar, vm.BulkUninstallSelectedCommand).IsEffectivelyVisible);
        Assert.False(ButtonFor(bar, vm.BulkInstallSelectedCommand).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task MixedSelection_CountsEachActionSeparately()
    {
        var (vm, bar, window) = await OpenBarAsync();
        EnterBulkMode(vm);
        Check(vm, Fresh, Installed, Outdated);

        Assert.Equal("UI.Bulk.InstallSelected|1", Label(ButtonFor(bar, vm.BulkInstallSelectedCommand)));
        Assert.Equal("UI.Bulk.UpdateSelected|1", Label(ButtonFor(bar, vm.BulkUpdateSelectedCommand)));
        // Odinstalowanie liczy tylko zainstalowane (2 z 3 zaznaczonych).
        Assert.Equal("UI.Bulk.UninstallSelected|2", Label(ButtonFor(bar, vm.BulkUninstallSelectedCommand)));
        Assert.Contains("UI.Bulk.SelectedCount|3", Texts(bar));
        window.Close();
    }

    [AvaloniaFact]
    public async Task InstalledBetaWithUpdateBadge_IsNotOfferedForUpdate()
    {
        var (vm, bar, window) = await OpenBarAsync();
        EnterBulkMode(vm);
        Mod(vm, Outdated).IsInstalledBeta = true;
        Check(vm, Outdated);

        Assert.Equal(0, vm.BulkUpdateEligibleCount);
        Assert.False(ButtonFor(bar, vm.BulkUpdateSelectedCommand).IsEffectivelyVisible);
        Assert.True(ButtonFor(bar, vm.BulkUninstallSelectedCommand).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task UncheckingMod_UpdatesCountAndHidesButtons()
    {
        var (vm, bar, window) = await OpenBarAsync();
        EnterBulkMode(vm);
        Check(vm, Fresh);
        Assert.True(ButtonFor(bar, vm.BulkInstallSelectedCommand).IsEffectivelyVisible);

        Mod(vm, Fresh).IsCheckedForBulk = false;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(0, vm.BulkSelectedCount);
        Assert.False(ButtonFor(bar, vm.BulkInstallSelectedCommand).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task LeavingBulkMode_ClearsSelection()
    {
        var (vm, bar, window) = await OpenBarAsync();
        EnterBulkMode(vm);
        Check(vm, Fresh, Installed);

        Press(ButtonFor(bar, vm.ToggleBulkSelectionModeCommand));
        Dispatcher.UIThread.RunJobs();

        Assert.All(vm.Mods, m => Assert.False(m.IsCheckedForBulk));
        Assert.Equal(0, vm.BulkSelectedCount);
        EnterBulkMode(vm);
        Assert.Contains("UI.Bulk.SelectedCount|0", Texts(bar));
        window.Close();
    }

    [AvaloniaFact]
    public async Task ToggleBulkModCheckCommand_OutsideBulkMode_DoesNothing()
    {
        var (vm, _, window) = await OpenBarAsync();

        vm.ToggleBulkModCheckCommand.Execute(Mod(vm, Fresh)).Subscribe();
        Dispatcher.UIThread.RunJobs();

        Assert.False(Mod(vm, Fresh).IsCheckedForBulk);
        window.Close();
    }

    [AvaloniaFact]
    public async Task ToggleBulkModCheckCommand_InBulkMode_TogglesAndRefreshesBar()
    {
        var (vm, bar, window) = await OpenBarAsync();
        EnterBulkMode(vm);

        vm.ToggleBulkModCheckCommand.Execute(Mod(vm, Fresh)).Subscribe();
        Dispatcher.UIThread.RunJobs();
        Assert.True(Mod(vm, Fresh).IsCheckedForBulk);
        Assert.Contains("UI.Bulk.SelectedCount|1", Texts(bar));

        vm.ToggleBulkModCheckCommand.Execute(Mod(vm, Fresh)).Subscribe();
        Dispatcher.UIThread.RunJobs();
        Assert.False(Mod(vm, Fresh).IsCheckedForBulk);
        window.Close();
    }

    [AvaloniaFact]
    public async Task VanillaMod_CannotBeSelectedForBulk()
    {
        var vanilla = new ModConfiguration { Id = 0, ModName = "AmongUs", ModType = "Vanilla", InstallPath = ModsRoot };
        var (vm, _, window) = await OpenBarAsync(vanilla, Config(1, Fresh));
        EnterBulkMode(vm);
        var vanillaItem = vm.Mods.Single(m => m.IsVanilla);

        vm.ToggleBulkModCheckCommand.Execute(vanillaItem).Subscribe();
        Dispatcher.UIThread.RunJobs();
        Assert.False(vanillaItem.IsCheckedForBulk);

        // Nawet wymuszony znacznik nie wlicza się do zaznaczenia: liczy się tylko IsBulkEligible.
        vanillaItem.IsCheckedForBulk = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, vm.BulkSelectedCount);
        window.Close();
    }

    [AvaloniaFact]
    public async Task ActionButtons_AreBoundToDistinctCommands()
    {
        var (vm, bar, window) = await OpenBarAsync();

        var buttons = All<Button>(bar).Select(b => b.Command).ToArray();
        Assert.Equal(5, buttons.Length);
        Assert.Contains(vm.ToggleBulkSelectionModeCommand, buttons);
        Assert.Contains(vm.BulkInstallSelectedCommand, buttons);
        Assert.Contains(vm.BulkUpdateSelectedCommand, buttons);
        Assert.Contains(vm.BulkUninstallSelectedCommand, buttons);
        Assert.Contains(vm.BulkOpenSelectedDllInspectorCommand, buttons);
        window.Close();
    }

    [AvaloniaFact]
    public async Task BulkCommands_CanExecuteWhileIdle()
    {
        var (vm, _, window) = await OpenBarAsync();

        // Komendy nie mają własnego canExecute: o dostępności decyduje wyłącznie widoczność przycisku.
        Assert.True(((System.Windows.Input.ICommand)vm.BulkInstallSelectedCommand).CanExecute(null));
        Assert.True(((System.Windows.Input.ICommand)vm.BulkUpdateSelectedCommand).CanExecute(null));
        Assert.True(((System.Windows.Input.ICommand)vm.BulkUninstallSelectedCommand).CanExecute(null));
        window.Close();
    }

    [AvaloniaFact]
    public async Task MyPacksTab_UsesPackLabelsAndHidesInstall()
    {
        var (vm, bar, window) = await OpenBarAsync();
        EnterBulkMode(vm);
        Check(vm, Fresh);

        // Zmiana zakładki kończy tryb zaznaczania i czyści zaznaczenie.
        vm.ActiveBrowserTab = MainWindowViewModel.ModBrowserTab.MyPacks;
        Dispatcher.UIThread.RunJobs();
        Assert.False(vm.IsBulkSelectionMode);
        Assert.All(vm.Mods, m => Assert.False(m.IsCheckedForBulk));

        EnterBulkMode(vm);
        Assert.Contains("UI.Bulk.Packs.SelectedCount|0", Texts(bar));
        Assert.False(ButtonFor(bar, vm.BulkInstallSelectedCommand).IsEffectivelyVisible);
        Assert.Equal("UI.Bulk.Packs.UpdateSelected|0", Label(ButtonFor(bar, vm.BulkUpdateSelectedCommand)));
        Assert.Equal("UI.Bulk.Packs.DeleteSelected|0", Label(ButtonFor(bar, vm.BulkUninstallSelectedCommand)));
        window.Close();
    }

    // --- BulkModeChip ---

    private async Task<(MainWindowViewModel Vm, BulkModeChip Chip, Window Window)> OpenChipAsync()
    {
        var vm = await CreateViewModelAsync(Config(1, Fresh), Config(2, Installed, installed: true));
        var chip = new BulkModeChip { DataContext = vm };
        return (vm, chip, Host(chip));
    }

    private static Border Badge(BulkModeChip chip) => All<Border>(chip).Single(b => b.Classes.Contains("bulk-mode-chip-badge"));

    [AvaloniaFact]
    public async Task Chip_ToggleButton_IsBoundToToggleCommandAndLabelled()
    {
        var (vm, chip, window) = await OpenChipAsync();

        var button = ButtonFor(chip, vm.ToggleBulkSelectionModeCommand);
        Assert.True(button.Classes.Contains("bulk-mode-chip"));
        Assert.Equal("UI.Bulk.SelectMode", Avalonia.Automation.AutomationProperties.GetName(button));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Chip_BadgeVisibleEvenOutsideBulkMode()
    {
        var (vm, chip, window) = await OpenChipAsync();

        // BUG? Odznaka powinna być ukryta poza trybem zaznaczania, ale MultiBinding BoolConverters.And dostaje int
        // (BulkSelectedCount) zamiast bool i odznaka jest widoczna zawsze (tu z zerem).
        Assert.False(vm.IsBulkSelectionMode);
        Assert.True(Badge(chip).IsEffectivelyVisible);
        Assert.Equal("0", All<TextBlock>(Badge(chip)).Single().Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Chip_InBulkModeWithoutSelection_BadgeShowsZero()
    {
        var (vm, chip, window) = await OpenChipAsync();
        EnterBulkMode(vm);

        Assert.True(ButtonFor(chip, vm.ToggleBulkSelectionModeCommand).Classes.Contains("active"));
        // BUG? Zero zaznaczonych, a odznaka jest widoczna (ten sam powód co wyżej).
        Assert.True(Badge(chip).IsEffectivelyVisible);
        Assert.Equal("0", All<TextBlock>(Badge(chip)).Single().Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Chip_BadgeShowsSelectedCount()
    {
        var (vm, chip, window) = await OpenChipAsync();
        EnterBulkMode(vm);

        Mod(vm, Fresh).IsCheckedForBulk = true;
        Mod(vm, Installed).IsCheckedForBulk = true;
        Dispatcher.UIThread.RunJobs();

        Assert.True(Badge(chip).IsEffectivelyVisible);
        Assert.Equal("2", All<TextBlock>(Badge(chip)).Single().Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Chip_LeavingBulkMode_ResetsActiveStateAndCount()
    {
        var (vm, chip, window) = await OpenChipAsync();
        EnterBulkMode(vm);
        Mod(vm, Fresh).IsCheckedForBulk = true;
        Dispatcher.UIThread.RunJobs();

        Press(ButtonFor(chip, vm.ToggleBulkSelectionModeCommand));
        Dispatcher.UIThread.RunJobs();

        var button = ButtonFor(chip, vm.ToggleBulkSelectionModeCommand);
        Assert.False(vm.IsBulkSelectionMode);
        Assert.False(button.Classes.Contains("active"));
        // BUG? Odznaka zostaje widoczna po wyjściu z trybu (z zerem), por. Chip_BadgeVisibleEvenOutsideBulkMode.
        Assert.True(Badge(chip).IsEffectivelyVisible);
        Assert.Equal("0", All<TextBlock>(Badge(chip)).Single().Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Bar_AndChip_ShareOneModeState()
    {
        var vm = await CreateViewModelAsync(Config(1, Fresh));
        var bar = new BulkActionBar { DataContext = vm };
        var chip = new BulkModeChip { DataContext = vm };
        var window = Host(new StackPanel { Children = { chip, bar } });

        Press(ButtonFor(chip, vm.ToggleBulkSelectionModeCommand));
        Dispatcher.UIThread.RunJobs();

        Assert.True(Bar(bar).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task NoRequestsLeaveFakeHost()
    {
        var (vm, _, window) = await OpenBarAsync();
        EnterBulkMode(vm);
        Check(vm, Fresh, Outdated);

        // Zadania z konstruktora VM mogą jeszcze dobiec: dajemy im chwilę przed asercją hosta.
        await Task.Delay(300);
        Assert.All(Http.Requests, uri => Assert.Equal(FakeHost, uri.Host));
        window.Close();
    }
}
