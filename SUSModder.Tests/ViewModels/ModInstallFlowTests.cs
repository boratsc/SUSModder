using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using System.Reflection;
using Avalonia.Headless.XUnit;
using SUSModder.Core.Configuration;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Utilities;
using SUSModder.ViewModels;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// SUS-72: przepływy instalacji moda w MainWindowViewModel (bramki, wyniki, panele po instalacji, instalacja wybranej wersji
/// przez ModInstallTransaction). Instalator (ModManager) jest podmieniony na <see cref="FakeInstaller"/>, reszta prawdziwa.
/// Wszystko w katalogu tymczasowym testu; platforma "steam" ustawiona w bazie ustawień testu.
/// </summary>
[Collection(Headless.HeadlessUiCollection.Name)]
public sealed class ModInstallFlowTests : ModFlowTestBase
{
    private string DefaultDir => Path.Combine(ModsRoot, ModName);

    private async Task<(MainWindowViewModel Vm, ModItem Card)> OpenFreshAsync(string? mode = "steam", ModConfiguration? mod = null)
    {
        var vm = await OpenAsync(mode, mod ?? FullMod());
        return (vm, CardOf(vm));
    }

    // ---------- sukces ----------

    [AvaloniaFact]
    public async Task Success_InstallsModAndShowsSuccessPanel()
    {
        var (vm, card) = await OpenFreshAsync();

        var ok = await FinishAsync(vm.InstallModItemAsync(card));

        Assert.True(ok);
        var call = Assert.Single(Installer.Calls);
        Assert.Equal("1.0.0", call.Version);
        Assert.Null(call.PreparedTarget); // zwykła instalacja idzie bez transakcji, instalator liczy cel sam
        Assert.True(File.Exists(Path.Combine(DefaultDir, "mod.dll")));
        Assert.Equal(DefaultDir, Repo.Row().InstallPath);
        Assert.True(vm.IsPostInstallSuccessVisible);
        Assert.Equal(ModName, vm.PostInstallSuccessViewModel!.ModName);
        Assert.False(vm.IsPostInstallFailureVisible);
        Assert.Equal(ModName, vm.SelectedMod!.Name);
        Assert.Equal(DefaultDir, vm.SelectedMod.InstallPath);
        Assert.True(vm.IsModContentVisible);
        Assert.False(CardOf(vm).IsInstalling);
        Assert.Empty(ToastsStartingWith(vm, "Toast.ModInstalled")); // toast tylko, gdy panel jest wyłączony
    }

    [AvaloniaFact]
    public async Task Success_PersistsInstalledVersionStateInInstallationMap()
    {
        var (vm, card) = await OpenFreshAsync();

        await FinishAsync(vm.InstallModItemAsync(card));

        var map = await ReadMapAsync(DefaultDir);
        Assert.Equal("1.0.0", map!.ModVersion);
        Assert.False(map.DisableAutoUpdatePrompt);
        Assert.Null(map.PinnedInstallVersion);
        Assert.True(map.AutoUpdateEnabled);
        Assert.False(map.IsBeta);
    }

    [AvaloniaFact]
    public async Task Success_WithSuppressedPostInstallDialog_ShowsToastInsteadOfPanel()
    {
        var (vm, card) = await OpenFreshAsync();
        Installer.Behavior = async (cfg, all, prepared) =>
        {
            var result = await FakeInstaller.SucceedAsync(cfg, all, prepared);
            await InstallationMapManager.UpdateInstallationMapAsync(DefaultDir, map =>
            {
                map.FullMod!.DontShowPostInstallDialog = true;
                return true;
            });
            return result;
        };

        Assert.True(await FinishAsync(vm.InstallModItemAsync(card)));

        Assert.False(vm.IsPostInstallSuccessVisible);
        var toast = Assert.Single(ToastsStartingWith(vm, "Toast.ModInstalled|"));
        Assert.Equal($"Toast.ModInstalled|{ModName}", toast.Title);
        Assert.Equal("Toast.ModInstalledDesc|1.0.0", toast.Subtitle);
        Assert.Equal(ToastType.Success, toast.Type);
    }

    [AvaloniaFact]
    public async Task Success_ClosingPanelWithDontShowAgain_SavesFlagInMap()
    {
        var (vm, card) = await OpenFreshAsync();
        await FinishAsync(vm.InstallModItemAsync(card));

        vm.PostInstallSuccessViewModel!.DontShowAgain = true;
        await vm.PostInstallSuccessViewModel.DismissCommand.Execute().ToTask();

        Assert.False(vm.IsPostInstallSuccessVisible);
        Assert.Null(vm.PostInstallSuccessViewModel);
        Assert.True(vm.IsModContentVisible);
        // Zapis flagi biegnie w tle (fire-and-forget); odczyt asynchroniczny, bo blokowanie wątku UI zakleszcza ciągi dalsze.
        var saved = false;
        for (var i = 0; i < 500 && !saved; i++)
        {
            saved = (await ReadMapAsync(DefaultDir))!.DontShowPostInstallDialog;
            if (!saved) await Task.Delay(10);
        }
        Assert.True(saved);
    }

    [AvaloniaFact]
    public async Task QuickInstallCommand_SelectsTheModAndInstallsIt()
    {
        var (vm, card) = await OpenFreshAsync();
        Assert.Null(vm.SelectedMod);

        await FinishAsync(vm.QuickInstallCommand.Execute(card).ToTask());

        Assert.Single(Installer.Calls);
        Assert.Equal(ModName, vm.SelectedMod!.Name);
        Assert.True(vm.IsPostInstallSuccessVisible);
    }

    [AvaloniaFact]
    public async Task QuickInstallCommand_IgnoresCardThatIsAlreadyInstalling()
    {
        var (vm, card) = await OpenFreshAsync();
        card.IsInstalling = true;

        await FinishAsync(vm.QuickInstallCommand.Execute(card).ToTask());

        Assert.Empty(Installer.Calls);
        Assert.Empty(vm.ToastService.ActiveToasts); // bez komunikatu o zajętym modzie: to wczesne wyjście przed runnerem
        Assert.Null(vm.SelectedMod);
    }

    // ---------- porażka i mapowanie kodów błędu ----------

    [AvaloniaTheory]
    [InlineData(DownloadVerificationCodes.HashMismatch, "Security.DownloadHashMismatch")]
    [InlineData(DownloadVerificationCodes.HashMissing, "Security.DownloadHashMissing")]
    [InlineData(DownloadVerificationCodes.ToolHashMismatch, "Security.ToolHashMismatch")]
    [InlineData(DownloadVerificationCodes.ToolDownloadFailed, "Security.ToolDownloadFailed")]
    [InlineData(DownloadVerificationCodes.ArtifactVerificationFailed, "Security.ArtifactVerificationFailed")]
    [InlineData(DownloadVerificationCodes.TargetMismatch, "Updates.TargetMismatch")]
    [InlineData(DownloadVerificationCodes.TargetUndeclared, "Updates.TargetUndeclared")]
    public async Task Failure_MapsInstallerErrorCodeToLocalizedMessageInFailurePanel(string code, string expectedKey)
    {
        var (vm, card) = await OpenFreshAsync();
        Installer.FailWith("surowy komunikat instalatora", code);

        var ok = await FinishAsync(vm.InstallModItemAsync(card));

        Assert.False(ok);
        Assert.True(vm.IsPostInstallFailureVisible);
        Assert.Equal(expectedKey, vm.PostInstallFailureViewModel!.Message);
        Assert.Equal(ModName, vm.PostInstallFailureViewModel.ModName);
        Assert.False(vm.IsPostInstallSuccessVisible);
        Assert.True(string.IsNullOrEmpty(Repo.Row().InstallPath));
        Assert.False(CardOf(vm).IsInstalling);
    }

    [AvaloniaFact]
    public async Task Failure_UnknownCode_ShowsInstallerMessageAndItsLog()
    {
        var (vm, card) = await OpenFreshAsync();
        Installer.FailWith("disk full", "some_other_code");

        Assert.False(await FinishAsync(vm.InstallModItemAsync(card)));

        Assert.Equal("disk full", vm.PostInstallFailureViewModel!.Message);
        Assert.Contains("[FakeInstaller] TestMod 1.0.0", vm.PostInstallFailureViewModel.LogText);
    }

    [AvaloniaFact]
    public async Task Failure_WithoutInstallerMessage_FallsBackToGenericInstallFailed()
    {
        var (vm, card) = await OpenFreshAsync();
        Installer.Behavior = (_, _, _) => Task.FromResult(new ModInstallResult { Success = false });

        Assert.False(await FinishAsync(vm.InstallModItemAsync(card)));

        Assert.Equal("Dialogs.Error.InstallFailed", vm.PostInstallFailureViewModel!.Message);
    }

    [AvaloniaFact]
    public async Task Failure_InstallerThrows_ShowsGenericMessageAndKeepsExceptionOnlyInLog()
    {
        var (vm, card) = await OpenFreshAsync();
        Installer.Behavior = (_, _, _) => throw new InvalidOperationException("boom");

        Assert.False(await FinishAsync(vm.InstallModItemAsync(card)));

        Assert.Equal("Dialogs.Error.InstallFailed", vm.PostInstallFailureViewModel!.Message);
        Assert.Contains("Exception: boom", vm.PostInstallFailureViewModel.LogText);
        Assert.DoesNotContain("boom", vm.PostInstallFailureViewModel.Message);
        Assert.False(CardOf(vm).IsInstalling);
    }

    [AvaloniaFact]
    public async Task Failure_UnknownPlatform_RefusesBeforeTouchingAnything()
    {
        var (vm, card) = await OpenFreshAsync(mode: null);

        Assert.False(await FinishAsync(vm.InstallModItemAsync(card)));

        Assert.Empty(Installer.Calls);
        Assert.Equal("Updates.PlatformUnknown", vm.PostInstallFailureViewModel!.Message);
        Assert.False(Directory.Exists(DefaultDir));
    }

    [AvaloniaFact]
    public async Task Failure_ModMissingFromConfiguration_ShowsErrorDialogAndNoPanel()
    {
        var (vm, card) = await OpenFreshAsync();
        Repo.Remove(ModId);

        var run = vm.InstallModItemAsync(card);
        var dialog = await TakeDialogAsync(vm);

        Assert.False(await FinishAsync(run));
        Assert.Equal(("MainWindow.ErrorTitle", "ModOperations.ConfigNotFound"), dialog);
        Assert.Empty(Installer.Calls);
        Assert.False(vm.IsPostInstallFailureVisible);
        Assert.False(card.IsInstalling);
    }

    [AvaloniaFact]
    public async Task NewInstall_ClosesPanelsLeftByThePreviousAction()
    {
        var (vm, card) = await OpenFreshAsync();
        vm.IsPostInstallSuccessVisible = true;
        Installer.FailWith("x");

        await FinishAsync(vm.InstallModItemAsync(card));

        Assert.False(vm.IsPostInstallSuccessVisible);
        Assert.True(vm.IsPostInstallFailureVisible);
    }

    [AvaloniaFact]
    public async Task FailurePanel_Retry_RunsTheSameInstallAgainAndShowsSuccess()
    {
        var (vm, card) = await OpenFreshAsync();
        Installer.FailWith("tymczasowy błąd");
        await FinishAsync(vm.InstallModItemAsync(card));
        Installer.Behavior = null;

        _ = vm.PostInstallFailureViewModel!.RetryCommand.Execute().ToTask();
        await WaitUntilAsync(() => vm.IsPostInstallSuccessVisible, "panel sukcesu po ponowieniu");

        Assert.Equal(2, Installer.Calls.Count);
        Assert.False(vm.IsPostInstallFailureVisible);
        Assert.Equal(DefaultDir, Repo.Row().InstallPath);
    }

    [AvaloniaFact]
    public async Task FailurePanel_Close_HidesPanelAndShowsModContent()
    {
        var (vm, card) = await OpenFreshAsync();
        Installer.FailWith("x");
        await FinishAsync(vm.InstallModItemAsync(card));
        vm.IsModContentVisible = false;

        await vm.PostInstallFailureViewModel!.CloseCommand.Execute().ToTask();

        Assert.False(vm.IsPostInstallFailureVisible);
        Assert.Null(vm.PostInstallFailureViewModel);
        Assert.True(vm.IsModContentVisible);
    }

    // ---------- bramka VirusTotal ----------

    [AvaloniaTheory]
    [InlineData("malicious")]
    [InlineData("suspicious")]
    public async Task VtGate_RiskyMod_AsksForConfirmationAndDecliningInstallsNothing(string status)
    {
        var (vm, card) = await OpenFreshAsync();
        card.VtScanStatus = status;
        card.VtAiReviewSummary = "podejrzany kod";
        card.VtPermalink = "https://vt.test/report";

        var run = vm.InstallModItemAsync(card);
        var (title, message) = await TakeDialogAsync(vm, accept: false);

        Assert.False(await FinishAsync(run));
        Assert.Equal("SecurityScan.InstallWarningTitle", title);
        // Bramka składa komunikat przez string.Format(Get(klucz)), a fałszywa lokalizacja zwraca sam klucz bez miejsc na argumenty,
        // więc w teście widać tylko klucze kolejnych akapitów (nazwa moda, status i link wchodzą w prawdziwym tekście).
        Assert.StartsWith("SecurityScan.WarningIntro", message);
        Assert.Contains("SecurityScan.WarningStatus", message);
        Assert.Contains("SecurityScan.WarningAiReview", message);
        Assert.Contains("SecurityScan.WarningPermalink", message);
        Assert.Empty(Installer.Calls);
        Assert.False(vm.IsPostInstallSuccessVisible);
        Assert.False(vm.IsPostInstallFailureVisible);
        Assert.False(card.IsInstalling);
        Assert.False(Directory.Exists(DefaultDir));
    }

    [AvaloniaFact]
    public async Task VtGate_RiskyMod_AcceptingContinuesWithInstallation()
    {
        var (vm, card) = await OpenFreshAsync();
        card.VtScanStatus = "malicious";

        var run = vm.InstallModItemAsync(card);
        await TakeDialogAsync(vm, accept: true);

        Assert.True(await FinishAsync(run));
        Assert.Single(Installer.Calls);
        Assert.True(vm.IsPostInstallSuccessVisible);
    }

    [AvaloniaTheory]
    [InlineData("clean")]
    [InlineData("pending")]
    [InlineData(null)]
    public async Task VtGate_NotRiskyStatus_InstallsWithoutAsking(string? status)
    {
        var (vm, card) = await OpenFreshAsync();
        card.VtScanStatus = status;

        Assert.True(await FinishAsync(vm.InstallModItemAsync(card)));

        Assert.False(vm.IsInlineDialogVisible);
        Assert.Single(Installer.Calls);
    }

    // ---------- zajęty mod (SUS-49) ----------

    [AvaloniaFact]
    public async Task Busy_CardAlreadyInstalling_ShowsBusyToastAndDoesNotTouchTheCard()
    {
        var (vm, card) = await OpenFreshAsync();
        card.IsInstalling = true; // ktoś inny trzyma kartę

        Assert.False(await FinishAsync(vm.InstallModItemAsync(card)));

        var toast = Assert.Single(vm.ToastService.ActiveToasts);
        Assert.Equal("ModOperations.ModBusy", toast.Title);
        Assert.Equal(ToastType.Warning, toast.Type);
        Assert.Empty(Installer.Calls);
        Assert.True(card.IsInstalling); // cudzej flagi runner nie zdejmuje
        Assert.False(vm.IsPostInstallFailureVisible);
    }

    [AvaloniaFact]
    public async Task Busy_QueueMode_RefusesSilentlyWithoutToastOrPanel()
    {
        var (vm, card) = await OpenFreshAsync();
        card.IsInstalling = true;

        Assert.False(await FinishAsync(vm.InstallModItemAsync(card, showPostInstallFlow: false)));

        Assert.Empty(vm.ToastService.ActiveToasts);
        Assert.Empty(Installer.Calls);
    }

    [AvaloniaFact]
    public async Task Busy_SecondInstallWhileFirstRuns_IsRefusedAndFirstCompletes()
    {
        var (vm, card) = await OpenFreshAsync();
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Installer.Behavior = async (cfg, all, prepared) =>
        {
            await gate.Task;
            return await FakeInstaller.SucceedAsync(cfg, all, prepared);
        };

        var first = vm.InstallModItemAsync(card);
        await WaitUntilAsync(() => Installer.Calls.Count == 1, "start pierwszej instalacji");
        Assert.True(card.IsInstalling);

        Assert.False(await FinishAsync(vm.InstallModItemAsync(card)));
        Assert.Equal("ModOperations.ModBusy", Assert.Single(vm.ToastService.ActiveToasts).Title);
        Assert.Single(Installer.Calls);

        gate.SetResult(true);
        Assert.True(await FinishAsync(first));
        Assert.False(card.IsInstalling);
    }

    // ---------- tryb kolejki (bulk): bez paneli ----------

    [AvaloniaFact]
    public async Task QueueMode_Success_ReturnsTrueWithoutPanel()
    {
        var (vm, card) = await OpenFreshAsync();

        Assert.True(await FinishAsync(vm.InstallModItemAsync(card, showPostInstallFlow: false)));

        Assert.Single(Installer.Calls);
        Assert.False(vm.IsPostInstallSuccessVisible);
        Assert.Equal(DefaultDir, Repo.Row().InstallPath);
    }

    [AvaloniaFact]
    public async Task QueueMode_Failure_ReturnsFalseWithoutPanel()
    {
        var (vm, card) = await OpenFreshAsync();
        Installer.FailWith("x");

        Assert.False(await FinishAsync(vm.InstallModItemAsync(card, showPostInstallFlow: false)));

        Assert.False(vm.IsPostInstallFailureVisible);
        Assert.Null(vm.PostInstallFailureViewModel);
    }

    // ---------- wybór wydania (3.1-11) ----------

    private static ModConfiguration BetaCurrent(string? installPath, params ModRelease[] releases) => new()
    {
        Id = ModId, ModName = ModName, ModType = "full", ModVersion = "2.0.0-beta", IsBeta = true,
        LatestStableVersion = "1.0.0", InstallPath = installPath, AvailableReleases = releases.ToList()
    };

    [AvaloniaFact]
    public async Task DefaultInstall_WhenCatalogCurrentIsBeta_InstallsDeclaredStableRelease()
    {
        var custom = Path.Combine(Root, "custom-place");
        Directory.CreateDirectory(custom); // start biblioteki czyści InstallPath wskazujący nieistniejący katalog
        var (vm, card) = await OpenFreshAsync(mod: BetaCurrent(custom,
            new ModRelease { Version = "1.0.0", AmongVersion = "2024.1" },
            new ModRelease { Version = "2.0.0-beta", IsBeta = true }));

        await FinishAsync(vm.InstallModItemAsync(card));

        var call = Assert.Single(Installer.Calls);
        Assert.Equal("1.0.0", call.Version);
        Assert.False(call.IsBeta);
        Assert.Equal(custom, call.InstallPath); // InstallPath przeżywa wybór wydania, inaczej cel poszedłby na katalog domyślny
        Assert.Equal("1.0.0", (await ReadMapAsync(DefaultDir))!.ModVersion);
    }

    [AvaloniaFact]
    public async Task DefaultInstall_WhenNoStableReleaseKnown_InstallsCatalogCurrentVersionAsIs()
    {
        var (vm, card) = await OpenFreshAsync(mod: BetaCurrent(null,
            new ModRelease { Version = "2.0.0-beta", IsBeta = true }));

        await FinishAsync(vm.InstallModItemAsync(card));

        var call = Assert.Single(Installer.Calls);
        Assert.Equal("2.0.0-beta", call.Version);
        Assert.True(call.IsBeta);
        // BUG? Domyślna ścieżka zawsze zapisuje installedIsBeta:false, więc beta zainstalowana z braku stabilnego wydania
        // jest w mapie instalacji oznaczona jako stabilna (InstallSpecificVersion przekazuje selectedVersion.IsBeta).
        var map = await ReadMapAsync(DefaultDir);
        Assert.Equal("2.0.0-beta", map!.ModVersion);
        Assert.False(map.IsBeta);
    }

    // ---------- instalacja wybranej wersji (transakcja) ----------

    private static ModVersionHistory Version(string version, bool beta = false) =>
        new() { ModVersion = version, AmongVersion = "2024.1", IsBeta = beta };

    private Task InstallSpecificAsync(MainWindowViewModel vm, ModVersionHistory version, ModItem? card = null)
    {
        var all = Repo.GetAllMods();
        var method = typeof(MainWindowViewModel).GetMethod("InstallSpecificVersionAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        return (Task)method.Invoke(vm, new object[] { card ?? CardOf(vm), all.Single(), version, all })!;
    }

    private async Task<(MainWindowViewModel Vm, string Dir)> OpenInstalledAsync()
    {
        var dir = await InstallOnDiskAsync("2.0.0");
        var vm = await OpenAsync("steam", FullMod("2.0.0", dir));
        return (vm, dir);
    }

    [AvaloniaFact]
    public async Task SpecificVersion_OlderThanLatest_ReplacesFolderPinsVersionAndDropsBackup()
    {
        var (vm, dir) = await OpenInstalledAsync();

        await FinishAsync(InstallSpecificAsync(vm, Version("1.0.0")));

        var call = Assert.Single(Installer.Calls);
        Assert.Equal("1.0.0", call.Version);
        Assert.Equal(dir, call.PreparedTarget);
        Assert.False(File.Exists(Path.Combine(dir, "old.txt")));
        Assert.True(File.Exists(Path.Combine(dir, "mod.dll")));
        Assert.Empty(SiblingsOf(dir, ".backup-"));
        var map = await ReadMapAsync(dir);
        Assert.Equal("1.0.0", map!.ModVersion);
        Assert.True(map.DisableAutoUpdatePrompt);
        Assert.Equal("1.0.0", map.PinnedInstallVersion);
        Assert.False(map.AutoUpdateEnabled);
        Assert.True(vm.IsPostInstallSuccessVisible);
    }

    [AvaloniaFact]
    public async Task SpecificVersion_SameAsLatestStable_IsNotPinned()
    {
        var (vm, dir) = await OpenInstalledAsync();

        await FinishAsync(InstallSpecificAsync(vm, Version("2.0.0")));

        var map = await ReadMapAsync(dir);
        Assert.Null(map!.PinnedInstallVersion);
        Assert.False(map.DisableAutoUpdatePrompt);
        Assert.True(map.AutoUpdateEnabled);
        Assert.False(map.IsBeta);
    }

    [AvaloniaFact]
    public async Task SpecificVersion_Beta_IsPinnedAndMarkedAsBetaInMap()
    {
        var (vm, dir) = await OpenInstalledAsync();

        await FinishAsync(InstallSpecificAsync(vm, Version("3.0.0-beta", beta: true)));

        var map = await ReadMapAsync(dir);
        Assert.Equal("3.0.0-beta", map!.PinnedInstallVersion);
        Assert.True(map.IsBeta);
        Assert.True(map.DisableAutoUpdatePrompt);
    }

    [AvaloniaFact]
    public async Task SpecificVersion_InstallerFailure_RestoresPreviousFolderAndShowsRolledBackMessage()
    {
        var (vm, dir) = await OpenInstalledAsync();
        Installer.FailWith("zepsute archiwum");

        await FinishAsync(InstallSpecificAsync(vm, Version("1.0.0")));

        Assert.Equal("Updates.TransactionRolledBack", vm.PostInstallFailureViewModel!.Message);
        Assert.True(File.Exists(Path.Combine(dir, "old.txt")));
        Assert.False(File.Exists(Path.Combine(dir, "mod.dll")));
        Assert.Equal("2.0.0", (await ReadMapAsync(dir))!.ModVersion);
        Assert.Empty(SiblingsOf(dir, ".backup-"));
        Assert.False(vm.IsPostInstallSuccessVisible);
    }

    [AvaloniaFact]
    public async Task SpecificVersion_FirstInstallFailure_KeepsInstallerMessageBecauseNothingWasRestored()
    {
        var vm = await OpenAsync("steam", FullMod("2.0.0"));
        Installer.FailWith("zepsute archiwum");

        await FinishAsync(InstallSpecificAsync(vm, Version("1.0.0")));

        Assert.Equal("zepsute archiwum", vm.PostInstallFailureViewModel!.Message);
        Assert.False(Directory.Exists(DefaultDir));
    }

    [AvaloniaFact]
    public async Task SpecificVersion_TargetMismatchCode_ExplainsGuardRefusal()
    {
        var (vm, dir) = await OpenInstalledAsync();
        Installer.FailWith("x", DownloadVerificationCodes.TargetMismatch);

        await FinishAsync(InstallSpecificAsync(vm, Version("1.0.0")));

        Assert.Equal("Updates.TargetMismatch", vm.PostInstallFailureViewModel!.Message);
        Assert.True(File.Exists(Path.Combine(dir, "old.txt")));
    }

    [AvaloniaFact]
    public async Task SpecificVersion_RollbackPartial_PointsToRecoveryFolderWithPreviousData()
    {
        var (vm, dir) = await OpenInstalledAsync();
        // Niepusty cel po nieudanej instalacji: transakcja go nie kasuje (nie zna właściciela plików) i oddaje kopię jako recovery.
        Installer.FailWith("x", partialWrite: target => File.WriteAllText(Path.Combine(target, "junk.txt"), "j"));

        await FinishAsync(InstallSpecificAsync(vm, Version("1.0.0")));

        var recovery = Assert.Single(SiblingsOf(dir, ".recovery-"));
        Assert.Equal($"Updates.TransactionPartial|{recovery}", vm.PostInstallFailureViewModel!.Message);
        Assert.True(File.Exists(Path.Combine(recovery, "old.txt")));
        Assert.True(File.Exists(Path.Combine(dir, "junk.txt")));
    }

    [AvaloniaFact]
    public async Task SpecificVersion_TargetNotOwnedByTheMod_IsBlockedBeforeInstallerRuns()
    {
        var dir = await InstallOnDiskAsync("2.0.0", withMap: false); // brak mapy = brak dowodu własności
        var vm = await OpenAsync("steam", FullMod("2.0.0", dir));

        await FinishAsync(InstallSpecificAsync(vm, Version("1.0.0")));

        Assert.Empty(Installer.Calls);
        Assert.Equal($"Updates.TransactionNotOwned|{dir}", vm.PostInstallFailureViewModel!.Message);
        Assert.True(File.Exists(Path.Combine(dir, "old.txt")));
    }

    [AvaloniaFact]
    public async Task SpecificVersion_UnknownPlatform_RefusesWithoutTransaction()
    {
        var dir = await InstallOnDiskAsync("2.0.0");
        var vm = await OpenAsync(null, FullMod("2.0.0", dir));

        await FinishAsync(InstallSpecificAsync(vm, Version("1.0.0")));

        Assert.Empty(Installer.Calls);
        Assert.Equal("Updates.PlatformUnknown", vm.PostInstallFailureViewModel!.Message);
        Assert.True(File.Exists(Path.Combine(dir, "old.txt")));
        Assert.Empty(SiblingsOf(dir, ".backup-"));
    }

    [AvaloniaFact]
    public async Task SpecificVersion_BusyCard_ShowsBusyToastWithoutPanels()
    {
        var (vm, dir) = await OpenInstalledAsync();
        var card = CardOf(vm);
        card.IsInstalling = true;

        await FinishAsync(InstallSpecificAsync(vm, Version("1.0.0"), card));

        Assert.Equal("ModOperations.ModBusy", Assert.Single(vm.ToastService.ActiveToasts).Title);
        Assert.Empty(Installer.Calls);
        Assert.False(vm.IsPostInstallFailureVisible);
        Assert.False(vm.IsPostInstallSuccessVisible);
        Assert.True(File.Exists(Path.Combine(dir, "old.txt")));
    }

    [AvaloniaFact]
    public async Task SpecificVersion_FailurePanelRetry_InstallsTheSameVersionAgain()
    {
        var (vm, dir) = await OpenInstalledAsync();
        Installer.FailWith("tymczasowy błąd");
        await FinishAsync(InstallSpecificAsync(vm, Version("1.0.0")));
        Installer.Behavior = null;

        _ = vm.PostInstallFailureViewModel!.RetryCommand.Execute().ToTask();
        await WaitUntilAsync(() => vm.IsPostInstallSuccessVisible, "panel sukcesu po ponowieniu");

        Assert.Equal(new[] { "1.0.0", "1.0.0" }, Installer.Calls.Select(c => c.Version).ToArray());
        Assert.Equal("1.0.0", (await ReadMapAsync(dir))!.ModVersion);
    }

    [AvaloniaFact]
    public async Task AllRequests_StayOnFakeHost()
    {
        var (vm, card) = await OpenFreshAsync();
        await FinishAsync(vm.InstallModItemAsync(card));
        await Task.Delay(300); // zadania w tle z konstruktora VM mogą jeszcze wysyłać żądania

        Assert.All(Http.Requests, uri => Assert.Equal(FakeHost, uri.Host));
    }
}
