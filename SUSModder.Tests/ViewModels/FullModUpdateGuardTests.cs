using System;
using System.IO;
using Xunit;

namespace SUSModder.Tests.ViewModels;

public sealed class FullModUpdateGuardTests
{
    private static string Source(string file)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "SUSModder.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory!.FullName, "SUSModder", "ViewModels", file));
    }

    [Fact]
    public void UpdatePathIsTransactionalAndUnguarded()
    {
        var manual = Source("MainWindowViewModel.ModOperations.cs");
        Assert.DoesNotContain("ReinstallModAsync", manual);
        Assert.DoesNotContain("Directory.Delete(", manual);
        Assert.DoesNotContain("BlockInstalledModUpdate", manual);

        var shared = Source("MainWindowViewModel.Updates.cs");
        Assert.DoesNotContain("BlockInstalledModUpdate", shared);
        shared = shared[shared.IndexOf("private async Task<bool> UpdateSingleModWithDialogAsync(", StringComparison.Ordinal)..];
        Assert.DoesNotContain("if (!string.IsNullOrEmpty(previousCard.InstallPath))", shared);
        Assert.Contains("InstallActivity.Enter()", shared);
        Assert.Contains("InstallActivity.Exit()", shared);
        Assert.Contains("InstallActivity.IsBusy", Source("AppSettingsViewModel.cs"));
        Assert.Contains("new ModInstallTransaction.ExpectedOwner(modItem.Id, modItem.Name)", shared);
        Assert.Contains(".RunAsync(target,", shared);
        var capture = shared.IndexOf("CaptureFromInstallationMapAsync", StringComparison.Ordinal);
        var transaction = shared.IndexOf(".RunAsync(target,", StringComparison.Ordinal);
        Assert.True(capture >= 0 && transaction > capture);
        // Niezmiennik: między zapisem nowej konfiguracji a transakcją nie wolno wyzerować InstallPath,
        // bo resolver Epic policzyłby katalog domyślny zamiast zapisanego i transakcja chroniłaby inny
        // katalog niż kasowany. Sprawdzenie zawężone do tego fragmentu — w ścieżce przywracania stanu
        // zerowanie InstallPath jest poprawne, więc test całego pliku dawałby fałszywe alarmy.
        var configWrite = shared.IndexOf("UpdateSingleModConfigAsync", StringComparison.Ordinal);
        Assert.True(configWrite >= 0 && transaction > configWrite);
        var between = shared[configWrite..transaction];
        Assert.DoesNotContain("InstallPath = string.Empty", between);
        Assert.DoesNotContain("InstallPath = \"\"", between);
        Assert.Contains("repo.SaveAllMods(new List<ModConfiguration> { entry })", shared);

    }

    [Fact]
    public void UpdateCallersAndStartupScanAreConnected()
    {
        var source = Source("MainWindowViewModel.Updates.cs");
        Assert.Contains("return await UpdateSingleModWithDialogAsync(", source);
        Assert.Contains("await UpdateSingleModWithDialogAsync(", Source("MainWindowViewModel.BulkOperations.cs"));
        Assert.Contains("FindOrphanedBackups", Source("MainWindowViewModel.Initialization.cs"));

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "SUSModder.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        foreach (var locale in new[] { "pl.json", "en.json" })
            Assert.DoesNotContain("FullModTemporarilyUnavailable", File.ReadAllText(Path.Combine(directory!.FullName, "SUSModder", "Localization", locale)));
    }
}
