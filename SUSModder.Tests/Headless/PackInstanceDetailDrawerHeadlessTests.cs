using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.ViewModels;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>
/// SUS-70 partia 6: szuflada PackInstanceDetailDrawer na prawdziwym MainWindowViewModel. Instancje budujemy wprost
/// (jak CatalogRowHeadlessTests), a wiersze DLL trafiają do tymczasowej bazy przez ModInstanceRepository. Komend
/// uruchomienia, aktualizacji, naprawy, klonowania i usuwania nie wykonujemy: tylko powiązanie i widoczność.
/// </summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class PackInstanceDetailDrawerHeadlessTests : MainWindowHeadlessTestBase
{
    private static ModInstanceItem Pack(string id = "pack-1", string name = "Mój zestaw",
        string origin = ModInstanceOrigins.SharedPack, int dllCount = 0, bool tou = false) =>
        new(new ModInstance
        {
            InstanceId = id, DisplayName = name, BaseModName = "Town of Us", FullModVersion = "1.2.3",
            AmongVersion = "2026.11.20", Origin = origin, UpdatedAt = "2026-12-01T10:00:00Z",
        }, null, dllCount, tou);

    private async Task<(MainWindowViewModel Vm, PackInstanceDetailDrawer Drawer, Window Window)> OpenAsync(ModInstanceItem? pack)
    {
        var vm = await CreateViewModelAsync(new ModConfiguration { Id = 1, ModName = "Town of Us", ModType = "full" });
        var drawer = new PackInstanceDetailDrawer { DataContext = vm };
        var window = Host(drawer);
        vm.SelectedPackInstance = pack;
        Dispatcher.UIThread.RunJobs();
        return (vm, drawer, window);
    }

    private static IEnumerable<Button> Buttons(PackInstanceDetailDrawer d, System.Windows.Input.ICommand c) =>
        All<Button>(d).Where(b => ReferenceEquals(b.Command, c));

    private static string? Label(ContentControl b) => b.Content?.ToString();

    private static ModPackRepairCheckResult Repair(bool canRepair = true, string? error = null) => new()
    {
        NeedsRepair = error == null,
        CanRepair = canRepair,
        ErrorCode = error,
        CheckToken = canRepair ? "token" : null,
        InstalledAmongVersion = "2026.11.20",
        RequiredAmongVersion = "2026.12.01",
    };

    private static MenuItem[] OpenMoreMenu(PackInstanceDetailDrawer d)
    {
        var more = All<Button>(d).Single(b => Equals(Avalonia.Automation.AutomationProperties.GetName(b), "UI.TopBar.More"));
        var flyout = (MenuFlyout)more.Flyout!;
        flyout.ShowAt(more);
        Dispatcher.UIThread.RunJobs();
        return flyout.Items.OfType<MenuItem>().ToArray();
    }

    private static void CloseMoreMenu(PackInstanceDetailDrawer d)
    {
        All<Button>(d).Single(b => Equals(Avalonia.Automation.AutomationProperties.GetName(b), "UI.TopBar.More")).Flyout!.Hide();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task NoSelection_BindsToNothing_AndShowsNoTitle()
    {
        var (vm, drawer, window) = await OpenAsync(null);

        Assert.False(vm.IsPackInstanceSelected);
        Assert.Null(ByClass(drawer, "catalog-detail-title").Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Select_ShowsNameSubtitleAndChips()
    {
        var pack = Pack(dllCount: 2);
        var (_, drawer, window) = await OpenAsync(pack);

        Assert.Equal("Mój zestaw", ByClass(drawer, "catalog-detail-title").Text);
        Assert.Equal(pack.Subtitle, ByClass(drawer, "catalog-detail-subtitle").Text);
        var chips = All<TextBlock>(drawer).Where(t => t.Classes.Contains("catalog-detail-chip-text") && t.IsEffectivelyVisible)
            .Select(t => t.Text).ToList();
        Assert.Contains(pack.PackContentsCount, chips);
        Assert.Contains(pack.PackStatusBadge, chips);
        window.Close();
    }

    [AvaloniaFact]
    public async Task OriginChip_ShowsLocalizedOriginOfSelectedPack()
    {
        var (vm, drawer, window) = await OpenAsync(Pack(origin: ModInstanceOrigins.SharedPack));

        Assert.Equal("UI.Packs.Origin.SharedPack", vm.SelectedPackOriginLabel);
        Assert.Contains(All<TextBlock>(drawer), t => t.IsEffectivelyVisible && t.Text == "UI.Packs.Origin.SharedPack");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Ready_ShowsLaunchBoundToLaunchCommand_AndHidesUpdate()
    {
        var (vm, drawer, window) = await OpenAsync(Pack());

        var launch = Buttons(drawer, vm.LaunchPackInstanceCommand).First(b => Equals(b.Content, "UI.Packs.LaunchPack"));
        Assert.True(launch.IsEffectivelyVisible);
        Assert.True(launch.IsEnabled);
        Assert.False(ButtonFor(drawer, vm.UpdatePackInstanceCommand).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task WithUpdate_ShowsUpdateInsteadOfLaunch_AndCommandBecomesExecutable()
    {
        var pack = Pack();
        var (vm, drawer, window) = await OpenAsync(pack);
        var update = ButtonFor(drawer, vm.UpdatePackInstanceCommand);
        Assert.False(update.Command!.CanExecute(null));

        pack.HasUpdateAvailable = true;
        Dispatcher.UIThread.RunJobs();

        Assert.True(update.IsEffectivelyVisible);
        Assert.Equal("UI.Packs.Update", Label(update));
        Assert.True(update.Command!.CanExecute(null));
        Assert.False(Buttons(drawer, vm.LaunchPackInstanceCommand)
            .Any(b => Equals(b.Content, "UI.Packs.LaunchPack") && b.IsEffectivelyVisible));
        window.Close();
    }

    [AvaloniaFact]
    public async Task WithUpdate_ShowsWhatChangedSectionWithChangesText()
    {
        var pack = Pack();
        var (_, drawer, window) = await OpenAsync(pack);
        var title = All<TextBlock>(drawer).Single(t => t.Text == "ModPacks.WhatChanged");
        Assert.False(title.IsEffectivelyVisible);

        pack.HasUpdateAvailable = true;
        pack.PackUpdateChangesText = "+ nowy DLL";
        Dispatcher.UIThread.RunJobs();

        Assert.True(title.IsEffectivelyVisible);
        Assert.Contains(All<TextBlock>(drawer), t => t.IsEffectivelyVisible && t.Text == "+ nowy DLL");
        window.Close();
    }

    [AvaloniaFact]
    public async Task Busy_ShowsCheckingCompatLabel_AndHidesReadyState()
    {
        var pack = Pack();
        var (_, drawer, window) = await OpenAsync(pack);

        pack.IsBusy = true;
        Dispatcher.UIThread.RunJobs();

        Assert.Contains(All<TextBlock>(drawer), t => t.IsEffectivelyVisible && t.Text == "UI.Inspector.Compat.Loading");
        Assert.DoesNotContain(All<TextBlock>(drawer), t => t.IsEffectivelyVisible && t.Text == "UI.Inspector.CompatNotChecked");
        window.Close();
    }

    [AvaloniaFact]
    public async Task NoCompatData_ShowsNotCheckedLabel()
    {
        var (_, drawer, window) = await OpenAsync(Pack());

        Assert.Contains(All<TextBlock>(drawer), t => t.IsEffectivelyVisible && t.Text == "UI.Inspector.CompatNotChecked");
        Assert.DoesNotContain(All<TextBlock>(drawer), t => t.IsEffectivelyVisible && t.Text == "UI.Inspector.CompatReady");
        window.Close();
    }

    [AvaloniaFact]
    public async Task RepairRequired_ShowsRepairButtonBoundToRepairCommand()
    {
        var pack = Pack();
        var (vm, drawer, window) = await OpenAsync(pack);
        var repair = ButtonFor(drawer, vm.RepairPackInstanceCommand);
        Assert.False(repair.IsEffectivelyVisible);

        pack.ApplyRepairCheck(Repair());
        Dispatcher.UIThread.RunJobs();

        Assert.True(repair.IsEffectivelyVisible);
        Assert.True(repair.IsEnabled);
        Assert.Equal(pack.RepairActionLabel, Label(repair));
        Assert.Contains(All<TextBlock>(drawer), t => t.IsEffectivelyVisible && t.Text == "UI.Packs.Repair.RequiredTitle");
        window.Close();
    }

    [AvaloniaFact]
    public async Task RepairActionRunning_DisablesRepairButton()
    {
        var pack = Pack();
        var (vm, drawer, window) = await OpenAsync(pack);
        pack.ApplyRepairCheck(Repair());

        pack.IsRepairActionRunning = true;
        Dispatcher.UIThread.RunJobs();

        Assert.False(ButtonFor(drawer, vm.RepairPackInstanceCommand).IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public async Task RepairUnavailable_HidesRepairButton_AndOffersRecheck()
    {
        var pack = Pack();
        var (vm, drawer, window) = await OpenAsync(pack);

        pack.ApplyRepairCheck(Repair(canRepair: false));
        Dispatcher.UIThread.RunJobs();

        Assert.False(ButtonFor(drawer, vm.RepairPackInstanceCommand).IsEffectivelyVisible);
        var recheck = ButtonFor(drawer, vm.RecheckPackInstanceCommand);
        Assert.True(recheck.IsEffectivelyVisible);
        Assert.Equal("UI.Packs.Repair.RecheckAction", Label(recheck));
        window.Close();
    }

    [AvaloniaFact]
    public async Task RepairCheckError_ShowsNotCheckedCardAndRecheck()
    {
        var pack = Pack();
        var (vm, drawer, window) = await OpenAsync(pack);

        pack.ApplyRepairCheck(Repair(canRepair: false, error: "mod_pack_repair_check_failed"));
        Dispatcher.UIThread.RunJobs();

        Assert.Contains(All<TextBlock>(drawer), t => t.IsEffectivelyVisible && t.Text == "UI.Packs.Repair.NotCheckedTitle");
        Assert.True(ButtonFor(drawer, vm.RecheckPackInstanceCommand).IsEffectivelyVisible);
        Assert.False(ButtonFor(drawer, vm.RepairPackInstanceCommand).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task PausedRepair_HidesLaunchUpdateAndRename_AndShowsPausedCard()
    {
        var pack = Pack(origin: ModInstanceOrigins.RepairInProgress);
        var (vm, drawer, window) = await OpenAsync(pack);

        Assert.False(Buttons(drawer, vm.LaunchPackInstanceCommand)
            .Any(b => Equals(b.Content, "UI.Packs.LaunchPack") && b.IsEffectivelyVisible));
        Assert.False(ButtonFor(drawer, vm.UpdatePackInstanceCommand).IsEffectivelyVisible);
        Assert.False(ButtonFor(drawer, vm.RenamePackInstanceCommand).IsEffectivelyVisible);
        Assert.Contains(All<TextBlock>(drawer), t => t.IsEffectivelyVisible && t.Text == pack.PackStatusBadge);
        window.Close();
    }

    [AvaloniaFact]
    public async Task PausedRepair_WithRepairCheck_ShowsPausedTitleAndResumeAction()
    {
        var pack = Pack(origin: ModInstanceOrigins.RepairInProgress);
        var (vm, drawer, window) = await OpenAsync(pack);

        pack.ApplyRepairCheck(Repair());
        Dispatcher.UIThread.RunJobs();

        var titles = All<TextBlock>(drawer).Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
        Assert.Contains("UI.Packs.Repair.PausedTitle", titles);
        Assert.DoesNotContain("UI.Packs.Repair.RequiredTitle", titles);
        Assert.Contains(pack.RepairPausedMessage, titles);
        Assert.Equal(pack.RepairActionLabel, Label(ButtonFor(drawer, vm.RepairPackInstanceCommand)));
        window.Close();
    }

    [AvaloniaFact]
    public async Task PausedRepair_DoesNotUpdateEvenWhenCatalogHasUpdate()
    {
        var pack = Pack(origin: ModInstanceOrigins.RepairInProgress);
        var (vm, drawer, window) = await OpenAsync(pack);

        pack.HasUpdateAvailable = true;
        Dispatcher.UIThread.RunJobs();

        Assert.False(pack.ShowUpdatePack);
        Assert.False(ButtonFor(drawer, vm.UpdatePackInstanceCommand).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task ShareButton_IsAlwaysBoundToShareCommand()
    {
        var (vm, drawer, window) = await OpenAsync(Pack());

        var share = ButtonFor(drawer, vm.SharePackInstanceCommand);
        Assert.True(share.IsEffectivelyVisible);
        Assert.True(ButtonFor(drawer, vm.RenamePackInstanceCommand).IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task CloseButton_ClearsSelection()
    {
        var (vm, drawer, window) = await OpenAsync(Pack());

        Press(ButtonFor(drawer, vm.ClosePackInstanceDetailCommand));
        Dispatcher.UIThread.RunJobs();

        Assert.Null(vm.SelectedPackInstance);
        Assert.False(vm.IsPackInstancePanelVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task ContentsRow_ShowsCountAndTogglesDllList()
    {
        var pack = Pack(dllCount: 2, tou: true);
        var vm = await CreateViewModelAsync(new ModConfiguration { Id = 1, ModName = "Town of Us", ModType = "full" });
        var repo = Services.GetRequiredService<IModInstanceRepository>();
        repo.AddInstance(pack.Instance);
        repo.AddDll(new ModInstanceDll { InstanceId = pack.InstanceId, DllName = "Alpha.dll", DllVersion = "1.0" });
        repo.AddDll(new ModInstanceDll { InstanceId = pack.InstanceId, DllName = "Beta.dll" });
        var drawer = new PackInstanceDetailDrawer { DataContext = vm };
        var window = Host(drawer);
        vm.SelectedPackInstance = pack;
        Dispatcher.UIThread.RunJobs();

        var toggle = ButtonFor(drawer, vm.TogglePackContentsSectionCommand);
        Assert.Equal(3, pack.PackContentsItemCount);
        Assert.False(vm.IsPackContentsSectionExpanded);
        Assert.DoesNotContain(All<TextBlock>(drawer), t => t.IsEffectivelyVisible && t.Text == vm.SelectedPackContentsText);

        Press(toggle);
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm.IsPackContentsSectionExpanded);
        Assert.Contains("- Alpha.dll v1.0", vm.SelectedPackContentsText);
        Assert.Contains("- Beta.dll", vm.SelectedPackContentsText);
        Assert.Contains("ModPacks.TouConfigLabel", vm.SelectedPackContentsText);
        Assert.Contains(All<TextBlock>(drawer), t => t.IsEffectivelyVisible && t.Text == vm.SelectedPackContentsText);
        Assert.Contains(All<TextBlock>(drawer), t => t.IsEffectivelyVisible && t.Text == "3");
        window.Close();
    }

    [AvaloniaFact]
    public async Task ContentsSection_CollapsesWhenAnotherPackIsSelected()
    {
        var first = Pack("pack-1", "Pierwszy");
        var (vm, drawer, window) = await OpenAsync(first);
        Press(ButtonFor(drawer, vm.TogglePackContentsSectionCommand));
        Assert.True(vm.IsPackContentsSectionExpanded);

        vm.SelectedPackInstance = Pack("pack-2", "Drugi");
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.IsPackContentsSectionExpanded);
        Assert.Equal("Drugi", ByClass(drawer, "catalog-detail-title").Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task SelectingCatalogMod_ReplacesPackSelection()
    {
        var (vm, drawer, window) = await OpenAsync(Pack());
        var mod = vm.Mods.Single();

        vm.SelectedMod = mod;
        Dispatcher.UIThread.RunJobs();

        // Dwa panele naraz są niedozwolone: wybór moda zeruje zestaw, a szuflada traci dane.
        Assert.Null(vm.SelectedPackInstance);
        Assert.Null(ByClass(drawer, "catalog-detail-title").Text);
        window.Close();
    }

    [AvaloniaFact]
    public async Task MoreMenu_ListsCloneOpenFolderAndDeleteBoundToCommands()
    {
        var (vm, drawer, window) = await OpenAsync(Pack());

        var items = OpenMoreMenu(drawer);
        Assert.True(items.Single(i => ReferenceEquals(i.Command, vm.ClonePackInstanceCommand)).IsVisible);
        Assert.True(items.Single(i => ReferenceEquals(i.Command, vm.OpenPackInstanceFolderCommand)).IsVisible);
        Assert.True(items.Single(i => ReferenceEquals(i.Command, vm.DeletePackInstanceCommand)).IsVisible);
        Assert.True(items.Single(i => ReferenceEquals(i.Command, vm.LaunchPackInstanceCommand)).IsVisible);
        CloseMoreMenu(drawer);
        window.Close();
    }

    [AvaloniaFact]
    public async Task MoreMenu_TouConfigEntriesFollowPackState()
    {
        var (vm, drawer, window) = await OpenAsync(Pack(tou: false));
        var items = OpenMoreMenu(drawer);
        Assert.False(items.Single(i => ReferenceEquals(i.Command, vm.ApplyPackTouConfigCommand)).IsVisible);
        Assert.True(items.Single(i => ReferenceEquals(i.Command, vm.CapturePackTouConfigCommand)).IsVisible);
        CloseMoreMenu(drawer);

        vm.SelectedPackInstance = Pack("pack-2", "Z configiem", tou: true);
        Dispatcher.UIThread.RunJobs();
        items = OpenMoreMenu(drawer);
        Assert.True(items.Single(i => ReferenceEquals(i.Command, vm.ApplyPackTouConfigCommand)).IsVisible);
        CloseMoreMenu(drawer);
        window.Close();
    }

    [AvaloniaFact]
    public async Task MoreMenu_PausedPack_HidesLaunchAndSaveTouConfig()
    {
        var (vm, drawer, window) = await OpenAsync(Pack(origin: ModInstanceOrigins.RepairInProgress));

        var items = OpenMoreMenu(drawer);
        Assert.False(items.Single(i => ReferenceEquals(i.Command, vm.LaunchPackInstanceCommand)).IsVisible);
        Assert.False(items.Single(i => ReferenceEquals(i.Command, vm.CapturePackTouConfigCommand)).IsVisible);
        CloseMoreMenu(drawer);
        window.Close();
    }

    [AvaloniaFact]
    public async Task NoRequestsLeaveFakeHost()
    {
        var (_, _, window) = await OpenAsync(Pack());

        await Task.Delay(300);
        Assert.All(Http.Requests, uri => Assert.Equal(FakeHost, uri.Host));
        window.Close();
    }
}
