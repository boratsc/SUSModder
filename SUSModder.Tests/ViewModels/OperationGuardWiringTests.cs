using System;
using System.IO;
using SUSModder.Core.Models;
using SUSModder.ViewModels;
using Xunit;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// SUS-49 (C1-C4). MainWindowViewModel nie jest konstruowalny w testach, więc podłączenie logiki z
/// ModOperationReservations / SUStatsLaunchChoice sprawdzamy na tekście źródeł (wzorzec: InstallationConcurrencyWiringTests).
/// Sama logika jest testowana behawioralnie w SUSModder.Core.Tests.
/// </summary>
[Collection("Pack repair view")]
public sealed class OperationGuardWiringTests
{
    private static string Source(string part) =>
        File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels",
            part == "cs" ? "MainWindowViewModel.cs" : $"MainWindowViewModel.{part}.cs"));

    private static string Method(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Brak metody {signature}");
        var next = source.IndexOf("\n        private ", start + signature.Length, StringComparison.Ordinal);
        return next < 0 ? source[start..] : source[start..next];
    }

    // SUS-49: rezerwacja, blokada karty i zwolnienie przy każdym wyjściu robi OperationRunner (testy zachowania w
    // SUSModder.Core.Tests/Utilities/OperationRunnerTests); tu sprawdzamy, że operacja idzie przez niego z kartą moda.
    [Fact]
    public void SingleUninstallRunsThroughTheRunnerWithModCardAndBusyToast()
    {
        var uninstall = Method(Source("ModOperations"), "private async Task UninstallAsync()");

        var run = uninstall.IndexOf("await Operations.RunAsync(new ModItemOperationTarget(currentSelectedMod)", StringComparison.Ordinal);
        Assert.True(run >= 0);
        // Ścieżka i dialog potwierdzenia dopiero w operacji (pod rezerwacją).
        Assert.True(run < uninstall.IndexOf("ModsInstallPathGuard.IsSafeToDelete", StringComparison.Ordinal));
        Assert.True(run < uninstall.IndexOf("SafeDeleteDirectoryAsync", StringComparison.Ordinal));
        // Bez licznika instalacji (review #106): pominięte odświeżenie katalogu i dialogi DLL nie mogą przepaść.
        Assert.DoesNotContain("CountsAsInstallation", uninstall);
        Assert.Contains("ModOperations.ModBusy", uninstall);
        Assert.Contains("ModOperations.UninstallFailed", uninstall);
        // Ręczne zarządzanie flagą i rezerwacją zniknęło (jedno miejsce: runner).
        Assert.DoesNotContain("IsInstalling = true", uninstall);
        Assert.DoesNotContain("ReleaseModOperation(", uninstall);
    }

    [Fact]
    public void UninstallCommandIsTaskBasedWithErrorHandler()
    {
        var vm = Source("cs");
        Assert.Contains("UninstallCommand = ReactiveCommand.CreateFromTask(UninstallAsync);", vm);
        Assert.Contains("UninstallCommand.ThrownExceptions.Subscribe(HandleCommandError);", vm);
    }

    // SUS-49 etap 4: ręczne „Aktualizuj" trzyma rezerwację od sprawdzenia katalogu do końca aktualizacji
    // i woła rdzeń bezpośrednio (obwiednia UpdateSingleModWithDialogAsync dostałaby odmowę od własnej rezerwacji).
    [Fact]
    public void ManualUpdateRunsThroughTheRunnerAndCallsTheCoreUnderItsReservation()
    {
        var update = Method(Source("ModOperations"), "private async Task UpdateSelectedModAsync()");

        var run = update.IndexOf("await Operations.RunAsync(new ModItemOperationTarget(currentSelectedMod)", StringComparison.Ordinal);
        Assert.True(run >= 0);
        Assert.True(run < update.IndexOf("CheckSingleModUpdateAsync(", StringComparison.Ordinal));
        Assert.True(run < update.IndexOf("await UpdateModCoreAsync(currentSelectedMod, null,", StringComparison.Ordinal));
        Assert.Contains("checkedUpdate: updatedModConfig", update);
        Assert.DoesNotContain("UpdateSingleModWithDialogAsync(", update);
        // Review #107: licznik instalacji tylko wokół rdzenia, nie w czasie sprawdzania katalogu (synchronizacja
        // katalogu pomija przeładowanie listy przy liczniku > 0, a „Dodaj DLL" idzie do kolejki).
        Assert.DoesNotContain("CountsAsInstallation", update);
        int check = update.IndexOf("CheckSingleModUpdateAsync(", StringComparison.Ordinal);
        int enter = update.IndexOf("EnterInstallation();", StringComparison.Ordinal);
        int core = update.IndexOf("await UpdateModCoreAsync(currentSelectedMod, null,", StringComparison.Ordinal);
        int exit = update.IndexOf("ExitInstallation();", StringComparison.Ordinal);
        Assert.True(check < enter && enter < core && core < exit);
        Assert.Contains("finally", update[core..exit]);
        Assert.Contains("ModOperations.ModBusy", update);
        Assert.Contains("ModOperations.UpdateError", update);
        // Odświeżenia po operacji w After (po zwolnieniu licznika, wyjątek do logu); komunikat sukcesu po nich.
        var after = update.IndexOf("After = ", StringComparison.Ordinal);
        Assert.True(after > run && after < update.IndexOf("CheckForModUpdatesForStatusBarAsync(force: true)", StringComparison.Ordinal));
        // Kolejka dialogów DLL opróżniana po każdym wyniku (także „brak aktualizacji").
        Assert.Contains("await ShowPendingDllDialogsIfNeeded();", update[after..update.IndexOf("}, async () =>", after, StringComparison.Ordinal)]);
        Assert.True(update.LastIndexOf("ModOperations.SuccessTitle", StringComparison.Ordinal) > update.IndexOf("});", after, StringComparison.Ordinal));
        Assert.DoesNotContain("IsInstalling = true", update);
    }

    [Fact]
    public void ManualUpdateCommandIsTaskBasedWithErrorHandler()
    {
        var vm = Source("cs");
        Assert.Contains("UpdateCommand = ReactiveCommand.CreateFromTask(UpdateSelectedModAsync);", vm);
        Assert.Contains("UpdateCommand.ThrownExceptions.Subscribe(HandleCommandError);", vm);
    }

    [Fact]
    public void LaunchRunsThroughTheRunnerSoSUStatsDecisionIsUnderTheReservation()
    {
        var launch = Method(Source("GameLaunch"), "private async Task ContinueLaunchAsync");

        var run = launch.IndexOf("await Operations.RunAsync(new ModItemOperationTarget(currentSelectedMod)", StringComparison.Ordinal);
        Assert.True(run >= 0);
        Assert.True(run < launch.IndexOf("HandleSUStatsChoice(modConfig)", StringComparison.Ordinal));
        Assert.Contains("ModOperations.ModBusy", launch);
        Assert.DoesNotContain("CountsAsInstallation", launch); // uruchomienie nie wstrzymuje odświeżeń listy
        Assert.DoesNotContain("IsInstalling = true", launch);
        Assert.DoesNotContain("ReleaseModOperation(", launch);
    }

    [Fact]
    public void LaunchEntryPointsDoNotLoseOrCrashOnExceptions()
    {
        var source = Source("GameLaunch");
        Assert.DoesNotContain("_ = LaunchModItemAsync", source);
        foreach (var signature in new[] { "public async void LaunchModById(int modId)", "private async void Launch()" })
            Assert.Contains("HandleCommandError(ex);", Method(source, signature));
    }

    [Theory]
    [InlineData("private async Task CloneSelectedPackInstanceAsync")]
    [InlineData("private async Task DeleteSelectedPackInstanceAsync")]
    public void PackCloneAndDeleteAreBlockedWhileThePackIsBusy(string signature)
    {
        var method = Method(Source("ModInstances"), signature);

        var check = method.IndexOf("pack.IsFileOperationRunning", StringComparison.Ordinal);
        Assert.True(check >= 0);
        Assert.Contains("ModPacks.PackOperationBusy", method);
        // Pierwsze sprawdzenie przed jakimkolwiek dialogiem i operacją na plikach.
        Assert.True(check < method.IndexOf("Dialog", StringComparison.Ordinal) || check < method.IndexOf("ShowConfirmDialogAsync", StringComparison.Ordinal));
        // Po dialogach operacja idzie przez runner: ponowne sprawdzenie zajętości + rezerwacja zestawu na czas operacji.
        Assert.Contains("await Operations.RunAsync(new PackOperationTarget(pack)", method);
        Assert.DoesNotContain("pack.IsBusy = ", method);
    }

    [Theory]
    [InlineData("private async Task UpdateSelectedPackInstanceAsync()")]
    [InlineData("private async Task LaunchSelectedPackInstanceAsync()")]
    public void PackUpdateAndLaunchRunThroughTheRunner(string signature)
    {
        var method = Method(Source("ModInstances"), signature);
        Assert.Contains("await Operations.RunAsync(new PackOperationTarget(pack)", method);
        Assert.DoesNotContain("pack.IsBusy = ", method);
    }

    // Review #106: naprawa i start zestawu z zasobnika bez wiersza biorą tę samą rezerwację co pozostałe operacje.
    [Theory]
    [InlineData("ModPackRepair", "private async Task RepairSelectedPackInstanceAsync()", "PackOperationTarget.KeyFor(item.InstanceId)")]
    [InlineData("ModInstances", "private async Task LaunchPackInstanceByIdCoreAsync(", "PackOperationTarget.KeyFor(instanceId)")]
    public void RepairAndTrayFallbackTakeThePackReservation(string part, string signature, string key)
    {
        var method = Method(Source(part), signature);
        Assert.Contains($"await Operations.RunAsync(new ReservationOnlyTarget({key})", method);
    }

    [Fact]
    public void TrayPackLaunchReportsExceptionsInsteadOfCrashing()
    {
        var method = Method(Source("ModInstances"), "public async Task LaunchPackInstanceByIdAsync(");
        Assert.Contains("HandleCommandError(ex);", method);
    }

    [Fact]
    public void InstallingFlagIsComputedOnTheUiThreadFromTheCurrentCounter()
    {
        var sync = Method(Source("cs"), "private void SyncIsAnyModInstalling()");
        Assert.Contains("Volatile.Read(ref _activeInstallationsCount) > 0", sync);
        Assert.Contains("Dispatcher.UIThread.Post(Apply)", sync);
    }

    [Fact]
    public void PackAdapterKeysByInstanceIdAndTreatsRepairAsBusy()
    {
        var item = new ModInstanceItem(
            new ModInstance { InstanceId = "i", DisplayName = "P", FullModVersion = "1", AmongVersion = "2026.11.20" },
            null, 0, false);
        var refreshedRow = new ModInstanceItem(
            new ModInstance { InstanceId = "i", DisplayName = "P", FullModVersion = "1", AmongVersion = "2026.11.20" },
            null, 0, false);
        var target = new SUSModder.ViewModels.Helpers.PackOperationTarget(item);

        // Ten sam klucz dla wiersza podmienionego przez odświeżenie listy: rezerwacja dalej blokuje.
        Assert.Equal(target.Key, new SUSModder.ViewModels.Helpers.PackOperationTarget(refreshedRow).Key);
        Assert.StartsWith("pack:", target.Key);

        item.IsRepairing = true;
        Assert.True(target.IsBusy);
        item.IsRepairing = false;

        item.Progress = 40;
        item.StatusMessage = "x";
        target.SetBusy(true, true);
        Assert.True(item.IsBusy);
        target.SetBusy(false, false);
        Assert.False(item.IsBusy);
        Assert.Equal(0, item.Progress);
        Assert.Equal(string.Empty, item.StatusMessage);
    }

    [Fact]
    public void ModAdapterUsesTheSameKeyAsUpdateReservationAndResetsProgress()
    {
        var mod = new ModItem { Name = "Town of Us" };
        var target = new SUSModder.ViewModels.Helpers.ModItemOperationTarget(mod);

        Assert.Equal("Town of Us", target.Key); // ten sam klucz w aktualizacji (UpdateSingleModWithDialogAsync)

        target.SetBusy(true, false);
        Assert.True(mod.IsInstalling);
        Assert.False(mod.ShowProgress);

        mod.ShowProgress = true;
        mod.InstallProgress = 50;
        mod.InstallStatusMessage = "x";
        mod.DownloadSpeed = "1 MB/s";
        target.SetBusy(false, false);
        Assert.False(mod.IsInstalling);
        Assert.False(mod.ShowProgress);
        Assert.Equal(0, mod.InstallProgress);
        Assert.Equal(string.Empty, mod.InstallStatusMessage);
        Assert.Null(mod.DownloadSpeed);
    }

    [Fact]
    public void PackLaunchUsesSharedSUStatsChoiceSoCancelKeepsApiSet()
    {
        var launch = Method(Source("ModInstances"), "private async Task LaunchPackInstanceCoreAsync");

        Assert.Contains("SUStatsLaunchChoice.ApplyAsync(", launch);
        Assert.DoesNotContain("RemoveApiSetFileIfExists(modConfig);\n            if (statsChoice == null)", launch.Replace("\r\n", "\n"));
    }

    [Fact]
    public void PackIsFileOperationRunningCoversBusyAndRepair()
    {
        var item = new ModInstanceItem(
            new ModInstance { InstanceId = "i", DisplayName = "P", FullModVersion = "1", AmongVersion = "2026.11.20" },
            null, 0, false);

        Assert.False(item.IsFileOperationRunning);
        item.IsBusy = true;
        Assert.True(item.IsFileOperationRunning);
        item.IsBusy = false;
        item.IsRepairing = true;
        Assert.True(item.IsFileOperationRunning);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
