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
        File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", $"MainWindowViewModel.{part}.cs"));

    private static string Method(string source, string signature)
    {
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Brak metody {signature}");
        var next = source.IndexOf("\n        private ", start + signature.Length, StringComparison.Ordinal);
        return next < 0 ? source[start..] : source[start..next];
    }

    [Fact]
    public void SingleUninstallTakesTheModReservationBeforeAnyWork()
    {
        var uninstall = Method(Source("ModOperations"), "private async void Uninstall()");

        var begin = uninstall.IndexOf("_modReservations.TryBegin(currentSelectedMod.Name, currentSelectedMod.IsInstalling)", StringComparison.Ordinal);
        Assert.True(begin >= 0);
        Assert.True(begin < uninstall.IndexOf("try\n", StringComparison.Ordinal) || begin < uninstall.IndexOf("try\r\n", StringComparison.Ordinal));
        Assert.Contains("ModOperations.ModBusy", uninstall[begin..]);
        Assert.True(uninstall.LastIndexOf("ReleaseModOperation(currentSelectedMod.Name);", StringComparison.Ordinal) > uninstall.IndexOf("finally", StringComparison.Ordinal));
    }

    [Fact]
    public void LaunchTakesTheReservationAndReleasesItOnEveryExit()
    {
        var launch = Method(Source("GameLaunch"), "private async Task ContinueLaunchAsync");

        var begin = launch.IndexOf("_modReservations.TryBegin(currentSelectedMod.Name, currentSelectedMod.IsInstalling)", StringComparison.Ordinal);
        Assert.True(begin >= 0);
        // Odmowa przed jakąkolwiek zmianą flag karty: finally nie zgasi cudzej flagi.
        Assert.True(begin < launch.IndexOf("currentSelectedMod.IsInstalling = true;", StringComparison.Ordinal));
        // Decyzja SUStats jest wewnątrz try, więc wyjątek ani anulowanie nie zostawią rezerwacji.
        Assert.True(launch.IndexOf("try\n", StringComparison.Ordinal) < launch.IndexOf("HandleSUStatsChoice(modConfig)", StringComparison.Ordinal));
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(launch, @"ReleaseModOperation\(").Count);
        Assert.True(launch.IndexOf("ReleaseModOperation(", StringComparison.Ordinal) > launch.IndexOf("finally", StringComparison.Ordinal));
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
        // Zajętość ustawiana na czas operacji, więc aktualizacja też ją widzi.
        Assert.Contains("pack.IsBusy = true;", method);
        Assert.Contains("pack.IsBusy = false;", method);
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
