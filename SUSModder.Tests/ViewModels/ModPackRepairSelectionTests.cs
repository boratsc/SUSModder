using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Services.Localization;
using SUSModder.ViewModels;
using Xunit;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// Wybór wiersza po naprawie: Core tworzy nowy wpis (nowe InstanceId), więc zaznaczamy go po ID z wyniku,
/// a bez niego po kodzie paczki — nigdy w ciemno przy kilku zestawach o tym samym kodzie.
/// Obiekt VM budujemy bez DI (wzorzec ModPackInstallErrorLocalizationTests).
/// </summary>
public sealed class ModPackRepairSelectionTests
{
    [Fact]
    public void SelectionFollowsTheLiveEntryWhenTheOldRowWasNotReplaced()
    {
        var vm = CreateViewModel();
        var live = Item("instance-live", "A");
        var other = Item("instance-other", "B");
        vm.PackInstances.Add(live);
        vm.PackInstances.Add(other);
        vm.SelectedPackInstance = live;

        // Ten sam wiersz (stary i bieżący zarazem) niesie swój stan naprawy: zostaje zaznaczony.
        SelectPackInstanceByPackCode(vm, "A", "instance-live");

        Assert.Same(live, vm.SelectedPackInstance);
    }

    [Fact]
    public void SelectionFallsBackToThePackCodeWhenTheRepairedEntryArrivedInARefresh()
    {
        var vm = CreateViewModel();
        var renewed = Item("instance-new", "A");
        vm.PackInstances.Add(renewed);

        // Odświeżenie przyniosło nowy wpis, starego wiersza już nie ma na liście — zaznaczamy nowy.
        SelectPackInstanceByPackCode(vm, "A", "instance-refreshed");

        Assert.Same(renewed, vm.SelectedPackInstance);
    }

    [Fact]
    public void SelectionUsesTheNewInstanceIdFromTheRepairResultNotThePackCode()
    {
        var vm = CreateViewModel();
        var old = Item("instance-old", "A");
        var first = Item("instance-first", "A");
        var second = Item("instance-second", "A");
        vm.PackInstances.Add(old);
        vm.PackInstances.Add(first);
        vm.PackInstances.Add(second);
        vm.SelectedPackInstance = old;

        // Dwa zestawy z tym samym kodem paczki: liczy się ID wpisu zapisane przez Core, nie pierwszy z listy.
        SelectPackInstanceByPackCode(vm, "A", "instance-new", "instance-second");

        Assert.Same(second, vm.SelectedPackInstance);
    }

    [Fact]
    public void SelectionKeepsTheLiveRowWhenSeveralInstancesShareThePackCode()
    {
        var vm = CreateViewModel();
        var live = Item("instance-live", "A");
        var other = Item("instance-other", "A");
        vm.PackInstances.Add(live);
        vm.PackInstances.Add(other);
        vm.SelectedPackInstance = live;

        // Dwie kopie o tym samym kodzie: bez ID nowego wpisu nie ma jak odróżnić — zostaje bieżący wiersz.
        SelectPackInstanceByPackCode(vm, "A", "instance-live");

        Assert.Same(live, vm.SelectedPackInstance);
        Assert.Equal("instance-live", vm.PackInstances[0].InstanceId);
    }

    [Fact]
    public void SelectionDoesNotLandOnAnotherPausedEntry()
    {
        var vm = CreateViewModel();
        var repaired = Item("instance-repaired", "A");
        var paused = Item("instance-paused", "A", ModInstanceOrigins.RepairInProgress);
        var pausedOther = Item("instance-paused-b", "A", ModInstanceOrigins.RepairInProgress);
        vm.PackInstances.Add(paused);
        vm.PackInstances.Add(pausedOther);
        vm.PackInstances.Add(repaired);

        SelectPackInstanceByPackCode(vm, "A", "instance-old", "instance-missing");

        // Wpis zapisany przez naprawę ma być gotowy do gry, a wstrzymanych kopii nie podmieniamy.
        Assert.Same(repaired, vm.SelectedPackInstance);
    }

    [Fact]
    public void UntouchedSelectionIsKeptWhenNoRowHasThePackCode()
    {
        var vm = CreateViewModel();
        var other = Item("instance-other", "B");
        vm.PackInstances.Add(other);
        vm.SelectedPackInstance = other;

        SelectPackInstanceByPackCode(vm, "A", null);
        SelectPackInstanceByPackCode(vm, null, null);

        Assert.Same(other, vm.SelectedPackInstance);
    }

    [Fact]
    public void FallbackNeverSelectsAnotherPackWithTheSameCode()
    {
        var vm = CreateViewModel();
        var otherPack = Item("instance-other-pack", "A");
        vm.PackInstances.Add(otherPack);
        vm.SelectedPackInstance = otherPack;

        // Brak wpisu naprawianej kopii na liście: zostaje dotychczasowe zaznaczenie, nigdy inny zestaw.
        SelectPackInstanceByPackCode(vm, "instance-missing-pack", "instance-missing");

        Assert.Same(otherPack, vm.SelectedPackInstance);
    }

    [Fact]
    public void FallbackIsAmbiguousWithTwoCopiesAndKeepsTheSelection()
    {
        var vm = CreateViewModel();
        var current = Item("instance-current", "B");
        var copyOne = Item("instance-copy-1", "A");
        var copyTwo = Item("instance-copy-2", "A");
        vm.PackInstances.Add(current);
        vm.PackInstances.Add(copyOne);
        vm.PackInstances.Add(copyTwo);
        vm.SelectedPackInstance = current;

        // Bieżący wiersz ma ten sam kod — druga kopia też: nie ma jak odróżnić, więc nie zgadujemy.
        SelectPackInstanceByPackCode(vm, "A", "instance-current");

        Assert.Same(current, vm.SelectedPackInstance);
    }

    [Fact]
    public void OrdinaryUpdateIsNotBlockedWhileRefreshGuardOnlyWaitsForRepair()
    {
        var vm = CreateViewModel();

        // Guard listy sprawdza wyłącznie własne kroki naprawy — zwykła aktualizacja innego zestawu nie jest naprawą.
        Assert.False(vm.PackInstances.Any(item => item.IsRepairActionRunning));
        var source = ReadViewModel("MainWindowViewModel.ModInstances.cs");
        var startIndex = source.IndexOf("public async Task RefreshPackInstancesAsync()", StringComparison.Ordinal);
        Assert.True(startIndex > 0);
        var guard = source[startIndex..source.IndexOf("var generation", startIndex, StringComparison.Ordinal)];
        Assert.Contains("IsRepairActionRunning", guard);
        Assert.DoesNotContain("IsPackRepairInProgress", guard);
        Assert.DoesNotContain("IsRepairStarted", guard);
        Assert.DoesNotContain("Any(item => item.IsRepairing)", guard);
    }

    [Fact]
    public void LegacyAndCatalogEntriesNeverEnterTheList()
    {
        // GetPackInstances() jest już bez legacy/katalogowych — builder nie może ich dodać z innego źródła.
        var repo = new FakeInstanceRepository
        {
            PackInstances = [Instance("instance-shared", "B")],
            IncludingRepairing =
            [
                Instance("instance-shared", "B"),
                Instance("instance-legacy", "L", ModInstanceOrigins.Legacy),
                Instance("instance-catalog", "C", "catalog")
            ]
        };

        var rows = MainWindowViewModel.BuildPackInstanceRows(repo, []);

        Assert.Equal(["instance-shared"], rows.Select(row => row.InstanceId));
    }

    [Fact]
    public void RefreshOnlyAddsPausedEntriesAndNeverDuplicatesTheList()
    {
        var classic = Instance("instance-classic", "A");
        var shared = Instance("instance-shared", "B", ModInstanceOrigins.SharedPack);
        var paused = Instance("instance-paused", "C", ModInstanceOrigins.RepairInProgress);
        var repo = new FakeInstanceRepository
        {
            PackInstances = [classic, shared],
            IncludingRepairing = [classic, shared, paused]
        };

        var rows = MainWindowViewModel.BuildPackInstanceRows(repo, []);

        // Zwykłe wpisy tylko z GetPackInstances(), wstrzymane dodać, żaden dwa razy.
        Assert.Equal(
            ["instance-classic", "instance-paused", "instance-shared"],
            rows.Select(row => row.InstanceId).OrderBy(id => id, StringComparer.Ordinal));
        Assert.Single(rows, row => row.IsRepairPaused);
    }

    [Fact]
    public void OrdinaryUpdateIsNotBlockedWhileAnotherPackIsRepaired()
    {
        var vm = CreateViewModel();
        var repaired = Item("instance-repaired", "A");
        var other = Item("instance-other", "B");
        vm.PackInstances.Add(repaired);
        vm.PackInstances.Add(other);
        vm.SelectedPackInstance = repaired;

        // Trwa naprawa jednego wpisu: aktualizacja INNEGO zestawu nie jest nią blokowana.
        repaired.IsRepairActionRunning = true;
        SelectPackInstanceByPackCode(vm, "B", "instance-other");

        Assert.Same(other, vm.SelectedPackInstance);
        var source = ReadViewModel("MainWindowViewModel.ModInstances.cs");
        var updateStart = source.IndexOf("private async Task UpdateSelectedPackInstanceAsync()", StringComparison.Ordinal);
        Assert.True(updateStart > 0);
        var guard = source[updateStart..source.IndexOf("var repo", updateStart, StringComparison.Ordinal)];
        Assert.DoesNotContain("IsPackRepairInProgress", guard);
        Assert.DoesNotContain("IsRepairStarted", guard);
    }

    [Fact]
    public void PausedEntryIsNotReadyToLaunchEvenAfterReopening()
    {
        var paused = Item("instance-1", "A", ModInstanceOrigins.RepairInProgress);

        Assert.True(paused.IsRepairPaused);
        Assert.False(paused.ShowLaunchPack);
        Assert.False(paused.ShowStatusInstalled);
    }

    private static ModInstanceItem Item(string instanceId, string packCode, string origin = ModInstanceOrigins.SharedPack) =>
        new(Instance(instanceId, packCode, origin), null, 0, false);

    private static ModInstance Instance(string instanceId, string packCode, string origin = ModInstanceOrigins.SharedPack) =>
        new()
        {
            InstanceId = instanceId,
            DisplayName = "Pack " + packCode,
            BaseModId = 1,
            FullModVersion = "1.2.3",
            AmongVersion = "2026.11.20",
            Origin = origin,
            SourcePackCode = packCode
        };

    private sealed class NoopRepairService : SUSModder.ViewModels.Helpers.IModPackRepairService
    {
        public System.Threading.Tasks.Task<ModPackRepairCheckResult> CheckAsync(
            string instanceId,
            ModPack pack,
            System.Threading.CancellationToken ct = default) =>
            System.Threading.Tasks.Task.FromResult(new ModPackRepairCheckResult { InstanceId = instanceId });

        public System.Threading.Tasks.Task<ModPackInstallResult> RepairAsync(
            string instanceId,
            ModPack pack,
            string checkToken,
            bool userConsented,
            IProgress<(int percent, string message)>? progress = null,
            SUSModder.Core.GameIntegration.ModManagerUserCallbacks? callbacks = null,
            System.Threading.CancellationToken ct = default) =>
            System.Threading.Tasks.Task.FromResult(new ModPackInstallResult { InstanceId = instanceId, Success = false });
    }

    private sealed class FakeInstanceRepository : IModInstanceRepository
    {
        public List<ModInstance> PackInstances { get; init; } = [];
        public List<ModInstance> IncludingRepairing { get; init; } = [];

        public List<ModInstance> GetPackInstances() => PackInstances;
        public List<ModInstance> GetAllInstancesIncludingRepairing() => IncludingRepairing;
        public List<ModInstance> GetAllInstances() => IncludingRepairing;
        public List<ModInstanceDll> GetDlls(string instanceId) => [];
        public List<ModInstanceConfig> GetConfigs(string instanceId) => [];

        public ModInstance? GetInstance(string instanceId) => null;
        public List<ModInstance> GetInstancesForBaseMod(int baseModId) => [];
        public void AddInstance(ModInstance instance) { }
        public void UpdateInstance(ModInstance instance) { }
        public void DeleteInstance(string instanceId) { }
        public void RenameInstance(string instanceId, string displayName) { }
        public void UpdateLastLaunched(string instanceId) { }
        public long AddDll(ModInstanceDll dll) => 0;
        public void RemoveDll(long id) { }
        public long AddConfig(ModInstanceConfig config) => 0;
        public void UpdateConfig(ModInstanceConfig config) { }
        public void DeleteConfig(long id) { }
        public void DeleteConfigs(string instanceId) { }
        public bool RunInTransaction(Func<bool> action) => action();
    }

    private static MainWindowViewModel CreateViewModel()
    {
        var vm = (MainWindowViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainWindowViewModel));
        SetField(vm, "_localizationService", new LocalizationService());
        SetField(vm, "_packInstances", new System.Collections.ObjectModel.ObservableCollection<ModInstanceItem>());
        // Pola readonly z inicjalizatorem: GetUninitializedObject ich nie uruchamia.
        SetField(vm, "_browserSession", new BrowserSessionState());
        SetField(vm, "_packRefreshGeneration", 0);
        SetField(vm, "_browserNavigationVersion", 0);
        // Setter SelectedPackInstance czyta te pola (czyszczenie panelu moda/DLL) — dajemy puste, bez DI.
        SetField(vm, "_isPackContentsSectionExpanded", false);
        SetField(vm, "_selectedMod", null!);
        SetField(vm, "_selectedDllMod", null!);
        return vm;
    }

    private static void SetField(MainWindowViewModel vm, string name, object? value) =>
        typeof(MainWindowViewModel)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(vm, value);

    private static void SelectPackInstanceByPackCode(MainWindowViewModel vm, string? packCode, string? liveInstanceId, string? newInstanceId = null) =>
        typeof(MainWindowViewModel)
            .GetMethod("SelectPackInstanceByPackCode", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(vm, [packCode, liveInstanceId, newInstanceId]);

    private static string ReadViewModel(string fileName) =>
        System.IO.File.ReadAllText(System.IO.Path.Combine(RepoRoot(), "SUSModder", "ViewModels", fileName));

    private static string RepoRoot()
    {
        for (var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "SUSModder", "Views", "MainWindow.axaml")))
                return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}