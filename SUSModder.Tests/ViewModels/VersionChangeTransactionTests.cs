using System;
using System.IO;
using SUSModder.Core.Configuration;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Utilities;
using SUSModder.Services;
using Xunit;

namespace SUSModder.Tests.ViewModels;

// Testy ustawiają globalny PathSettings.ModsInstallPath, więc nie mogą biec równolegle z innymi.
[CollectionDefinition("Version change target", DisableParallelization = true)]
public sealed class VersionChangeTargetCollection;

/// <summary>
/// SUS-58: zmiana wersji moda na inną (starszą / betę) nie może kasować folderu bez kopii zapasowej.
/// Ta ścieżka musi mieć dokładnie te same trzy ochrony co aktualizacja (SUS-20): transakcję z kopią,
/// dowód własności katalogu i wiązanie celu instalatora (PreparedInstallTarget).
/// MainWindowViewModel nie jest konstruowalny w testach, więc ochrona ścieżki jest asercjami na źródle
/// (konwencja FullModUpdateGuardTests); sam cel instalacji jest liczony na prawdziwych katalogach.
/// </summary>
[Collection("Version change target")]
public sealed class VersionChangeTransactionTests : IDisposable
{
    private readonly string _root;

    public VersionChangeTransactionTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "SUSModder.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        // Ścieżka modów jest statyczna; bez własnej wartości test sięgnąłby do %APPDATA% użytkownika.
        PathSettings.SetCustomPath(_root);
    }

    public void Dispose()
    {
        PathSettings.RefreshSettings();
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }

    private static string Source(string file) =>
        File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", file));

    /// <summary>Fragment od początku metody do jej końca (następna metoda w pliku jako punkt odcięcia).</summary>
    private static string Slice(string source, string start, string end)
    {
        var from = source.IndexOf(start, StringComparison.Ordinal);
        var to = source.IndexOf(end, from, StringComparison.Ordinal);
        Assert.True(from >= 0 && to > from, $"Nie znaleziono zakresu {start} .. {end}");
        return source[from..to];
    }

    [Fact]
    public void VersionChangeRunsInsideInstallTransactionWithOwnershipProof()
    {
        var source = Source("MainWindowViewModel.ModOperations.cs");
        var method = Slice(source, "private async Task InstallSpecificVersionAsync(", "private string InstallTransactionFailureMessage(");

        var target = method.IndexOf("ModInstallTargetResolver.Resolve(platform, tempModConfig)", StringComparison.Ordinal);
        var run = method.IndexOf(".RunAsync(target,", StringComparison.Ordinal);
        var owner = method.IndexOf("new ModInstallTransaction.ExpectedOwner(modItem.Id, modItem.Name)", StringComparison.Ordinal);
        Assert.True(target >= 0 && target < run, "Cel musi być policzony przed transakcją");
        Assert.True(owner > run, "Dowód własności musi trafić do RunAsync");

        // Instalator wywołany wewnątrz transakcji, a nie obok niej — inaczej kasuje folder bez kopii.
        var epic = method.IndexOf("InstallEpicModAsync(modItem, tempModConfig, target)", StringComparison.Ordinal);
        var steam = method.IndexOf("InstallSteamModAsync(modItem, tempModConfig, allConfigs, target)", StringComparison.Ordinal);
        Assert.True(epic > run && steam > run && steam < owner, "Oba instalatory muszą dostać cel z transakcji");

        // Sukces liczy się od wyniku transakcji, nie od deklaracji instalatora.
        Assert.Contains("transaction.Outcome == ModInstallTransaction.Outcome.Success", method);
        Assert.Contains("installFailureCode = installed.ErrorCode;", method);
    }

    [Fact]
    public void VersionChangeKeepsRecordedInstallPath()
    {
        var source = Source("MainWindowViewModel.ModOperations.cs");
        var specific = Slice(source, "private async Task InstallSpecificVersionAsync(", "private string InstallTransactionFailureMessage(");
        Assert.Contains("InstallPath = modConfig.InstallPath", specific);

        // Reinstalacja z domyślnego przycisku też nie może gubić zapisanego folderu.
        var defaultRelease = Slice(source,
            "private static ModConfiguration ResolveDefaultStableRelease(ModConfiguration modConfig)",
            "private async Task<ModInstallResult> InstallEpicModAsync(");
        Assert.Contains("InstallPath = modConfig.InstallPath", defaultRelease);
    }

    [Fact]
    public void BothInstallersAreBoundToThePreparedTargetBeforeTheyClean()
    {
        var source = Source("MainWindowViewModel.ModOperations.cs");

        var epic = Slice(source, "private async Task<ModInstallResult> InstallEpicModAsync(", "private string? MapDownloadVerificationMessage(");
        var binding = epic.IndexOf("epicManager.PreparedInstallTarget = preparedTarget;", StringComparison.Ordinal);
        var install = epic.IndexOf("epicManager.ModifyEpicAsync(modConfig)", StringComparison.Ordinal);
        Assert.True(binding >= 0 && binding < install, "Epic musi dostać cel przed czyszczeniem katalogu");
        // Kod błędu straży celu musi dojąć do UI, inaczej odmowa wygląda jak zwykła awaria.
        Assert.Contains("epicManager.LastFailureCode)", epic);
        Assert.Contains("preparedTarget = null", epic);

        var steam = Slice(source, "private async Task<ModInstallResult> InstallSteamModAsync(", "private async Task<ModVersionHistory?> ShowVersionSelectionModalAsync(");
        var steamBinding = steam.IndexOf("modManager.PreparedInstallTarget = preparedTarget;", StringComparison.Ordinal);
        var steamInstall = steam.IndexOf("modManager.ModifyAsync(", StringComparison.Ordinal);
        Assert.True(steamBinding >= 0 && steamBinding < steamInstall, "Steam musi dostać cel przed czyszczeniem katalogu");
        Assert.Contains("result.ErrorCode", steam);
    }

    [Fact]
    public void TransactionOutcomesHavePlainPolishFreeMessages()
    {
        var source = Source("MainWindowViewModel.ModOperations.cs");
        var mapping = Slice(source, "private string InstallTransactionFailureMessage(", "private async Task<ModInstallResult> InstallEpicModAsync(");

        // Każde zakończenie transakcji ma własne zdanie; ścieżka tylko jako argument, nie w zdaniu głównym.
        foreach (var key in new[]
                 {
                     "Updates.TransactionPartial", "Updates.TransactionNotOwned", "Updates.TransactionBlockedBackup",
                     "Updates.TransactionBlocked", "Updates.TargetMismatch", "Updates.TransactionRolledBack"
                 })
            Assert.Contains(key, mapping);

        Assert.Contains("ModInstallTransaction.Outcome.RollbackPartial", mapping);
        Assert.Contains("mod_target_not_owned", mapping);
        Assert.Contains("mod_backup_failed", mapping);

        // Odmowa straży celu musi być rozpoznawalna także poza mapowaniem wyniku transakcji.
        var map = Slice(source, "private string? MapDownloadVerificationMessage(", "private async Task<ModInstallResult> InstallSteamModAsync(");
        Assert.Contains("DownloadVerificationCodes.TargetMismatch =>", map);
        Assert.Contains("_localizationService.Get(\"Updates.TargetMismatch\")", map);
        Assert.Contains("DownloadVerificationCodes.TargetUndeclared =>", map);
        Assert.Contains("_localizationService.Get(\"Updates.TargetUndeclared\")", map);
    }

    [Fact]
    public void InstallTargetPatternExistsInOnePlaceOnly()
    {
        var updates = Source("MainWindowViewModel.Updates.cs");
        Assert.Contains("string target = ModInstallTargetResolver.Resolve(platform, updatedConfig);", updates);
        // Bez dwóch kopii wzoru: gdy jedna się rozejdzie, transakcja chroni inny folder niż kasowany.
        Assert.DoesNotContain("EpicInstallPathResolver.GetBaseInstallDirectory", updates);
        Assert.DoesNotContain("ModManager.ResolveDefaultInstallDirectory", updates);
    }

    [Fact]
    public void EpicTargetIsTheFolderTheEpicInstallerItselfComputes()
    {
        var saved = Path.Combine(_root, "Moje Mody");
        var config = new ModConfiguration { ModName = "Moje Mody", InstallPath = saved };

        // Ten sam wzór co w ścieżce aktualizacji: katalogiem czyszczonym przez instalator Epic jest
        // podfolder AmongUs, a nie folder moda.
        var expected = Path.GetDirectoryName(EpicInstallPathResolver.GetExpectedGameExePath(
            EpicInstallPathResolver.GetBaseInstallDirectory(saved, PathSettings.ModsInstallPath, config.ModName)))!;

        Assert.Equal(Path.Combine(saved, "AmongUs"), expected);
        Assert.Equal(expected, ModInstallTargetResolver.Resolve("epic", config));
        Assert.Equal(expected, ModInstallTargetResolver.Resolve("Epic", config));
    }

    [Fact]
    public void EpicTargetNormalisesSavedAmongUsSubfolder()
    {
        var config = new ModConfiguration
        {
            ModName = "Mod",
            InstallPath = Path.Combine(_root, "Mod", "AmongUs") + Path.DirectorySeparatorChar
        };
        Assert.Equal(Path.Combine(_root, "Mod", "AmongUs"), ModInstallTargetResolver.Resolve("epic", config));
    }

    [Fact]
    public void TargetFallsBackToModsFolderDefaultWhenNothingSaved()
    {
        var config = new ModConfiguration { ModName = "Nowy Mod" };
        Assert.Equal(Path.Combine(_root, "Nowy Mod"), ModInstallTargetResolver.Resolve("steam", config));
        Assert.Equal(Path.Combine(_root, "Nowy Mod", "AmongUs"), ModInstallTargetResolver.Resolve("epic", config));
    }

    [Fact]
    public void SteamTargetIgnoresSavedPathBecauseTheInstallerIgnoresIt()
    {
        var config = new ModConfiguration { ModName = "Inny Mod", InstallPath = Path.Combine(_root, "gdzies indziej") };
        Assert.Equal(ModManager.ResolveDefaultInstallDirectory("Inny Mod"), ModInstallTargetResolver.Resolve("steam", config));
    }
}
