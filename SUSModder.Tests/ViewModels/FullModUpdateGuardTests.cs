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
        // Blokada aktualizacji zdjęta: ochronę zapewnia transakcja z kopią zapasową, dowód własności
        // i wiązanie celu instalatora (PreparedInstallTarget), a nie wyłączona funkcja.
        Assert.DoesNotContain("BlockInstalledModUpdate", manual);

        var shared = Source("MainWindowViewModel.Updates.cs");
        Assert.DoesNotContain("BlockInstalledModUpdate", shared);
        shared = shared[shared.IndexOf("private async Task<bool> UpdateSingleModWithDialogAsync(", StringComparison.Ordinal)..];
        Assert.DoesNotContain("if (!string.IsNullOrEmpty(previousCard.InstallPath))", shared);
        // EnterInstallation/ExitInstallation rejestrują instalację także w InstallActivity.
        Assert.Contains("EnterInstallation()", shared);
        Assert.Contains("ExitInstallation()", shared);
        Assert.Contains("InstallActivity.IsBusy", Source("AppSettingsViewModel.cs"));
        Assert.Contains("new ModInstallTransaction.ExpectedOwner(modItem.Id, modItem.Name)", shared);
        Assert.Contains(".RunAsync(target,", shared);
        var capture = shared.IndexOf("CaptureFromInstallationMapAsync", StringComparison.Ordinal);
        var transaction = shared.IndexOf(".RunAsync(target,", StringComparison.Ordinal);
        Assert.True(capture >= 0 && transaction > capture);
        // Niezmiennik SUS-20: cel zwalidowany i zbackupowany przez transakcję musi być dowiązany do obu
        // instalatorów, zanim cokolwiek policzą i skasują. Bez tego instalator liczy katalog osobno
        // (globalny PathSettings.ModsInstallPath + modConfig) i mógłby usunąć dane, których transakcja
        // nigdy nie widziała, a mimo to zaraportować sukces.
        var steamBinding = shared.IndexOf("modManager.PreparedInstallTarget = target;", StringComparison.Ordinal);
        var epicBinding = shared.IndexOf("epicManager.PreparedInstallTarget = target;", StringComparison.Ordinal);
        var epicInstall = shared.IndexOf("ModifyEpicAsync(updatedConfig)", StringComparison.Ordinal);
        Assert.True(steamBinding >= 0 && steamBinding < transaction);
        Assert.True(epicBinding >= 0 && epicInstall > epicBinding);
        // Odmowa straży musi być rozpoznawalna w UI i mieć własny zlokalizowany komunikat:
        // Core zwraca kod, nie prozę, bo ogólny „spróbuj ponownie" wysłałby użytkownika w pętlę.
        Assert.Contains("installFailureCode = epicManager.LastFailureCode;", shared);
        Assert.Contains("installFailureCode = installResult.ErrorCode;", shared);
        Assert.Contains("Updates.TargetMismatch", shared);
        // Niezmiennik: między zapisem nowej konfiguracji a transakcją nie wolno wyzerować InstallPath,
        // bo resolver Epic policzyłby katalog domyślny zamiast zapisanego i transakcja chroniłaby inny
        // katalog niż kasowany. Sprawdzenie zawężone do tego fragmentu — w ścieżce przywracania stanu
        // zerowanie InstallPath jest poprawne, więc test całego pliku dawałby fałszywe alarmy.
        var configWrite = shared.IndexOf("UpdateSingleModConfigAsync", StringComparison.Ordinal);
        Assert.True(configWrite >= 0 && transaction > configWrite);
        var between = shared[configWrite..transaction];
        Assert.DoesNotContain("InstallPath = string.Empty", between);
        Assert.DoesNotContain("InstallPath = \"\"", between);
        // SUS-66: cofnięcie konfiguracji tylko na aktualnym wierszu i tylko pól tej próby; zapis całego
        // wiersza sprzed próby nadpisałby dane katalogu zapisane w tym czasie przez synchronizację.
        Assert.Contains("ConfigManager.UpdateMods(rows => FailedUpdateConfigRollback.Revert(", shared);
        Assert.Contains("previousInstallRestored: !dataAtRisk", shared);
        Assert.DoesNotContain("SaveAllMods", shared[..shared.IndexOf("private void UpdateModProgress(", StringComparison.Ordinal)]);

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
        // Klucz komunikatu o wyłączonej aktualizacji musi zniknąć razem z blokadą, żeby nie zostawić martwego wpisu.
        foreach (var locale in new[] { "pl.json", "en.json" })
            Assert.DoesNotContain("FullModTemporarilyUnavailable", File.ReadAllText(Path.Combine(directory!.FullName, "SUSModder", "Localization", locale)));
    }
}
