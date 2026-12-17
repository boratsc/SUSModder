using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SUSModder.Core.Configuration;
using SUSModder.ViewModels;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>
/// SUS-70 partia 6: szuflada ModDetailDrawer na prawdziwym MainWindowViewModel. Komend instalacji, aktualizacji,
/// uruchomienia i odinstalowania nigdy nie wykonujemy (robią prawdziwe operacje): sprawdzamy tożsamość komendy,
/// widoczność i stan włączenia przycisku. Wykonujemy tylko zamknięcie szuflady (zmienia wyłącznie zaznaczenie).
/// </summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class ModDetailDrawerHeadlessTests : MainWindowHeadlessTestBase
{
    private const string Fresh = "Fresh";
    private const string Installed = "Installed";
    private const string Outdated = "Outdated";
    private const string Game = "Among Us";

    private ModConfiguration Config(int id, string name, bool installed = false, string type = "full",
        string description = "", string version = "")
    {
        string? path = null;
        if (installed)
        {
            path = Path.Combine(ModsRoot, name);
            Directory.CreateDirectory(path);
        }
        return new ModConfiguration
        {
            Id = id, ModName = name, ModType = type, InstallPath = path, Description = description, ModVersion = version
        };
    }

    private async Task<(MainWindowViewModel Vm, ModDetailDrawer Drawer, Window Window)> OpenAsync(params ModConfiguration[] catalog)
    {
        if (catalog.Length == 0)
            catalog = new[]
            {
                Config(1, Fresh, description: "Opis świeżego", version: "1.2.3"),
                Config(2, Installed, installed: true),
                Config(3, Outdated, installed: true),
                Config(4, Game, type: "Vanilla"),
            };
        var vm = await CreateViewModelAsync(catalog);
        if (vm.Mods.Any(m => m.Name == Outdated))
            vm.SyncModUpdateBadges(new[] { Outdated });
        var drawer = new ModDetailDrawer { DataContext = vm };
        return (vm, drawer, Host(drawer));
    }

    private static ModItem Mod(MainWindowViewModel vm, string name) => vm.Mods.Single(m => m.Name == name);

    /// <summary>Zaznacza mod i czeka na opóźniony fade-in (Task.Delay 50/225 ms + Post na dispatcher).</summary>
    private static async Task SelectAsync(MainWindowViewModel vm, string name)
    {
        vm.IsModContentVisible = false;
        vm.SelectedMod = Mod(vm, name);
        for (var i = 0; i < 200 && !vm.IsModContentVisible; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.IsModContentVisible, "Treść szuflady nie pojawiła się w limicie czasu.");
    }

    private static Panel ContentPanel(ModDetailDrawer d) => All<Panel>(d).Single(p => p.Classes.Contains("fade-in-panel"));

    private static IEnumerable<Button> Buttons(ModDetailDrawer d, System.Windows.Input.ICommand c) =>
        All<Button>(d).Where(b => ReferenceEquals(b.Command, c));

    private static SplitButton InstallSplit(ModDetailDrawer d) => All<SplitButton>(d).Single();

    private static string? Label(ContentControl b) => b.Content?.ToString();

    /// <summary>Elementy menu "Więcej": flyout otwieramy naprawdę, żeby powiązania miały DataContext i rodzica.</summary>
    private static IReadOnlyList<MenuItem> OpenMoreMenu(ModDetailDrawer d)
    {
        var more = All<Button>(d).Single(b => Equals(Avalonia.Automation.AutomationProperties.GetName(b), "UI.TopBar.More"));
        var flyout = (MenuFlyout)more.Flyout!;
        flyout.ShowAt(more);
        Dispatcher.UIThread.RunJobs();
        return flyout.Items.OfType<MenuItem>().ToList();
    }

    private static void CloseMoreMenu(ModDetailDrawer d)
    {
        var more = All<Button>(d).Single(b => Equals(Avalonia.Automation.AutomationProperties.GetName(b), "UI.TopBar.More"));
        more.Flyout!.Hide();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task NoSelection_ContentPanelIsHidden()
    {
        var (vm, drawer, window) = await OpenAsync();

        Assert.False(vm.IsModSelected);
        Assert.False(ContentPanel(drawer).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Select_FirstSelection_ShowsContentImmediately()
    {
        var (vm, drawer, window) = await OpenAsync();
        Assert.False(vm.IsModContentVisible);

        vm.SelectedMod = Mod(vm, Fresh);
        Dispatcher.UIThread.RunJobs();

        // BUG?: kod zakłada, że przy pierwszym wyborze treść pojawia się dopiero po 50 ms (fade-in), ale
        // CloseDllSelectionModal() z setteru SelectedMod woła RestoreModDetailPanelAfterToolModal(), które od razu
        // ustawia IsModContentVisible = true. Opóźnienie jest więc martwe.
        Assert.True(vm.IsModContentVisible);
        Assert.True(ContentPanel(drawer).IsEffectivelyVisible);
        var slide = All<Grid>(drawer).Single(g => g.Classes.Contains("mod-content-slide"));
        Assert.True(slide.Classes.Contains("visible"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Select_ShowsNameDescriptionAndVersionChip()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Fresh);

        Assert.Equal(Fresh, ByClass(drawer, "catalog-detail-title").Text);
        Assert.Equal("Opis świeżego", ByClass(drawer, "catalog-detail-subtitle").Text);
        Assert.True(ByClass(drawer, "catalog-detail-chip-text").IsEffectivelyVisible);
        Assert.Contains("1.2.3", ByClass(drawer, "catalog-detail-chip-text").Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Select_ModWithoutDescription_HidesSubtitle()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Installed);

        Assert.False(ByClass(drawer, "catalog-detail-subtitle").IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task NotInstalled_ShowsInstallBoundToInstallCommand()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Fresh);

        var install = InstallSplit(drawer);
        Assert.True(install.IsEffectivelyVisible);
        Assert.True(install.IsEnabled);
        Assert.Equal("UI.Buttons.Install", Label(install));
        Assert.Same(vm.InstallCommand, install.Command);
        Assert.False(Buttons(drawer, vm.UpdateCommand).Any(b => b.IsEffectivelyVisible));
        Assert.False(Buttons(drawer, vm.LaunchCommand).Any(b => b.IsEffectivelyVisible));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Installed_ShowsLaunchInsteadOfInstallAndUpdate()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Installed);

        Assert.False(InstallSplit(drawer).IsEffectivelyVisible);
        Assert.False(Buttons(drawer, vm.UpdateCommand).Single().IsEffectivelyVisible);
        // Dwa przyciski Uruchom (vanilla i zainstalowany): widoczny jest dokładnie jeden.
        var launch = Buttons(drawer, vm.LaunchCommand).Where(b => b.IsEffectivelyVisible).Single();
        Assert.Equal("UI.Buttons.Launch", Label(launch));
        Assert.True(launch.IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public async Task InstalledWithUpdate_ShowsUpdateInsteadOfLaunch()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Outdated);

        var update = Buttons(drawer, vm.UpdateCommand).Single();
        Assert.True(update.IsEffectivelyVisible);
        Assert.True(update.IsEnabled);
        Assert.Equal("UI.Buttons.Update", Label(update));
        Assert.False(InstallSplit(drawer).IsEffectivelyVisible);
        Assert.False(Buttons(drawer, vm.LaunchCommand).Any(b => b.IsEffectivelyVisible));
        window.Close();
    }

    [AvaloniaFact]
    public async Task UpdateBadgeCleared_SwitchesUpdateBackToLaunch()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Outdated);
        Assert.True(Buttons(drawer, vm.UpdateCommand).Single().IsEffectivelyVisible);

        vm.SyncModUpdateBadges(Array.Empty<string>());
        Dispatcher.UIThread.RunJobs();

        Assert.False(Buttons(drawer, vm.UpdateCommand).Single().IsEffectivelyVisible);
        Assert.Single(Buttons(drawer, vm.LaunchCommand).Where(b => b.IsEffectivelyVisible));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Vanilla_ShowsOnlyLaunchAndNoPackButtons()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Game);

        Assert.False(InstallSplit(drawer).IsEffectivelyVisible);
        Assert.False(Buttons(drawer, vm.UpdateCommand).Single().IsEffectivelyVisible);
        Assert.Single(Buttons(drawer, vm.LaunchCommand).Where(b => b.IsEffectivelyVisible));
        // Zestaw i udostępnianie dotyczą tylko pełnych modów.
        Assert.False(ButtonFor(drawer, vm.CreateLocalPackCommand).IsEffectivelyVisible);
        Assert.False(ButtonFor(drawer, vm.CreateAndSharePackCommand).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task FullMod_ShowsPackAndShareButtons()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Fresh);

        Assert.True(ButtonFor(drawer, vm.CreateLocalPackCommand).IsEffectivelyVisible);
        Assert.True(ButtonFor(drawer, vm.CreateAndSharePackCommand).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task WhileInstalling_ActionButtonsAreDisabled()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Outdated);

        Mod(vm, Outdated).IsInstalling = true;
        Dispatcher.UIThread.RunJobs();

        Assert.False(Buttons(drawer, vm.UpdateCommand).Single().IsEnabled);
        Assert.False(ButtonFor(drawer, vm.CreateLocalPackCommand).IsEnabled);
        Assert.False(ButtonFor(drawer, vm.CreateAndSharePackCommand).IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public async Task CloseButton_ClearsSelectionAndHidesPanel()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Fresh);

        Press(ButtonFor(drawer, vm.CloseModDetailCommand));
        Dispatcher.UIThread.RunJobs();

        Assert.Null(vm.SelectedMod);
        Assert.False(vm.IsModSelected);
        Assert.False(ContentPanel(drawer).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task CloseButton_WhileInstalling_KeepsDrawerOpen()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Fresh);
        Mod(vm, Fresh).IsInstalling = true;

        Press(ButtonFor(drawer, vm.CloseModDetailCommand));
        Dispatcher.UIThread.RunJobs();

        // Przycisk jest aktywny, ale komenda odmawia zamknięcia w trakcie instalacji.
        Assert.Same(Mod(vm, Fresh), vm.SelectedMod);
        Assert.True(ContentPanel(drawer).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task SwitchingMod_ReplacesContentAndShowsItAgain()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Fresh);
        Assert.Equal(Fresh, ByClass(drawer, "catalog-detail-title").Text);

        await SelectAsync(vm, Installed);

        Assert.Equal(Installed, ByClass(drawer, "catalog-detail-title").Text);
        Assert.False(InstallSplit(drawer).IsEffectivelyVisible);
        Assert.Single(Buttons(drawer, vm.LaunchCommand).Where(b => b.IsEffectivelyVisible));
        window.Close();
    }

    [AvaloniaFact]
    public async Task AutoUpdateToggle_VisibleOnlyForInstalledNonVanillaMods()
    {
        var (vm, drawer, window) = await OpenAsync();
        var toggle = All<ToggleSwitch>(drawer).Single();

        await SelectAsync(vm, Fresh);
        Assert.False(toggle.IsEffectivelyVisible);

        await SelectAsync(vm, Installed);
        Assert.True(toggle.IsEffectivelyVisible);

        await SelectAsync(vm, Game);
        Assert.False(toggle.IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task AutoUpdateToggle_FollowsModState()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Installed);
        var toggle = All<ToggleSwitch>(drawer).Single();

        Mod(vm, Installed).AutoUpdateEnabled = true;
        Dispatcher.UIThread.RunJobs();

        Assert.True(toggle.IsChecked);
        window.Close();
    }

    [AvaloniaFact]
    public async Task CompatibleDllsRow_VisibleOnlyForFullMods_AndToggleExpandsSection()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Game);
        Assert.False(ButtonFor(drawer, vm.ToggleCatalogCompatibleDllSectionCommand).IsEffectivelyVisible);

        await SelectAsync(vm, Fresh);
        var row = ButtonFor(drawer, vm.ToggleCatalogCompatibleDllSectionCommand);
        Assert.True(row.IsEffectivelyVisible);
        Assert.False(vm.IsCatalogCompatibleDllSectionExpanded);

        // Komenda tylko przełącza flagę sekcji, więc można ją wykonać naprawdę.
        Press(row);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.IsCatalogCompatibleDllSectionExpanded);
        window.Close();
    }

    [AvaloniaFact]
    public async Task TechTable_ShowsTypeBadgeAndVersionRow()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Fresh);

        var values = All<TextBlock>(drawer).Where(t => t.Classes.Contains("catalog-detail-techvalue")).ToList();
        Assert.Contains(values, v => v.IsEffectivelyVisible && v.Text == Mod(vm, Fresh).CatalogTypeBadge);
        Assert.Contains(values, v => v.IsEffectivelyVisible && v.Text!.Contains("1.2.3"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task MoreMenu_Installed_ShowsUninstallBoundToUninstallCommand()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Installed);

        var items = OpenMoreMenu(drawer);
        var delete = items.Single(i => ReferenceEquals(i.Command, vm.UninstallCommand));
        Assert.True(delete.IsVisible);
        Assert.True(delete.IsEnabled);
        Assert.True(items.Single(i => ReferenceEquals(i.Command, vm.OpenFolderCommand)).IsVisible);
        Assert.True(items.Single(i => ReferenceEquals(i.Command, vm.CreateShortcutCommand)).IsVisible);
        CloseMoreMenu(drawer);
        window.Close();
    }

    [AvaloniaFact]
    public async Task MoreMenu_NotInstalled_HidesUninstallAndFolderActions()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Fresh);

        var items = OpenMoreMenu(drawer);
        Assert.False(items.Single(i => ReferenceEquals(i.Command, vm.UninstallCommand)).IsVisible);
        Assert.False(items.Single(i => ReferenceEquals(i.Command, vm.OpenFolderCommand)).IsVisible);
        Assert.False(items.Single(i => ReferenceEquals(i.Command, vm.CreateShortcutCommand)).IsVisible);
        // Wybór wersji jest dostępny także przed instalacją.
        Assert.True(items.Single(i => ReferenceEquals(i.Command, vm.InstallWithVersionSelectionCommand)).IsVisible);
        CloseMoreMenu(drawer);
        window.Close();
    }

    [AvaloniaFact]
    public async Task MoreMenu_InstalledWhileInstalling_DisablesUninstall()
    {
        var (vm, drawer, window) = await OpenAsync();
        await SelectAsync(vm, Installed);
        Mod(vm, Installed).IsInstalling = true;
        Dispatcher.UIThread.RunJobs();

        var items = OpenMoreMenu(drawer);
        Assert.False(items.Single(i => ReferenceEquals(i.Command, vm.UninstallCommand)).IsEnabled);
        CloseMoreMenu(drawer);
        window.Close();
    }

    [AvaloniaFact]
    public async Task NoRequestsLeaveFakeHost()
    {
        var (vm, _, window) = await OpenAsync();
        await SelectAsync(vm, Fresh);
        await SelectAsync(vm, Outdated);

        // Zadania z konstruktora VM i ładowanie zgodności DLL mogą jeszcze dobiec: dajemy im chwilę.
        await Task.Delay(300);
        Assert.All(Http.Requests, uri => Assert.Equal(FakeHost, uri.Host));
        window.Close();
    }
}
