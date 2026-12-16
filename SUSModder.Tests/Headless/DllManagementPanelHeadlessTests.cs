using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SUSModder.Core.Configuration;
using SUSModder.ViewModels;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>
/// SUS-70 partia 6: DllManagementPanel (lista dodatków DLL i dialog instalacji) na prawdziwym MainWindowViewModel.
/// Listę zasilamy wprost przez publiczne kolekcje DllMods / ModsWithDllInstalled / ModsWithoutDllInstalled, więc nie
/// dotykamy prawdziwej usługi DLL (LoadDllMods). Komend wyboru, instalacji, usuwania i auto-aktualizacji nie wykonujemy
/// (to prawdziwe operacje na plikach): sprawdzamy powiązanie z komendą i parametr. Wykonujemy tylko "Wróć do listy".
/// </summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class DllManagementPanelHeadlessTests : MainWindowHeadlessTestBase
{
    private static ModItem Dll(int id, string name, string version = "1.0.0", string description = "Opis DLL") =>
        new() { Id = id, Name = name, ModType = "dll", ModVersion = version, Description = description };

    private static ModItem Target(int id, string name) => new() { Id = id, Name = name, ModType = "full" };

    private async Task<(MainWindowViewModel Vm, DllManagementPanel Panel, Window Window)> OpenAsync()
    {
        var vm = await CreateViewModelAsync(new ModConfiguration { Id = 1, ModName = "Town of Us", ModType = "full" });
        var panel = new DllManagementPanel { DataContext = vm };
        return (vm, panel, Host(panel));
    }

    private static Panel[] Panels(DllManagementPanel p) => All<Panel>(p).Where(x => x.Classes.Contains("fade-in-panel")).ToArray();

    private static Panel ListPanel(DllManagementPanel p) => Panels(p)[0];
    private static Panel DialogPanel(DllManagementPanel p) => Panels(p)[1];

    private static void ShowList(MainWindowViewModel vm, params ModItem[] dlls)
    {
        foreach (var dll in dlls)
            vm.DllMods.Add(dll);
        vm.IsDllModificationsVisible = true;
        Dispatcher.UIThread.RunJobs();
    }

    private static void ShowDialog(MainWindowViewModel vm)
    {
        vm.IsDllInstallDialogVisible = true;
        Dispatcher.UIThread.RunJobs();
    }

    private static bool TextVisible(Control root, string text) =>
        All<TextBlock>(root).Any(t => t.IsEffectivelyVisible && t.Text == text);

    [AvaloniaFact]
    public async Task AfterStart_BothPanelsAreHidden()
    {
        var (vm, panel, window) = await OpenAsync();

        Assert.False(vm.IsDllModificationsVisible);
        Assert.False(vm.IsDllInstallDialogVisible);
        Assert.False(ListPanel(panel).IsEffectivelyVisible);
        Assert.False(DialogPanel(panel).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task ListVisible_ShowsListPanelOnly()
    {
        var (vm, panel, window) = await OpenAsync();

        ShowList(vm);

        Assert.True(ListPanel(panel).IsEffectivelyVisible);
        Assert.False(DialogPanel(panel).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task EmptyList_ShowsNoRows()
    {
        var (vm, panel, window) = await OpenAsync();

        ShowList(vm);

        Assert.Empty(vm.DllMods);
        // Bez wierszy nie ma żadnego przycisku wyboru ani przełącznika; panel nie ma osobnego komunikatu pustej listy.
        Assert.Empty(All<ToggleSwitch>(panel));
        Assert.DoesNotContain(All<Button>(panel).Where(b => b.IsEffectivelyVisible), b => Equals(b.Content, "UI.Buttons.Select"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Rows_ShowNameDescriptionAndVersion()
    {
        var (vm, panel, window) = await OpenAsync();

        ShowList(vm, Dll(10, "Alpha", "1.2.3", "Pierwszy"), Dll(11, "Beta", "2.0.0", "Drugi"));

        Assert.True(TextVisible(panel, "Alpha"));
        Assert.True(TextVisible(panel, "Beta"));
        Assert.True(TextVisible(panel, "Pierwszy"));
        // Format wersji jest zaszyty w XAML po polsku (bez lokalizacji).
        Assert.True(TextVisible(panel, "Wersja: 1.2.3"));
        Assert.True(TextVisible(panel, "Wersja: 2.0.0"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task SelectButtons_AreBoundToSelectCommandWithTheirRow()
    {
        var (vm, panel, window) = await OpenAsync();
        var alpha = Dll(10, "Alpha");
        var beta = Dll(11, "Beta");

        ShowList(vm, alpha, beta);

        var buttons = All<Button>(panel).Where(b => ReferenceEquals(b.Command, vm.SelectDllModCommand)).ToList();
        Assert.Equal(2, buttons.Count);
        Assert.All(buttons, b => Assert.Equal("UI.Buttons.Select", b.Content));
        Assert.Equal(new[] { alpha, beta }, buttons.Select(b => b.CommandParameter));
        window.Close();
    }

    [AvaloniaFact]
    public async Task AutoUpdateToggle_IsBoundToToggleCommandWithRow()
    {
        var (vm, panel, window) = await OpenAsync();
        var alpha = Dll(10, "Alpha");

        ShowList(vm, alpha);

        var toggle = All<ToggleSwitch>(panel).Single();
        Assert.Same(vm.ToggleDllAutoUpdateCommand, toggle.Command);
        Assert.Same(alpha, toggle.CommandParameter);
        window.Close();
    }

    [AvaloniaFact]
    public async Task AutoUpdateToggle_NotInstalledDll_IsDisabledWithDashLabel()
    {
        var (vm, panel, window) = await OpenAsync();
        var alpha = Dll(10, "Alpha");
        alpha.DllAutoUpdateNotInstalled = true;

        ShowList(vm, alpha);

        Assert.False(All<ToggleSwitch>(panel).Single().IsEnabled);
        Assert.Equal("\u2014", alpha.DllAutoUpdateLabel);
        Assert.True(TextVisible(panel, alpha.DllAutoUpdateLabel));
        window.Close();
    }

    [AvaloniaFact]
    public async Task AutoUpdateToggle_InstalledDll_IsEnabledAndFollowsState()
    {
        var (vm, panel, window) = await OpenAsync();
        var alpha = Dll(10, "Alpha");

        ShowList(vm, alpha);
        var toggle = All<ToggleSwitch>(panel).Single();
        Assert.True(toggle.IsEnabled);
        Assert.False(toggle.IsChecked);

        alpha.DllAutoUpdateEnabled = true;
        Dispatcher.UIThread.RunJobs();

        Assert.True(toggle.IsChecked);
        Assert.True(TextVisible(panel, alpha.DllAutoUpdateLabel));
        window.Close();
    }

    [AvaloniaFact]
    public async Task List_FollowsCollectionChanges()
    {
        var (vm, panel, window) = await OpenAsync();
        var alpha = Dll(10, "Alpha");
        ShowList(vm, alpha);
        Assert.Single(All<ToggleSwitch>(panel));

        vm.DllMods.Add(Dll(11, "Beta"));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, All<ToggleSwitch>(panel).Count());

        vm.DllMods.Remove(alpha);
        Dispatcher.UIThread.RunJobs();
        Assert.Single(All<ToggleSwitch>(panel));
        Assert.False(TextVisible(panel, "Alpha"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task InstallDialog_HidesListAndShowsDialog()
    {
        var (vm, panel, window) = await OpenAsync();
        ShowList(vm, Dll(10, "Alpha"));

        ShowDialog(vm);

        Assert.False(ListPanel(panel).IsEffectivelyVisible);
        Assert.True(DialogPanel(panel).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task InstallDialog_VisibleEvenWithoutListFlag()
    {
        var (vm, panel, window) = await OpenAsync();

        ShowDialog(vm);

        Assert.False(vm.IsDllModificationsVisible);
        Assert.True(DialogPanel(panel).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task InstallDialog_NoTargets_ShowsNeitherSectionNorEmptyMessage()
    {
        var (vm, panel, window) = await OpenAsync();

        ShowDialog(vm);

        // BUG?: komunikat "brak zainstalowanych modów" nigdy się nie pokazuje. Binding porównuje liczbę (Count)
        // z tekstem "0" przez ObjectConverters.Equal, a int i string nie są sobie równe, więc warunek jest zawsze fałszywy.
        Assert.False(TextVisible(panel, "UI.DllManager.NoModsInstalled"));
        Assert.False(TextVisible(panel, "UI.DllManager.InstallFullModFirst"));
        Assert.False(TextVisible(panel, "UI.DllManager.InstallIn"));
        Assert.False(TextVisible(panel, "UI.DllManager.UninstallFrom"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task InstallDialog_ModsWithoutDll_ShowsInstallSectionWithBoundButtons()
    {
        var (vm, panel, window) = await OpenAsync();
        var tou = Target(1, "Town of Us");
        vm.ModsWithoutDllInstalled.Add(tou);

        ShowDialog(vm);

        Assert.True(TextVisible(panel, "UI.DllManager.InstallIn"));
        Assert.True(TextVisible(panel, "Town of Us"));
        Assert.False(TextVisible(panel, "UI.DllManager.UninstallFrom"));
        Assert.False(TextVisible(panel, "UI.DllManager.NoModsInstalled"));
        var install = All<Button>(panel).Single(b => ReferenceEquals(b.Command, vm.InstallDllToModCommand));
        Assert.Equal("UI.Buttons.Install", install.Content);
        Assert.Same(tou, install.CommandParameter);
        window.Close();
    }

    [AvaloniaFact]
    public async Task InstallDialog_ModsWithDll_ShowsUninstallSectionWithBoundButtons()
    {
        var (vm, panel, window) = await OpenAsync();
        var tou = Target(1, "Town of Us");
        vm.ModsWithDllInstalled.Add(tou);

        ShowDialog(vm);

        Assert.True(TextVisible(panel, "UI.DllManager.UninstallFrom"));
        Assert.False(TextVisible(panel, "UI.DllManager.InstallIn"));
        Assert.False(TextVisible(panel, "UI.DllManager.NoModsInstalled"));
        var delete = All<Button>(panel).Single(b => ReferenceEquals(b.Command, vm.UninstallDllFromModCommand));
        Assert.Equal("UI.Buttons.Delete", delete.Content);
        Assert.Same(tou, delete.CommandParameter);
        window.Close();
    }

    [AvaloniaFact]
    public async Task InstallDialog_BothSections_ShowBothAndNoEmptyMessage()
    {
        var (vm, panel, window) = await OpenAsync();
        vm.ModsWithoutDllInstalled.Add(Target(1, "Town of Us"));
        vm.ModsWithDllInstalled.Add(Target(2, "Mira"));

        ShowDialog(vm);

        Assert.True(TextVisible(panel, "UI.DllManager.InstallIn"));
        Assert.True(TextVisible(panel, "UI.DllManager.UninstallFrom"));
        Assert.False(TextVisible(panel, "UI.DllManager.NoModsInstalled"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task InstallDialog_RemovingLastTarget_HidesSectionAndStillNoEmptyMessage()
    {
        var (vm, panel, window) = await OpenAsync();
        var tou = Target(1, "Town of Us");
        vm.ModsWithDllInstalled.Add(tou);
        ShowDialog(vm);
        Assert.False(TextVisible(panel, "UI.DllManager.NoModsInstalled"));

        vm.ModsWithDllInstalled.Remove(tou);
        Dispatcher.UIThread.RunJobs();

        Assert.False(TextVisible(panel, "UI.DllManager.UninstallFrom"));
        // BUG?: jak wyżej, komunikat o braku modów nie wraca po opróżnieniu list.
        Assert.False(TextVisible(panel, "UI.DllManager.NoModsInstalled"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task BackButton_ClosesDialogAndReturnsToList()
    {
        var (vm, panel, window) = await OpenAsync();
        ShowList(vm, Dll(10, "Alpha"));
        ShowDialog(vm);
        var back = ButtonFor(panel, vm.CloseDllDialogCommand);
        Assert.Equal("UI.DllManager.BackToList", back.Content);

        Press(back);
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.IsDllInstallDialogVisible);
        Assert.False(DialogPanel(panel).IsEffectivelyVisible);
        Assert.True(ListPanel(panel).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task NoRequestsLeaveFakeHost()
    {
        var (vm, _, window) = await OpenAsync();
        ShowList(vm, Dll(10, "Alpha"));
        ShowDialog(vm);

        await Task.Delay(300);
        Assert.All(Http.Requests, uri => Assert.Equal(FakeHost, uri.Host));
        window.Close();
    }
}
