using SUSModder.Core.Diagnostics;
using System;

using System.Linq;

using System.Threading.Tasks;

using Avalonia.Controls;

using Avalonia.Threading;

using SUSModder.Core.Configuration;

using SUSModder.Core.Data;

using SUSModder.Core.GameIntegration;

using SUSModder.Core.Models;

using SUSModder.Core.Services;

using SUSModder.Views;



namespace SUSModder.ViewModels;



public partial class MainWindowViewModel

{

    private MainWindowViewModel? _modPackDeepLinkTarget;



    public void StartModPackDeepLinkServer()

    {

        _ = EnsureModPackProtocolRegisteredAsync();

        _modPackDeepLinkTarget = this;

        DeepLinkIpc.StartServer(

            onDeepLinkReceived: (code, auto) =>

            {

                AppDiagnostics.Write($"[ModPacks-IPC] Odebrano deep link przez pipe: {code} (autoInstall={auto})");

                var vm = _modPackDeepLinkTarget;

                if (vm == null)
                {
                    AppDiagnostics.Write("[ModPacks-IPC] _modPackDeepLinkTarget jest null!");
                    return;
                }



                Dispatcher.UIThread.Post(async () =>

                {

                    await vm.HandlePendingModPackDeepLinkAsync(code, auto);

                });

            },

            onActivateRequested: () =>

            {

                var vm = _modPackDeepLinkTarget;

                if (vm == null) return;



                Dispatcher.UIThread.Post(() =>

                {

                    var mainWindow = vm.GetMainWindow() as Views.MainWindow;

                    mainWindow?.RestoreAndActivate();

                });

            });

    }



    public async Task HandlePendingModPackDeepLinkAsync(string packCode, bool autoInstall = false)
    {
        AppDiagnostics.Write($"[DeepLink-Handler] Otrzymano kod paczki: {packCode}, autoInstall={autoInstall}");

        for (var i = 0; i < 50; i++)
        {
            if (GetMainWindow()?.IsVisible == true && Mods.Count > 0)
                break;

            if (i == 0)
                AppDiagnostics.Write("[DeepLink-Handler] Oczekiwanie na gotowość UI...");
            await Task.Delay(100);
        }

        AppDiagnostics.Write($"[DeepLink-Handler] UI gotowe (window visible={GetMainWindow()?.IsVisible}, mods={Mods.Count}), otwieram flow...");

        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            IsPaneOpen = false;
            GetMainWindow()?.Activate();
            await OpenModPackFlowAsync(packCode, autoInstall);
        });
    }



    private async Task ShowModPackCodeEntryAsync()

    {

        IsPaneOpen = false;

        var code = await ShowModPackCodeEntryModalAsync();

        if (code == null)

            return;

        if (code.Length == 0)

            await ShowMessageAsync(_localizationService.Get("ModPacks.PreviewTitle"), _localizationService.Get("ModPacks.InvalidCode"));

        else

            await OpenModPackFlowAsync(code, false);

    }



    private async Task ShowCreateLocalPackAsync() =>

        await ShowModPackCreatorDialogAsync(ModPackCreatorMode.InstallLocal);



    private async Task ShowShareExistingPackAsync() =>
    await ShowModPackCreatorDialogAsync(ModPackCreatorMode.ShareExisting);

private async Task ShowCreateAndSharePackAsync() =>
    await ShowModPackCreatorDialogAsync(ModPackCreatorMode.CreateAndShare);

private async Task ShowModPackCreatorDialogAsync(ModPackCreatorMode mode)

    {

        IsPaneOpen = false;

        var settings = _userSettingsService.LoadUserSettings();



        if ((mode == ModPackCreatorMode.ShareExisting || mode == ModPackCreatorMode.CreateAndShare) &&
            !settings.ModPacksEnabled)

        {

            await ShowMessageAsync(_localizationService.Get("ModPacks.Disabled"), _localizationService.Get("ModPacks.CreatorTitle"));

            return;

        }



        var result = await ShowModPackCreatorModalAsync(mode);

        if (result == null)

            return;


        // Instancja powstała w kreatorze (dowolny faktyczny tryb — cel można zmienić w kroku „Cel”).
        if (!string.IsNullOrEmpty(result.CreatedInstanceId))
        {
            await RefreshPackInstancesAsync();
            ActiveBrowserTab = ModBrowserTab.MyPacks;
            SelectedPackInstance = PackInstances.FirstOrDefault(p => p.InstanceId == result.CreatedInstanceId);
        }


        // Sfinalizowane udostępnienie — istniejące okienko kodu/linka (deeplink safety zachowany).
        if (result.ShareResult?.Success == true &&
            !string.IsNullOrEmpty(result.ShareResult.PackCode))

        {

            await ShowModPackResultModalAsync(result.ShareResult.PackCode, result.ShareResult.ShareUrl);

            await EnsureModPackProtocolRegisteredAsync();

        }


        if (result.WasCancelled)
        {
            // Częściowy stan jest JAWNY: bez rollbacku, bez udawania, że nic nie powstało.
            var message = result.FailedDllNames.Count > 0
                ? string.Format(_localizationService.Get("UI.Packs.CreateLocalPartial"),
                    string.Join(", ", result.FailedDllNames))
                : !string.IsNullOrEmpty(result.CreatedPackCodeBeforeStop)
                    ? string.Format(_localizationService.Get("ModPacks.Wizard.StoppedWithCode"),
                        result.CreatedPackCodeBeforeStop)
                    : _localizationService.Get("ModPacks.Wizard.Stopped");

            await ShowMessageAsync(
                _localizationService.Get("ModPacks.Wizard.StoppedTitle"),
                message);

            return;
        }


        if (result.Mode == ModPackCreatorMode.InstallLocal && !string.IsNullOrEmpty(result.CreatedInstanceId))
        {

            await ShowMessageAsync(
                _localizationService.Get("UI.Packs.CreateLocalTitle"),
                _localizationService.Get("UI.Packs.CreateLocalSuccess"));

        }

    }



    // internal: szew testowy (SUS-70), żeby testy mogły wejść we flow bez czekania na okno z deep linku.
    internal async Task OpenModPackFlowAsync(string packCode, bool autoInstall)

    {

        var modPackService = App.GetService<IModPackService>();

        ModPack? pack;

        try

        {

            pack = await modPackService.GetPackAsync(packCode);

        }

        catch (Exception ex)

        {

            AppDiagnostics.Write($"[OpenModPackFlowAsync] {ex}");
            await ShowMessageAsync(_localizationService.Get("ModPacks.PreviewTitle"), _localizationService.Get("Errors.OperationFailed"));

            return;

        }



        if (pack == null)

        {

            await ShowMessageAsync(

                _localizationService.Get("ModPacks.PreviewTitle"),

                _localizationService.Get("ModPacks.PackNotFound"));

            return;

        }



        var settings = _userSettingsService.LoadUserSettings();

        if (autoInstall && settings.ModPacksAutoInstall)

        {

            var quickValidation = modPackService.ValidatePack(pack, !pack.HasExternalDlls);

            if (quickValidation.IsValid)

            {

                var catalog = ConfigManager.LoadConfig();

                var defaultName = !string.IsNullOrWhiteSpace(pack.ModName)

                    ? pack.ModName

                    : catalog.FirstOrDefault(c => c.Id == pack.FullMod?.Id)?.ModName ?? pack.PackCode;

                SetPendingModPackDisplayName(defaultName);

                await InstallModPackAsync(pack);

                SetPendingModPackDisplayName(null);

                return;

            }

        }



        var (confirmed, displayName) = await ShowModPackPreviewModalAsync(pack, modPackService);

        if (confirmed)

        {

            SetPendingModPackDisplayName(displayName);

            await InstallModPackAsync(pack);

            SetPendingModPackDisplayName(null);

        }

    }



    // Blokada na czas instalacji zestawu (flagę ustawiamy i sprawdzamy na wątku UI, bez await pomiędzy).
    private bool _isModPackInstalling;

    private async Task InstallModPackAsync(ModPack pack)
    {
        if (_isModPackInstalling)
        {
            ToastService.ShowWarning(_localizationService.Get("ModPacks.InstallInProgress"));
            return;
        }

        _isModPackInstalling = true;

        var settings = _userSettingsService.LoadUserSettings();
        var platform = string.IsNullOrEmpty(settings.Mode) ? "steam" : settings.Mode;
        var mainWindow = GetMainWindow();
        var packTitle = string.IsNullOrWhiteSpace(pack.ModName) ? pack.PackCode : pack.ModName;
        ModPackInstallResult? installResult = null;
        UpdateProgressDialog? progressDialog = null;

        try
        {
            if (mainWindow != null)
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    progressDialog = new UpdateProgressDialog(packTitle);
                    progressDialog.Show(mainWindow);
                });
            }

            var modManagerCallbacks = CreateModManagerCallbacks();

            installResult = await Task.Run(async () =>
            {
                if (ModPackInstallOverride is { } fakeInstall)
                    return await fakeInstall(pack, platform, _pendingModPackDisplayName);

                var configService = new ConfigService();

                var installer = new ModPackInstaller(
                    _configuration ?? App.GetService<Microsoft.Extensions.Configuration.IConfiguration>(),
                    configService,
                    _dllModificationService,
                    _diagnosticsOutput ?? throw new InvalidOperationException("Diagnostics output not initialized."),
                    App.GetService<ModInstanceInstaller>(),
                    App.GetService<IModInstanceRepository>());

                var progress = new Progress<(int percent, string message)>(p =>
                {
                    if (progressDialog == null) return;
                    progressDialog.UpdateProgress(p.percent, p.message);
                });

                return await installer.InstallPackAsync(
                    pack,
                    platform,
                    progress,
                    modManagerCallbacks,
                    displayName: _pendingModPackDisplayName);
            });
        }
        catch (Exception ex)
        {
            AppDiagnostics.Write($"[InstallModPackAsync] {pack.PackCode}: {ex}");
            installResult = new ModPackInstallResult { Success = false, ErrorMessage = "mod_pack_install_exception" };
        }
        finally
        {
            if (progressDialog != null && progressDialog.IsOpen)
            {
                await Dispatcher.UIThread.InvokeAsync(() => progressDialog.Close());
            }

            _isModPackInstalling = false;
        }

        var result = installResult ?? new ModPackInstallResult { Success = false, ErrorMessage = _localizationService.Get("ModPacks.InstallFailed") };

        string message;
        if (!result.Success)
        {
            AppDiagnostics.Write($"[InstallModPackAsync] {pack.PackCode}: błąd instalatora: {result.ErrorMessage}");
            message = FormatModPackErrorMessage(result.ErrorMessage, pack);
        }
        else if (result.IsPartial)
            message = _localizationService.Get("ModPacks.InstallPartial");
        else
            message = _localizationService.Get("ModPacks.InstallSuccess");

        await ShowMessageAsync(_localizationService.Get("ModPacks.PreviewTitle"), message);
        await RefreshModsListAsync();
        await RefreshPackInstancesAsync();

        if (result.Success && !string.IsNullOrEmpty(result.InstanceId))
            ActiveBrowserTab = ModBrowserTab.MyPacks;
    }

    /// <summary>Szew testowy (SUS-70): podmienia ModPackInstaller.InstallPackAsync (pack, platforma, nazwa lokalna).</summary>
    internal Func<ModPack, string, string?, Task<ModPackInstallResult>>? ModPackInstallOverride { get; set; }

    private string? _pendingModPackDisplayName;



    internal void SetPendingModPackDisplayName(string? displayName) =>

        _pendingModPackDisplayName = displayName;



    private string FormatModPackErrorMessage(string? errorCode, ModPack pack)

    {

        if (string.IsNullOrWhiteSpace(errorCode))

            return _localizationService.Get("ModPacks.InstallFailed");



        var fullModName = pack.FullMod != null

            ? (ConfigManager.LoadConfig().FirstOrDefault(c => c.Id == pack.FullMod.Id)?.ModName ?? $"#{pack.FullMod.Id}")

            : pack.ModName ?? pack.PackCode;

        var fullModVersion = pack.FullMod?.Version ?? "latest";

        var platform = _userSettingsService.LoadUserSettings().Mode;



        return errorCode switch

        {

            "mod_pack_platform_variant_unavailable" => _localizationService.GetFormatted(

                "ModPacks.PlatformVariantUnavailable",

                fullModName,

                fullModVersion,

                platform),

            "mod_pack_full_mod_among_version_unresolved" => _localizationService.GetFormatted(

                "ModPacks.FullModAmongVersionUnresolved",

                fullModName,

                fullModVersion),

            "mod_pack_full_mod_not_in_catalog" or "mod_pack_missing_full_mod" =>

                _localizationService.Get("ModPacks.FullModUnavailable"),

            "mod_pack_full_mod_download_failed" => _localizationService.Get("ModPacks.FullModDownloadFailed"),

            "mod_pack_install_cancelled" => _localizationService.Get("ModPacks.InstallCancelled"),
            "mod_pack_full_mod_sha256_mismatch" => _localizationService.Get("ModPacks.FullModSha256Mismatch"),

            "mod_pack_full_mod_no_files" => _localizationService.Get("ModPacks.FullModNoFiles"),

            "mod_pack_epic_install_failed" => _localizationService.Get("ModPacks.EpicInstallFailed"),

            "custom_full_among_version_missing" => _localizationService.Get("ModPacks.CustomFull.AmongVersionRequired"),

            "custom_full_download_missing" => _localizationService.Get("ModPacks.CustomFull.DeclareFailed"),

            var e when e.StartsWith("mod_instance_platform_not_supported", StringComparison.OrdinalIgnoreCase)

                => _localizationService.GetFormatted("ModPacks.PlatformNotSupported", platform),

            "mod_pack_install_exception" => _localizationService.Get("Errors.OperationFailed"),

            // Nieznany kod nie trafia do użytkownika (jest w logu przez AppDiagnostics w InstallModPackAsync).
            _ => _localizationService.Get("ModPacks.InstallFailed")

        };

    }



    private static async Task EnsureModPackProtocolRegisteredAsync()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var currentExe = System.IO.Path.Combine(
            SUSModder.Core.Utilities.ApplicationPaths.GetApplicationDirectory(),
            "SUSModder.exe");

        if (!System.IO.File.Exists(currentExe))
        {
            AppDiagnostics.Write("[ModPacks] Bieżąca ścieżka EXE nie istnieje, pomijam rejestrację protokołu.");
            return;
        }

        // Zawsze weryfikuj i napraw rejestrację — nie tylko gdy jej brak.
        var needsRegistration = !DeepLinkService.IsProtocolRegistered()
            || !DeepLinkService.IsProtocolUpToDate();

        if (!needsRegistration)
        {
            AppDiagnostics.Write("[ModPacks] Protokół susmodder:// jest aktualny.");
            return;
        }

        AppDiagnostics.Write("[ModPacks] Protokół susmodder:// wymaga rejestracji lub aktualizacji...");
        try
        {
            await new DeepLinkService(m => AppDiagnostics.Write($"[ModPacks] {m}"))
                .RegisterProtocolHandlerAsync(currentExe);
        }
        catch (Exception ex)
        {
            AppDiagnostics.Write($"[ModPacks] Błąd rejestracji protokołu: {ex.Message}");
        }
    }



    private Window? GetMainWindow()

    {

        return Services.Desktop.GetMainWindow();

    }

}


