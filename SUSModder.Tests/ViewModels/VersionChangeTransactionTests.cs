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
    public void VersionChangePreservesDllAddonsOrKeepsPreviousCopy()
    {
        // SUS-67: transakcja zastępuje cały katalog, a instalator zapisuje mapę bez dodatków DLL.
        var source = Source("MainWindowViewModel.ModOperations.cs");
        var method = Slice(source, "private async Task InstallSpecificVersionAsync(", "private string InstallTransactionFailureMessage(");

        var capture = method.IndexOf("CaptureFromInstallationMapAsync(", StringComparison.Ordinal);
        var run = method.IndexOf(".RunAsync(target,", StringComparison.Ordinal);
        var restore = method.IndexOf("RestoreToFullModAsync(installedConfig, addonSnapshot, platform)", StringComparison.Ordinal);
        Assert.True(capture >= 0 && capture < run, "Dodatki trzeba odczytać przed przeniesieniem katalogu do kopii");
        Assert.True(restore > run, "Dodatki trzeba odtworzyć wewnątrz transakcji");
        Assert.Contains("keepPreviousCopy = restoreResult.HasProblems;", method);
        Assert.Contains("keepBackupOnSuccess: () => keepPreviousCopy", method);
        Assert.Contains("ModOperations.VersionChangeAddonsKept", method);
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

    [Theory]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData(" ")]
    [InlineData("steam-epic")]
    [InlineData("steam2")]
    public void UnknownPlatform_IsRefusedInsteadOfChoosingSteam(string platform)
    {
        var config = new ModConfiguration { ModName = "Mod", InstallPath = Path.Combine(_root, "Epic", "AmongUs") };

        // SUS-44: brak lub nieznany tryb nie może po cichu wybrać Steam i zastąpić złego folderu.
        Assert.Throws<InvalidOperationException>(() => ModInstallTargetResolver.Resolve(platform, config));
        Assert.Null(ModInstallTargetResolver.TryNormalizePlatform(platform));
    }

    [Fact]
    public void NullPlatform_IsRefused()
    {
        var config = new ModConfiguration { ModName = "Mod", InstallPath = Path.Combine(_root, "Epic", "AmongUs") };

        Assert.Throws<InvalidOperationException>(() => ModInstallTargetResolver.Resolve(null!, config));
        Assert.Null(ModInstallTargetResolver.TryNormalizePlatform(null));
    }

    [Theory]
    [InlineData("steam", "steam")]
    [InlineData("Steam", "steam")]
    [InlineData("EPIC", "epic")]
    [InlineData(" epic ", "epic")]
    public void PlatformModesAreAcceptedInAnyLetterCase(string raw, string expected)
    {
        Assert.Equal(expected, ModInstallTargetResolver.TryNormalizePlatform(raw));
        Assert.Equal(expected, ModInstallTargetResolver.ReadPlatform(() => raw));
    }

    [Fact]
    public void UnreadablePlatformSettingsAreRefusedWithoutReplacingTheError()
    {
        var thrown = new IOException("real path leaked");

        // Wyjątek odczytu ustawień nie może zostać zamieniony na domyślny Steam; wołający go loguje
        // i pokazuje neutralny komunikat, więc surowy wyjątek nie trafia do UI.
        var ex = Assert.Throws<IOException>(() => ModInstallTargetResolver.ReadPlatform(() => throw thrown));
        Assert.Same(thrown, ex);
    }

    [Theory]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData(" ")]
    public void MissingOrUnknownPlatformModeIsRefusedWithValidationError(string raw)
    {
        // Błąd walidacji (InvalidOperationException) też jest wyjątkiem od ReadPlatform: oba wołające
        // miejsca łapią każdy wyjątek, żeby odmówić przed jakimkolwiek zapisem (SUS-44).
        Assert.Throws<InvalidOperationException>(() => ModInstallTargetResolver.ReadPlatform(() => raw));
        Assert.Throws<InvalidOperationException>(() => ModInstallTargetResolver.ReadPlatform(() => null));
    }

    private static string Method(string file, string start, string end) =>
        Slice(Source(file), start, end);

    [Fact]
    public void UpdateRefusesUnreadablePlatformThroughFailAsyncWithoutOwnModal()
    {
        var method = Method("MainWindowViewModel.Updates.cs",
            "private async Task<bool> UpdateSingleModWithDialogAsync(", "private void UpdateModProgress(");

        var read = method.IndexOf("ModInstallTargetResolver.ReadPlatform(", StringComparison.Ordinal);
        int touched = method.IndexOf("configTouched = true;", StringComparison.Ordinal);
        int save = method.IndexOf("UpdateSingleModConfigAsync(updatedModConfig)", StringComparison.Ordinal);
        int run = method.IndexOf(".RunAsync(target,", StringComparison.Ordinal);

        Assert.True(read >= 0, "Aktualizacja musi sprawdzić platformę");
        Assert.True(read < touched, "Sprawdzenie platformy przed zmianą konfiguracji");
        Assert.True(read < save, "Sprawdzenie platformy przed zapisem konfiguracji");
        Assert.True(read < run, "Sprawdzenie platformy przed transakcją");
        Assert.Contains("Updates.PlatformUnknown", method);

        // Odmowa idzie przez istniejący FailAsync: zapisuje powód dla podsumowania (_updateFailureDetails)
        // i woła onFailure. Bez własnego modala, żeby przepływ zbiorczy/cichy nie dostał okienka na każdy mod.
        int fail = method.IndexOf("await FailAsync(_localizationService.Get(\"Updates.PlatformUnknown\"));", StringComparison.Ordinal);
        Assert.True(fail > read && fail < touched,
            "Odmowa platformy musi iść przez FailAsync przed zapisem konfiguracji");
        Assert.DoesNotContain("ShowPostInstallFailureFlowAsync", method);
        // Sprzątanie (rezerwacja, licznik, karta) przy każdym wyjściu robi runner (SUS-49 etap 4).
        Assert.Contains("await Operations.RunAsync(new ModItemOperationTarget(modItem)", method);
        // Platforma czytana bezpośrednio z ustawień, wzorem ścieżki aktualizacji: DeterminePlatform
        // połyka błąd odczytu i zwraca steam, więc nie wolno go tu użyć (SUS-44).
        Assert.Contains("_userSettingsService.LoadUserSettings().Mode", method);
        Assert.DoesNotContain("DeterminePlatform", method);
        // Platforma nie może być czytana drugi raz po walidacji (między walidacją i transakcją).
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(
            method, @"LoadUserSettings\(\)").Count);
    }

    [Fact]
    public void VersionChangeRefusesUnknownPlatformBeforeTargetAndStillShowsFailureFlow()
    {
        var method = Method("MainWindowViewModel.ModOperations.cs",
            "private async Task InstallSpecificVersionAsync(", "private string InstallTransactionFailureMessage(");

        var read = method.IndexOf("ModInstallTargetResolver.ReadPlatform(", StringComparison.Ordinal);
        int resolve = method.IndexOf("ModInstallTargetResolver.Resolve(platform, tempModConfig)", StringComparison.Ordinal);
        int run = method.IndexOf(".RunAsync(target,", StringComparison.Ordinal);
        // SUS-49: sprzątanie (flaga, rezerwacja, licznik) robi OperationRunner; flow błędu idzie po jego powrocie.
        int finallyIndex = method.IndexOf("if (outcome == OperationOutcome.Busy)", StringComparison.Ordinal);
        int failureFlow = method.IndexOf("await ShowPostInstallFailureFlowAsync(modItem, installResult,", StringComparison.Ordinal);

        Assert.True(read >= 0, "Zmiana wersji musi sprawdzić platformę");
        Assert.True(read < resolve, "Sprawdzenie platformy przed wyliczeniem celu");
        Assert.True(resolve < run, "Cel przed transakcją");
        Assert.Contains("Updates.PlatformUnknown", method);
        Assert.Contains("await Operations.RunAsync(new ModItemOperationTarget(modItem)", method);
        Assert.Contains("CountsAsInstallation = true", method);
        // Czytamy ustawienia bezpośrednio (nie przez DeterminePlatform, który maskuje błąd jako steam)
        // i tylko raz — dokładnie ta sprawdzona wartość trafia dalej.
        Assert.Contains("_userSettingsService.LoadUserSettings().Mode", method);
        Assert.DoesNotContain("DeterminePlatform", method);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(
            method, @"LoadUserSettings\(\)").Count);
        // Z celu nie liczymy już Steam po cichu: ta sama sprawdzona wartość trafia do Resolve i transakcji.
        Assert.Contains("ModInstallTargetResolver.Resolve(platform, tempModConfig)", method);
        Assert.Contains("platform.Equals(\"epic\", StringComparison.OrdinalIgnoreCase)", method);

        // Odmowa NIE może kończyć się return w catch: C# wykonałby finally, ale pominął flow błędu po nim,
        // więc błąd nigdy nie dotarłby do użytkownika. Catch tylko zapisuje installResult, cel i transakcja
        // są pomijane strażnikiem, a wspólny flow po finally dalej się uruchamia.
        int platformCatch = method.IndexOf("[InstallSpecificVersion] Platform settings read failed", StringComparison.Ordinal);
        Assert.True(platformCatch > read, "Brak obsługi błędu odczytu platformy");
        var catchBlock = method[platformCatch..method.IndexOf("if (platform is null)", platformCatch, StringComparison.Ordinal)];
        Assert.DoesNotContain("return", catchBlock);
        // A guard skips the target/transaction when the platform is unknown; failure flow is after finally.
        Assert.Contains("if (platform is null)", method);
        Assert.True(failureFlow > finallyIndex, "Flow błędu musi być PO finally, nie w catch");
        Assert.DoesNotContain("ShowPostInstallFailureFlowAsync(str", method);

        // No silent write for an unknown platform: Resolve/transaction live in the else branch only.
        int guard = method.IndexOf("if (platform is null)", StringComparison.Ordinal);
        Assert.True(guard < resolve && resolve < failureFlow, "Nieznana platforma nie może dojść do celu");
    }

    [Fact]
    public void FreshInstallRefusesUnreadableOrUnknownPlatformBeforeChoosingInstaller()
    {
        // Świeża instalacja też nie może zamienić błędu odczytu/nieznanego Mode na Steam (SUS-44):
        // DeterminePlatform łapie wyjątek i zwraca "steam", więc wybór instalatora musiałby trafić
        // w cudzy folder. Asercje na źródle, bo MainWindowViewModel nie jest konstruowalny w testach.
        var method = Method("MainWindowViewModel.ModOperations.cs",
            "internal async Task<bool> InstallModItemAsync(", "private async Task InstallWithVersionSelection(");

        var read = method.IndexOf("ModInstallTargetResolver.ReadPlatform(", StringComparison.Ordinal);
        int choose = method.IndexOf("if (platform.Equals(\"epic\", StringComparison.OrdinalIgnoreCase))", StringComparison.Ordinal);
        int epic = method.IndexOf("await InstallEpicModAsync(currentSelectedMod", StringComparison.Ordinal);
        int steam = method.IndexOf("await InstallSteamModAsync(currentSelectedMod", StringComparison.Ordinal);
        int vt = method.IndexOf("currentSelectedMod.IsVtRisky", StringComparison.Ordinal);
        // SUS-49: sprzątanie robi OperationRunner; flow błędu idzie po jego powrocie.
        int finallyIndex = method.IndexOf("if (outcome is OperationOutcome.Busy or OperationOutcome.Cancelled)", StringComparison.Ordinal);
        int failureFlow = method.IndexOf("await ShowPostInstallFailureFlowAsync(currentSelectedMod, installResult,", StringComparison.Ordinal);

        // Platforma czytana dokładnie raz, względem ustawień sprawdzanych tą samą walidacją co aktualizacja.
        Assert.True(read >= 0, "Świeża instalacja musi sprawdzić platformę");
        Assert.Contains("_userSettingsService.LoadUserSettings().Mode", method);
        Assert.DoesNotContain("DeterminePlatform", method);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(
            method, @"LoadUserSettings\(\)").Count);
        Assert.True(read < choose && read < epic && read < steam, "Sprawdzenie platformy przed wyborem instalatora");

        // Błąd odczytu i nieznana wartość kończą się tym samym neutralnym komunikatem, bez instalatora.
        Assert.Contains("Updates.PlatformUnknown", method);
        int unknownBranch = method.IndexOf("if (platform is null)", StringComparison.Ordinal);
        Assert.True(unknownBranch > read, "Brak gałęzi odmowy dla nieznanej platformy");
        Assert.True(unknownBranch < epic && unknownBranch < steam, "Odmowa przed którymkolem instalatorem");
        // Bramka VirusTotal też tylko przy poprawnej platformie (nic nie zmienia na dysku bez decyzji użytkownika).
        Assert.True(unknownBranch < vt, "Bramka VirusTotal nie może odpalić bez znanej platformy");

        // Odmowa nie może kończyć catch przez return: pominęłaby finally i flow błędu.
        int catchAt = method.IndexOf("Platform settings read failed", StringComparison.Ordinal);
        Assert.True(catchAt > read, "Brak obsługi błędu odczytu platformy");
        var catchBlock = method[catchAt..method.IndexOf("if (platform is null)", catchAt, StringComparison.Ordinal)];
        Assert.DoesNotContain("return", catchBlock);
        Assert.Contains("ModInstallResult.Failed(", catchBlock);

        // Istniejące sprzątanie i komunikacja porażki nietknięte, a komunikat idzie PO finally.
        Assert.True(finallyIndex > 0 && failureFlow > finallyIndex, "Flow błędu musi być PO sprzątaniu, nie w catch");
        Assert.Contains("CountsAsInstallation = true", method);
        Assert.DoesNotContain("ShowPostInstallFailureFlowAsync(str", method);
    }

    [Fact]
    public void SteamTargetIgnoresSavedPathBecauseTheInstallerIgnoresIt()
    {
        var config = new ModConfiguration { ModName = "Inny Mod", InstallPath = Path.Combine(_root, "gdzies indziej") };
        Assert.Equal(ModManager.ResolveDefaultInstallDirectory("Inny Mod"), ModInstallTargetResolver.Resolve("steam", config));
    }
}
