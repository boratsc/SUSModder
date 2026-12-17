using System.Net.Http;
using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Avalonia.Headless.XUnit;
using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Tests.Headless;
using SUSModder.ViewModels;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// SUS-70 (SM-PCK-467..470): przepływ instalacji zestawu modów na prawdziwym MainWindowViewModel: wpisanie kodu, podgląd,
/// instalacja, wynik (sukces, częściowy, błąd), błędy sieci i instalatora, anulowanie, brak podwójnego uruchomienia.
/// Prawdziwe zostają VM, okna modalne (kod, podgląd) i dialogi inline. Podmienione: IModPackService (atrapa
/// <see cref="ModPackServiceStub"/>) i ModPackInstaller (<see cref="MainWindowViewModel.ModPackInstallOverride"/>).
/// Lokalizacja zwraca klucze, więc asercje na tekstach to klucze (GetFormatted: "klucz|arg1,arg2").
/// Zachowania oznaczone "BUG?" wyglądają na błędy; test utrwala stan obecny i nic nie naprawia.
/// </summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class ModPackFlowTests : ModFlowTestBase
{
    private const string Code = "ABCD-EFGH-JK23";
    private const string OtherCode = "QRST-UVWX-YZ23";

    private FakePackInstaller PackInstaller { get; } = new();

    private static ModPack Pack(string code = Code, string? name = "Zestaw testowy", bool withFullMod = true) => new()
    {
        PackCode = code,
        ModName = name,
        FullMod = withFullMod ? new ModPackFullMod { Id = ModId, Version = "1.0.0" } : null
    };

    // Ustawienia czytamy przy starcie VM, więc auto-instalację włączamy przed jego utworzeniem.
    private async Task<MainWindowViewModel> OpenWithPacksAsync(Func<string, ModPack?>? packs = null, bool autoInstall = false)
    {
        if (autoInstall)
        {
            await Db.InitializeAsync();
            new UserSettingsService(new UserSettingsRepository(Db)).UpdateUserSetting(s => s.ModPacksAutoInstall = true);
        }
        var vm = await OpenAsync("steam", FullMod());
        vm.ModPackInstallOverride = PackInstaller.RunAsync;
        packs ??= code => Pack(code);
        PackService.GetPack = code => Task.FromResult(packs(code));
        return vm;
    }

    private static async Task<Task> StartToPreviewAsync(MainWindowViewModel vm, string code = Code)
    {
        var run = vm.InstallServerPackAsync(code);
        await WaitUntilAsync(() => vm.IsModPackPreviewVisible || run.IsCompleted, "podgląd zestawu");
        return run;
    }

    private static Task ConfirmPreviewAsync(MainWindowViewModel vm) =>
        vm.ModPackPreviewViewModel!.InstallCommand.Execute().ToTask();

    /// <summary>Pełny przebieg: podgląd, potwierdzenie, dialog z wynikiem. Zwraca treść dialogu.</summary>
    private static async Task<(string Title, string Message)> InstallThroughPreviewAsync(MainWindowViewModel vm, string code = Code)
    {
        var run = await StartToPreviewAsync(vm, code);
        await ConfirmPreviewAsync(vm);
        var dialog = await TakeDialogAsync(vm);
        await FinishAsync(run);
        return dialog;
    }

    private static async Task SubmitCodeAsync(MainWindowViewModel vm, string text)
    {
        await WaitUntilAsync(() => vm.IsModPackCodeEntryVisible, "okno kodu");
        vm.ModPackCodeEntryViewModel!.CodeText = text;
        await vm.ModPackCodeEntryViewModel.OkCommand.Execute().ToTask();
    }

    // ---------- kod -> podgląd -> instalacja ----------

    [AvaloniaFact]
    public async Task CodeEntry_ValidCode_OpensPreviewAndInstallsPack()
    {
        var vm = await OpenWithPacksAsync();
        var run = vm.EnterModPackCodeCommand.Execute().ToTask();

        await SubmitCodeAsync(vm, " abcd-efgh-jk23 ");
        await WaitUntilAsync(() => vm.IsModPackPreviewVisible, "podgląd");

        Assert.False(vm.IsModPackCodeEntryVisible);
        Assert.Null(vm.ModPackCodeEntryViewModel);
        Assert.Equal(new[] { Code }, PackService.RequestedCodes); // kod przycięty i w wielkich literach
        Assert.Equal($"Zestaw testowy ({Code})", vm.ModPackPreviewViewModel!.HeaderText);
        Assert.True(vm.ModPackPreviewViewModel.IsInstallEnabled);
        Assert.Empty(PackInstaller.Calls); // sam podgląd niczego nie instaluje

        await ConfirmPreviewAsync(vm);
        var dialog = await TakeDialogAsync(vm);
        await FinishAsync(run);

        var call = Assert.Single(PackInstaller.Calls);
        Assert.Equal(Code, call.PackCode);
        Assert.Equal("steam", call.Platform);
        Assert.Equal(("ModPacks.PreviewTitle", "ModPacks.InstallSuccess"), dialog);
        Assert.False(vm.IsModPackPreviewVisible);
    }

    [AvaloniaTheory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("abc")]
    [InlineData("ABCD-EFGH-IJKL")] // I i L nie należą do alfabetu kodów
    public async Task CodeEntry_EmptyOrMalformedCode_ClosesSilentlyWithoutLookup(string text)
    {
        var vm = await OpenWithPacksAsync();
        var run = vm.EnterModPackCodeCommand.Execute().ToTask();

        await SubmitCodeAsync(vm, text);
        await FinishAsync(run);

        Assert.False(vm.IsModPackCodeEntryVisible);
        Assert.Empty(PackService.RequestedCodes);
        Assert.False(vm.IsModPackPreviewVisible);
        // BUG?: zły kod zamyka okno bez żadnego komunikatu (tak samo jak Anuluj), użytkownik nie wie, że kod jest niepoprawny.
        Assert.False(vm.IsInlineDialogVisible);
        Assert.Empty(vm.ToastService.ActiveToasts);
    }

    [AvaloniaFact]
    public async Task CodeEntry_Cancel_ClosesWithoutLookup()
    {
        var vm = await OpenWithPacksAsync();
        var run = vm.EnterModPackCodeCommand.Execute().ToTask();
        await WaitUntilAsync(() => vm.IsModPackCodeEntryVisible, "okno kodu");

        await vm.ModPackCodeEntryViewModel!.CancelCommand.Execute().ToTask();
        await FinishAsync(run);

        Assert.False(vm.IsModPackCodeEntryVisible);
        Assert.Empty(PackService.RequestedCodes);
        Assert.False(vm.IsInlineDialogVisible);
    }

    [AvaloniaFact]
    public async Task CodeEntry_WhileModalIsOpen_CommandCannotRunAgain()
    {
        var vm = await OpenWithPacksAsync();
        var run = vm.EnterModPackCodeCommand.Execute().ToTask();
        await WaitUntilAsync(() => vm.IsModPackCodeEntryVisible, "okno kodu");

        Assert.False(await vm.EnterModPackCodeCommand.CanExecute.FirstAsync());

        await vm.ModPackCodeEntryViewModel!.CancelCommand.Execute().ToTask();
        await FinishAsync(run);
        Assert.True(await vm.EnterModPackCodeCommand.CanExecute.FirstAsync());
    }

    // ---------- błędy pobrania zestawu ----------

    [AvaloniaFact]
    public async Task UnknownCode_ShowsNotFoundDialogAndNoPreview()
    {
        var vm = await OpenWithPacksAsync(_ => null);

        var run = vm.InstallServerPackAsync(Code);
        var dialog = await TakeDialogAsync(vm);
        await FinishAsync(run);

        // BUG?: tytuł i treść są zamienione miejscami (ShowMessageAsync(title, message) dostaje (komunikat, tytuł podglądu)).
        Assert.Equal(("ModPacks.PackNotFound", "ModPacks.PreviewTitle"), dialog);
        Assert.False(vm.IsModPackPreviewVisible);
        Assert.Empty(PackInstaller.Calls);
    }

    [AvaloniaFact]
    public async Task NetworkError_ShowsGenericFailureWithoutLeakingDetails()
    {
        var vm = await OpenWithPacksAsync();
        PackService.GetPack = _ => Task.FromException<ModPack?>(new HttpRequestException("tajny-host.example:443 odrzucił"));

        var run = vm.InstallServerPackAsync(Code);
        var dialog = await TakeDialogAsync(vm);
        await FinishAsync(run);

        // BUG?: jak wyżej, tytuł i treść zamienione miejscami.
        Assert.Equal(("Errors.OperationFailed", "ModPacks.PreviewTitle"), dialog);
        Assert.DoesNotContain("tajny-host", dialog.Title + dialog.Message);
        Assert.False(vm.IsModPackPreviewVisible);
        Assert.Empty(PackInstaller.Calls);
    }

    // ---------- podgląd ----------

    [AvaloniaFact]
    public async Task Preview_Cancel_DoesNotInstallAndShowsNoDialog()
    {
        var vm = await OpenWithPacksAsync();
        var before = vm.ActiveBrowserTab;

        var run = await StartToPreviewAsync(vm);
        await vm.ModPackPreviewViewModel!.CancelCommand.Execute().ToTask();
        await FinishAsync(run);

        Assert.False(vm.IsModPackPreviewVisible);
        Assert.Null(vm.ModPackPreviewViewModel);
        Assert.Empty(PackInstaller.Calls);
        Assert.False(vm.IsInlineDialogVisible);
        Assert.Equal(before, vm.ActiveBrowserTab);
    }

    [AvaloniaFact]
    public async Task Preview_LocalName_IsTrimmedAndPassedToInstaller()
    {
        var vm = await OpenWithPacksAsync();

        var run = await StartToPreviewAsync(vm);
        Assert.Equal("Zestaw testowy", vm.ModPackPreviewViewModel!.LocalDisplayName); // domyślnie nazwa zestawu
        vm.ModPackPreviewViewModel.LocalDisplayName = "  Moja kopia ";
        await ConfirmPreviewAsync(vm);
        await TakeDialogAsync(vm);
        await FinishAsync(run);

        Assert.Equal("Moja kopia", Assert.Single(PackInstaller.Calls).DisplayName);
    }

    [AvaloniaFact]
    public async Task Preview_BlankLocalName_PassesNullSoInstallerPicksDefault()
    {
        var vm = await OpenWithPacksAsync();

        var run = await StartToPreviewAsync(vm);
        vm.ModPackPreviewViewModel!.LocalDisplayName = "   ";
        await ConfirmPreviewAsync(vm);
        await TakeDialogAsync(vm);
        await FinishAsync(run);

        Assert.Null(Assert.Single(PackInstaller.Calls).DisplayName);
    }

    [AvaloniaFact]
    public async Task Preview_RejectedByValidation_StaysOpenAndShowsReason()
    {
        var vm = await OpenWithPacksAsync();
        PackService.Validation = new ModPackValidationResult { IsValid = false, ErrorMessage = "Zestaw zablokowany" };

        var run = await StartToPreviewAsync(vm);
        await ConfirmPreviewAsync(vm);

        Assert.True(vm.IsModPackPreviewVisible);
        Assert.True(vm.ModPackPreviewViewModel!.IsBlockedVisible);
        Assert.Equal("Zestaw zablokowany", vm.ModPackPreviewViewModel.BlockedText);
        Assert.Empty(PackInstaller.Calls);
        Assert.False(run.IsCompleted);

        await vm.ModPackPreviewViewModel.CancelCommand.Execute().ToTask();
        await FinishAsync(run);
    }

    [AvaloniaFact]
    public async Task Preview_ExternalDll_RequiresRiskConsentAndForwardsIt()
    {
        var pack = Pack();
        pack.ExternalDlls = new[] { new ModPackExternalDll { FileName = "extra.dll", VtStatus = "clean" } };
        var vm = await OpenWithPacksAsync(_ => pack);

        var run = await StartToPreviewAsync(vm);
        var preview = vm.ModPackPreviewViewModel!;
        Assert.True(preview.IsRiskConsentVisible);
        Assert.False(preview.IsInstallEnabled);
        Assert.Contains("extra.dll (clean)", preview.DetailsText);

        preview.RiskConsent = true;
        Assert.True(preview.IsInstallEnabled);
        await ConfirmPreviewAsync(vm);
        await TakeDialogAsync(vm);
        await FinishAsync(run);

        Assert.True(PackService.LastConsent);
        Assert.Single(PackInstaller.Calls);
    }

    [AvaloniaFact]
    public async Task Preview_ExternalDllNotClean_IsBlockedEvenWithConsent()
    {
        var pack = Pack();
        pack.ExternalDlls = new[] { new ModPackExternalDll { FileName = "extra.dll", VtStatus = "pending" } };
        var vm = await OpenWithPacksAsync(_ => pack);

        var run = await StartToPreviewAsync(vm);
        var preview = vm.ModPackPreviewViewModel!;
        preview.RiskConsent = true;

        Assert.True(preview.IsBlockedVisible);
        Assert.Equal("ModPacks.CustomContent.InstallBlockedPendingScan", preview.BlockedText);
        Assert.False(preview.IsInstallEnabled);

        await preview.CancelCommand.Execute().ToTask();
        await FinishAsync(run);
        Assert.Empty(PackInstaller.Calls);
    }

    // ---------- wynik instalacji ----------

    [AvaloniaFact]
    public async Task Result_Success_RefreshesAndSwitchesToMyPacks()
    {
        var vm = await OpenWithPacksAsync();
        Assert.NotEqual(MainWindowViewModel.ModBrowserTab.MyPacks, vm.ActiveBrowserTab);

        var dialog = await InstallThroughPreviewAsync(vm);

        Assert.Equal(("ModPacks.PreviewTitle", "ModPacks.InstallSuccess"), dialog);
        Assert.Equal(MainWindowViewModel.ModBrowserTab.MyPacks, vm.ActiveBrowserTab);
    }

    [AvaloniaFact]
    public async Task Result_SuccessWithoutInstanceId_StaysOnCurrentTab()
    {
        var vm = await OpenWithPacksAsync();
        PackInstaller.Behavior = _ => Task.FromResult(FakePackInstaller.Ok(instanceId: null));
        var before = vm.ActiveBrowserTab;

        var dialog = await InstallThroughPreviewAsync(vm);

        Assert.Equal("ModPacks.InstallSuccess", dialog.Message);
        Assert.Equal(before, vm.ActiveBrowserTab);
    }

    [AvaloniaFact]
    public async Task Result_Partial_ShowsPartialMessage()
    {
        var vm = await OpenWithPacksAsync();
        PackInstaller.Behavior = _ =>
        {
            var result = FakePackInstaller.Ok();
            result.SkippedMods.Add("PominiętyMod");
            return Task.FromResult(result);
        };

        var dialog = await InstallThroughPreviewAsync(vm);

        Assert.Equal(("ModPacks.PreviewTitle", "ModPacks.InstallPartial"), dialog);
        Assert.Equal(MainWindowViewModel.ModBrowserTab.MyPacks, vm.ActiveBrowserTab); // częściowy zestaw też jest zainstalowany
    }

    [AvaloniaFact]
    public async Task Result_FailedMod_WithSuccessFlag_IsAlsoReportedAsPartial()
    {
        var vm = await OpenWithPacksAsync();
        PackInstaller.Behavior = _ =>
        {
            var result = FakePackInstaller.Ok();
            result.FailedMods.Add("UszkodzonyMod");
            return Task.FromResult(result);
        };

        var dialog = await InstallThroughPreviewAsync(vm);

        Assert.Equal("ModPacks.InstallPartial", dialog.Message);
    }

    [AvaloniaTheory]
    [InlineData(null, "ModPacks.InstallFailed")]
    [InlineData("  ", "ModPacks.InstallFailed")]
    [InlineData("mod_pack_install_cancelled", "ModPacks.InstallCancelled")]
    [InlineData("mod_pack_full_mod_not_in_catalog", "ModPacks.FullModUnavailable")]
    [InlineData("mod_pack_missing_full_mod", "ModPacks.FullModUnavailable")]
    [InlineData("mod_pack_full_mod_download_failed", "ModPacks.FullModDownloadFailed")]
    [InlineData("mod_pack_full_mod_sha256_mismatch", "ModPacks.FullModSha256Mismatch")]
    [InlineData("mod_pack_full_mod_no_files", "ModPacks.FullModNoFiles")]
    [InlineData("mod_pack_epic_install_failed", "ModPacks.EpicInstallFailed")]
    [InlineData("custom_full_among_version_missing", "ModPacks.CustomFull.AmongVersionRequired")]
    [InlineData("custom_full_download_missing", "ModPacks.CustomFull.DeclareFailed")]
    [InlineData("mod_pack_platform_variant_unavailable", "ModPacks.PlatformVariantUnavailable|TestMod,1.0.0,steam")]
    [InlineData("mod_pack_full_mod_among_version_unresolved", "ModPacks.FullModAmongVersionUnresolved|TestMod,1.0.0")]
    [InlineData("mod_instance_platform_not_supported:epic", "ModPacks.PlatformNotSupported|steam")]
    public async Task Result_Failure_MapsErrorCodeToLocalizedMessage(string? errorCode, string expectedMessage)
    {
        var vm = await OpenWithPacksAsync();
        PackInstaller.Behavior = _ => Task.FromResult(new ModPackInstallResult { Success = false, ErrorMessage = errorCode });
        var before = vm.ActiveBrowserTab;

        var dialog = await InstallThroughPreviewAsync(vm);

        Assert.Equal(("ModPacks.PreviewTitle", expectedMessage), dialog);
        Assert.Equal(before, vm.ActiveBrowserTab);
    }

    [AvaloniaFact]
    public async Task Result_Failure_UnknownErrorCode_IsShownRawToUser()
    {
        var vm = await OpenWithPacksAsync();
        PackInstaller.Behavior = _ => Task.FromResult(new ModPackInstallResult { Success = false, ErrorMessage = "mod_pack_something_new" });

        var dialog = await InstallThroughPreviewAsync(vm);

        // BUG?: nieznany kod błędu trafia do użytkownika bez tłumaczenia (gałąź domyślna zwraca sam kod).
        Assert.Equal("mod_pack_something_new", dialog.Message);
    }

    [AvaloniaFact]
    public async Task Result_Failure_WithInstanceId_StillSwitchesToMyPacks()
    {
        var vm = await OpenWithPacksAsync();
        PackInstaller.Behavior = _ => Task.FromResult(
            new ModPackInstallResult { Success = false, ErrorMessage = "mod_pack_full_mod_download_failed", InstanceId = "inst-polowa" });

        var dialog = await InstallThroughPreviewAsync(vm);

        Assert.Equal("ModPacks.FullModDownloadFailed", dialog.Message);
        // BUG?: karta "Moje zestawy" otwiera się także po porażce, jeśli instalator zostawił identyfikator instancji.
        Assert.Equal(MainWindowViewModel.ModBrowserTab.MyPacks, vm.ActiveBrowserTab);
    }

    [AvaloniaFact]
    public async Task InstallerThrows_ExceptionEscapesFlowWithoutUserMessage()
    {
        var vm = await OpenWithPacksAsync();
        PackInstaller.Behavior = _ => Task.FromException<ModPackInstallResult>(new InvalidOperationException("instalator padł"));

        var run = await StartToPreviewAsync(vm);
        await ConfirmPreviewAsync(vm);

        // BUG?: InstallModPackAsync ma tylko try/finally, więc wyjątek instalatora wychodzi z flow bez dialogu błędu.
        await Assert.ThrowsAsync<InvalidOperationException>(() => FinishAsync(run));
        Assert.False(vm.IsInlineDialogVisible);
        Assert.False(vm.IsModPackPreviewVisible);
        Assert.Single(PackInstaller.Calls);
    }

    // ---------- instalacja automatyczna (deep link) ----------

    [AvaloniaFact]
    public async Task AutoInstall_SettingOnAndValid_SkipsPreviewAndUsesPackName()
    {
        var vm = await OpenWithPacksAsync(autoInstall: true);

        var run = vm.OpenModPackFlowAsync(Code, autoInstall: true);
        var dialog = await TakeDialogAsync(vm);
        await FinishAsync(run);

        Assert.False(vm.IsModPackPreviewVisible);
        Assert.Equal("ModPacks.InstallSuccess", dialog.Message);
        var call = Assert.Single(PackInstaller.Calls);
        Assert.Equal("Zestaw testowy", call.DisplayName);
        Assert.True(PackService.LastConsent); // paczka bez zewnętrznych DLL: zgoda "domyślna"
    }

    [AvaloniaTheory]
    [InlineData(true, "Zestaw testowy")]  // nazwa zestawu
    [InlineData(false, "ABCD-EFGH-JK23")] // brak nazwy i full moda: kod zestawu
    public async Task AutoInstall_NameFallbacks(bool withName, string expected)
    {
        var vm = await OpenWithPacksAsync(code => Pack(code, name: withName ? "Zestaw testowy" : null, withFullMod: false), autoInstall: true);

        var run = vm.OpenModPackFlowAsync(Code, autoInstall: true);
        await TakeDialogAsync(vm);
        await FinishAsync(run);

        Assert.Equal(expected, Assert.Single(PackInstaller.Calls).DisplayName);
    }

    [AvaloniaFact]
    public async Task AutoInstall_WithoutPackName_UsesCatalogNameOfFullMod()
    {
        var vm = await OpenWithPacksAsync(code => Pack(code, name: null), autoInstall: true);

        var run = vm.OpenModPackFlowAsync(Code, autoInstall: true);
        await TakeDialogAsync(vm);
        await FinishAsync(run);

        Assert.Equal(ModName, Assert.Single(PackInstaller.Calls).DisplayName);
    }

    [AvaloniaFact]
    public async Task AutoInstall_SettingOff_StillShowsPreview()
    {
        var vm = await OpenWithPacksAsync();

        var run = vm.OpenModPackFlowAsync(Code, autoInstall: true);
        await WaitUntilAsync(() => vm.IsModPackPreviewVisible, "podgląd");

        Assert.Empty(PackInstaller.Calls);
        await vm.ModPackPreviewViewModel!.CancelCommand.Execute().ToTask();
        await FinishAsync(run);
    }

    [AvaloniaFact]
    public async Task AutoInstall_ValidationFails_FallsBackToPreview()
    {
        var vm = await OpenWithPacksAsync(autoInstall: true);
        PackService.Validation = new ModPackValidationResult { IsValid = false, ErrorMessage = "nie" };

        var run = vm.OpenModPackFlowAsync(Code, autoInstall: true);
        await WaitUntilAsync(() => vm.IsModPackPreviewVisible, "podgląd");

        Assert.Empty(PackInstaller.Calls);
        await vm.ModPackPreviewViewModel!.CancelCommand.Execute().ToTask();
        await FinishAsync(run);
    }

    // ---------- brak podwójnego uruchomienia ----------

    [AvaloniaFact]
    public async Task SecondFlow_WhilePreviewIsOpen_OrphansTheFirstFlow()
    {
        var vm = await OpenWithPacksAsync();
        var first = await StartToPreviewAsync(vm, Code);

        var second = vm.InstallServerPackAsync(OtherCode);
        await WaitUntilAsync(() => PackService.RequestedCodes.Count == 2, "drugie pobranie zestawu");
        await WaitUntilAsync(() => vm.ModPackPreviewViewModel?.HeaderText.Contains(OtherCode) == true, "drugi podgląd");

        await ConfirmPreviewAsync(vm);
        await TakeDialogAsync(vm);
        await FinishAsync(second);

        Assert.Equal(OtherCode, Assert.Single(PackInstaller.Calls).PackCode);
        // BUG?: drugi podgląd nadpisuje źródło ukończenia pierwszego; pierwszy flow nigdy się nie kończy (wisi do końca procesu).
        Assert.False(first.IsCompleted);
    }

    [AvaloniaFact]
    public async Task SecondInstall_WhileFirstIsRunning_StartsInstallerAgain()
    {
        var vm = await OpenWithPacksAsync();
        var gate = new TaskCompletionSource<ModPackInstallResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        PackInstaller.Behavior = _ => gate.Task;

        var first = await StartToPreviewAsync(vm);
        await ConfirmPreviewAsync(vm);
        await WaitUntilAsync(() => PackInstaller.Calls.Count == 1, "pierwsza instalacja");

        var second = await StartToPreviewAsync(vm);
        await ConfirmPreviewAsync(vm);
        await WaitUntilAsync(() => PackInstaller.Calls.Count == 2, "druga instalacja");

        // BUG?: brak blokady na czas trwającej instalacji zestawu, ten sam zestaw instaluje się dwa razy równolegle
        // (np. drugi deep link w trakcie pierwszej instalacji).
        Assert.Equal(2, PackInstaller.Calls.Count);

        gate.SetResult(FakePackInstaller.Ok());
        await TakeDialogAsync(vm);
        await TakeDialogAsync(vm);
        await FinishAsync(first);
        await FinishAsync(second);
    }
}

/// <summary>Jedno wywołanie fałszywego instalatora zestawów.</summary>
internal sealed record PackInstallCall(string PackCode, string Platform, string? DisplayName);

/// <summary>Zastępuje ModPackInstaller.InstallPackAsync; domyślnie udana instalacja z identyfikatorem instancji.</summary>
internal sealed class FakePackInstaller
{
    private readonly List<PackInstallCall> _calls = new();

    public IReadOnlyList<PackInstallCall> Calls { get { lock (_calls) return _calls.ToList(); } }

    public Func<ModPack, Task<ModPackInstallResult>>? Behavior { get; set; }

    public static ModPackInstallResult Ok(string? instanceId = "inst-1")
    {
        var result = new ModPackInstallResult { Success = true, InstanceId = instanceId };
        result.InstalledMods.Add("TestMod");
        return result;
    }

    public Task<ModPackInstallResult> RunAsync(ModPack pack, string platform, string? displayName)
    {
        lock (_calls)
            _calls.Add(new PackInstallCall(pack.PackCode, platform, displayName));
        return Behavior?.Invoke(pack) ?? Task.FromResult(Ok());
    }
}
