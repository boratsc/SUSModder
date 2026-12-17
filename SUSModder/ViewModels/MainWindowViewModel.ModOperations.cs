using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Microsoft.Extensions.Configuration;
using ReactiveUI;
using SUSModder.Core.Configuration;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Services;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Utilities;
using SUSModder.Core.Models;
using SUSModder.Services;
using SUSModder.Views;
using SUSModder.ViewModels.Helpers;
using System.IO;

namespace SUSModder.ViewModels
{
    /// <summary>
    /// Partial class zawierający operacje na modach: Install, Update, Uninstall
    /// </summary>
    public partial class MainWindowViewModel
    {
        /// <summary>Szew testów (SUS-72): zastępuje <c>ModManager.ModifyAsync</c> (instalacja i aktualizacja Steam). null = prawdziwy ModManager.</summary>
        internal Func<ModConfiguration, List<ModConfiguration>, string?, IDiagnosticsOutput, Task<ModInstallResult>>? ModifyOverride { get; set; }

        private ModManagerUserCallbacks CreateModManagerCallbacks() => new()
        {
            ConfirmAsync = _userInteractionService.ShowConfirmAsync,
            ShowErrorAsync = async (message, title) =>
            {
                var mapped = MapDownloadVerificationMessage(message);
                await _userInteractionService.ShowErrorAsync(mapped ?? message, title);
            },
            ShowInfoAsync = _userInteractionService.ShowInfoAsync,
            RunSteamQrDownloadAsync = _userInteractionService.RunSteamQrDownloadAsync
        };

        #region Install

        private async void Install()
        {
            if (_isInitializing)
                return;

            if (SelectedMod == null || SelectedMod.IsInstalling)
                return;

            // SUS-49 C5: async void; wyjątek z flow po instalacji to dialog, nie zamknięcie aplikacji.
            try
            {
                await InstallModItemAsync(SelectedMod, showPostInstallFlow: true);
            }
            catch (Exception ex)
            {
                HandleCommandError(ex);
            }
        }

        private ReactiveCommand<ModItem, Unit>? _quickInstallCommand;

        /// <summary>
        /// Szybka instalacja z wiersza katalogu (bez flyoutu wersji).
        /// Zaznacza klikniętego moda, żeby instalacja na pewno dotyczyła tego wiersza
        /// i żeby postęp był widoczny w panelu szczegółów (jak przy dwukliku).
        /// </summary>
        public ReactiveCommand<ModItem, Unit> QuickInstallCommand =>
            _quickInstallCommand ??= ReportingErrors(ReactiveCommand.CreateFromTask<ModItem>(QuickInstallAsync));

        private async Task QuickInstallAsync(ModItem? mod)
        {
            if (_isInitializing || mod is null || mod.IsInstalling || mod.IsVanilla)
                return;

            SelectedMod = mod;
            await InstallModItemAsync(mod, showPostInstallFlow: true);
        }

        /// <summary>
        /// Instalacja pojedynczego moda (używane także przez kolejkę bulk).
        /// </summary>
        internal async Task<bool> InstallModItemAsync(ModItem currentSelectedMod, bool showPostInstallFlow = true)
        {
            bool success = false;
            ModConfiguration? modConfig = null;
            ModInstallResult? installResult = null;

            // SUS-49: rezerwacja moda (ta sama co aktualizacja, SUS-66), IsInstalling i licznik w jednym kroku NA
            // WĄTKU UI (metoda bywa wołana z wątku puli przez kolejkę bulk z ConfigureAwait(false)) oraz sprzątanie
            // przy każdym wyjściu robi OperationRunner. Licznik razem z rezerwacją: odświeżenie katalogu nie może
            // wejść między nie i usunąć karty instalowanego moda.
            var outcome = await Operations.RunAsync(new ModItemOperationTarget(currentSelectedMod), new OperationOptions
            {
                CountsAsInstallation = true,
                // Kolejka (bez post-flow) liczy odmowę jako porażkę w podsumowaniu, bez toastów po drodze.
                OnBusy = showPostInstallFlow
                    ? () =>
                    {
                        ToastService.ShowWarning(_localizationService.Get("ModOperations.ModBusy"));
                        return Task.CompletedTask;
                    }
                    : null,
                After = async _ =>
                {
                    await ShowPendingDllDialogsIfNeeded();
                    await RefreshStatusBarAsync();
                }
            }, async () =>
            {
            try
            {
                // Zamknij pozostawione wcześniej panele z poprzedniej akcji, aby
                // użytkownik nie widział dwóch nakładających się modalnych paneli.
                if (IsPostInstallSuccessVisible || IsPostInstallFailureVisible || IsLaunchDiagnosticsVisible)
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        IsPostInstallSuccessVisible = false;
                        PostInstallSuccessViewModel = null;
                        IsPostInstallFailureVisible = false;
                        PostInstallFailureViewModel = null;
                        IsLaunchDiagnosticsVisible = false;
                    });
                }

                var configService = new ConfigService();
                var allConfigs = configService.LoadConfig();
                modConfig = allConfigs.FirstOrDefault(c => c.ModName == currentSelectedMod.Name);

                if (modConfig == null)
                {
                    await _userInteractionService.ShowErrorAsync(
                        _localizationService.Get("ModOperations.ConfigNotFound"),
                        _localizationService.Get("MainWindow.ErrorTitle"));
                    return OperationOutcome.Cancelled; // komunikat już pokazany: bez panelu błędu (jak dotąd)
                }

                // Platforma ustalona raz i sprawdzona przed czymkolwiek, co wybiera instalator lub
                // liczy folder; brak/niezrozumiała wartość albo błąd odczytu odmawia zamiast cicho
                // wybrać Steam (SUS-44). Bez return w catch: finally musi sprzątnąć liczniki, a
                // istniejący flow błędu PO finally ma pokazać komunikat (return w try by go pominął).
                string? platform = null;
                try
                {
                    platform = ModInstallTargetResolver.ReadPlatform(
                        () => _userSettingsService.LoadUserSettings().Mode);
                }
                catch (Exception ex)
                {
                    AppDiagnostics.Write($"[Install] Platform settings read failed: {ex}");
                    installResult = ModInstallResult.Failed(
                        _localizationService.Get("Updates.PlatformUnknown"),
                        new[] { ex.ToString() });
                }

                if (platform is null)
                {
                    // Pomiń wszystko, co mogłoby cokolwiek zmienić na dysku: nie wchodzimy w wybór
                    // wersji, ani w bramkę bezpieczeństwa, ani w instalator.
                    success = false;
                }
                else
                {
                    // 3.1-11: domyślna instalacja zawsze celuje w stabilne wydanie.
                    // Jeżeli katalog oznaczył currentVersion jako betę, wybieramy latestStableVersion.
                    var installConfig = ResolveDefaultStableRelease(modConfig);

                    // ── VirusTotal security gate (czyta z DB, nie woła API) ──
                    if (!currentSelectedMod.IsVanilla && currentSelectedMod.IsVtRisky)
                    {
                        string warningTitle = _localizationService.Get("SecurityScan.InstallWarningTitle");
                        string warningMessage = string.Format(
                            _localizationService.Get("SecurityScan.WarningIntro"),
                            currentSelectedMod.Name, modConfig.ModVersion);
                        warningMessage += "\n\n";
                        warningMessage += string.Format(
                            _localizationService.Get("SecurityScan.WarningStatus"),
                            currentSelectedMod.VtScanStatus ?? "unknown");
                        if (!string.IsNullOrWhiteSpace(currentSelectedMod.VtAiReviewSummary))
                        {
                            warningMessage += "\n" + string.Format(
                                _localizationService.Get("SecurityScan.WarningAiReview"),
                                currentSelectedMod.VtAiReviewSummary);
                        }
                        if (!string.IsNullOrWhiteSpace(currentSelectedMod.VtPermalink))
                        {
                            warningMessage += "\n\n" + string.Format(
                                _localizationService.Get("SecurityScan.WarningPermalink"),
                                currentSelectedMod.VtPermalink);
                        }

                        bool proceed = await ShowConfirmDialogAsync(warningMessage, warningTitle);
                        if (!proceed)
                        {
                            AppDiagnostics.Write(
                                $"[Install] Użytkownik anulował instalację moda {currentSelectedMod.Name} z powodu ostrzeżenia VT.");
                            return OperationOutcome.Cancelled;
                        }
                    }
                    // ── Koniec security gate ──

                    if (platform.Equals("epic", StringComparison.OrdinalIgnoreCase))
                    {
                        installResult = await InstallEpicModAsync(currentSelectedMod, installConfig);
                        success = installResult.Success;
                    }
                    else
                    {
                        installResult = await InstallSteamModAsync(currentSelectedMod, installConfig, allConfigs);
                        success = installResult.Success;
                    }

                    if (success)
                    {
                        await PersistInstalledVersionStateAsync(
                            currentSelectedMod.Id,
                            installConfig.ModVersion,
                            disableAutoUpdatePrompt: false,
                            pinnedInstallVersion: null,
                            installedIsBeta: false);
                    }
                }
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[Install] Exception: {ex.Message}");
                // E6: surowy wyjątek tylko do logu (Szczegóły); zdanie główne = bezpieczny komunikat.
                installResult = ModInstallResult.Failed(
                    _localizationService.Get("Dialogs.Error.InstallFailed"),
                    new[] { ex.ToString() });
                success = false;
            }

            return success ? OperationOutcome.Succeeded : OperationOutcome.Failed;
            });

            // Odmowa (karta zajęta) i anulowanie: bez panelu, komunikat (jeśli trzeba) już był.
            if (outcome is OperationOutcome.Busy or OperationOutcome.Cancelled)
                return false;

            if (success && showPostInstallFlow && modConfig != null)
                await ShowPostInstallFlowAsync(currentSelectedMod, modConfig);
            // SUS-49 C6: kolejka bulk (showPostInstallFlow: false) pokazuje jedno podsumowanie na końcu. Panel błędu dla
            // każdej pozycji nadpisywał poprzedni i był ustawiany z wątku puli.
            else if (!success && showPostInstallFlow)
                await ShowPostInstallFailureFlowAsync(currentSelectedMod, installResult,
                    retry: () => InstallModItemAsync(currentSelectedMod));

            return success;
        }

        /// <summary>
        /// Instalacja moda z wyborem wersji - pokazuje dialog wyboru wersji przed instalacją
        /// </summary>
        private async Task InstallWithVersionSelection()
        {
            if (_isInitializing)
                return;

            if (SelectedMod == null || SelectedMod.IsInstalling)
                return;

            try
            {
                // Pobierz konfigurację moda
                var configService = new ConfigService();
                var allConfigs = configService.LoadConfig();
                var modConfig = allConfigs.FirstOrDefault(c => c.ModName == SelectedMod.Name);

                if (modConfig == null)
                {
                    await _userInteractionService.ShowErrorAsync(
                        _localizationService.Get("ModOperations.ConfigNotFound"),
                        _localizationService.Get("MainWindow.ErrorTitle"));
                    return;
                }

                // Pobierz konfigurację aplikacji
                var configuration = _configuration ?? App.GetService<IConfiguration>();

                // Utwórz ViewModel dialogu
                var versionSelectionVM = new VersionSelectionViewModel(modConfig, configuration, _localizationService);

                var selectedVersion = await ShowVersionSelectionModalAsync(versionSelectionVM);

                if (selectedVersion == null)
                {
                    AppDiagnostics.Write("[InstallWithVersionSelection] Użytkownik anulował wybór wersji");
                    return;
                }

                AppDiagnostics.Write($"[InstallWithVersionSelection] Wybrano wersję: {selectedVersion.ModVersion}");

                // Zainstaluj wybraną wersję
                await InstallSpecificVersionAsync(SelectedMod, modConfig, selectedVersion, allConfigs);
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[InstallWithVersionSelection] Błąd: {ex.Message}");
                await _userInteractionService.ShowErrorAsync(
                    _localizationService.Get("ModOperations.InstallError"),
                    _localizationService.Get("MainWindow.ErrorTitle"));
            }
        }

        /// <summary>
        /// Instaluje konkretną wersję moda
        /// </summary>
        private async Task InstallSpecificVersionAsync(
            ModItem modItem,
            ModConfiguration modConfig,
            ModVersionHistory selectedVersion,
            List<ModConfiguration> allConfigs)
        {
            bool success = false;
            ModInstallResult? installResult = null;

            // Rezerwacja, IsInstalling i licznik na wątku UI oraz sprzątanie: OperationRunner (patrz InstallModItemAsync).
            var outcome = await Operations.RunAsync(new ModItemOperationTarget(modItem), new OperationOptions
            {
                CountsAsInstallation = true,
                OnBusy = () =>
                {
                    ToastService.ShowWarning(_localizationService.Get("ModOperations.ModBusy"));
                    return Task.CompletedTask;
                },
                After = async _ =>
                {
                    // Jeśli to była ostatnia instalacja, pokaż wszystkie oczekujące dialogi DLL
                    await ShowPendingDllDialogsIfNeeded();
                    // Odśwież statystyki status bara
                    await RefreshStatusBarAsync();
                }
            }, async () =>
            {
            try
            {
                // Nadpisz wersję w konfiguracji moda
                var tempModConfig = new ModConfiguration
                {
                    Id = modConfig.Id,
                    ModName = modConfig.ModName,
                    ModType = modConfig.ModType,
                    ModVersion = selectedVersion.ModVersion,
                    AmongVersion = selectedVersion.AmongVersion,
                    GitHubRepoOrLink = selectedVersion.GitHubRepoOrLink ?? modConfig.GitHubRepoOrLink,
                    EpicGitHubRepoOrLink = selectedVersion.EpicGitHubRepoOrLink ?? modConfig.EpicGitHubRepoOrLink,
                    Description = modConfig.Description,
                    PngFileName = modConfig.PngFileName,
                    DllInstallPath = modConfig.DllInstallPath,
                    // Instalator Epic liczy folder instalacji z modConfig.InstallPath. Zgubienie go
                    // przestawia cel na katalog domyślny, czyli na instalację innego moda (SUS-58).
                    InstallPath = modConfig.InstallPath
                };

                // Platforma ustalona raz i sprawdzona przed liczeniem celu oraz transakcją; odmowa
                // przy braku lub niezrozumiałej wartości zamiast cichego wybrania Steam (SUS-44).
                // Czytamy ustawienia bezpośrednio: stary helper maskuje błąd odczytu i zwraca Steam.
                // Bez return w catch: finally musi dalej sprzątać liczniki, a komunikat ma pokazać
                // istniejący flow błędu PO finally (ten sam co dla każdej innej porażki).
                string? platform = null;
                try
                {
                    platform = ModInstallTargetResolver.ReadPlatform(
                        () => _userSettingsService.LoadUserSettings().Mode);
                }
                catch (Exception ex)
                {
                    AppDiagnostics.Write($"[InstallSpecificVersion] Platform settings read failed: {ex}");
                    installResult = ModInstallResult.Failed(
                        _localizationService.Get("Updates.PlatformUnknown"),
                        new[] { ex.ToString() });
                }

                if (platform is null)
                {
                    // Pomiń cel i transakcję: nieznana platforma nie może wybrać folderu ani nic zapisać.
                }
                else
                {
                    // Cel liczony dokładnie tak jak w ścieżce aktualizacji: transakcja zabezpiecza ten katalog,
                    // a instalator dostaje go jako PreparedInstallTarget, więc nie wolno mu skasować innego.
                    string target = ModInstallTargetResolver.Resolve(platform, tempModConfig);

                    // Kod błędu instalatora: odmowa straży celu (mod_target_mismatch) musi mieć własne zdanie,
                    // inaczej użytkownik dostaje ogólne „spróbuj ponownie" bez wskazania, co sprawdzić.
                    string? installFailureCode = null;
                    var transactionLog = new BufferingDiagnosticsOutput(new DebugDiagnosticsOutput());

                    // Transakcja zastępuje cały katalog, a instalator zapisuje mapę bez dodatków DLL.
                    // Dodatki z mapy odtwarzamy jak w aktualizacji; gdy nie wszystkie wróciły (albo mapy
                    // nie da się odczytać), kopia starego katalogu zostaje i użytkownik dostaje jej ścieżkę.
                    var configService = new ConfigService();
                    var addonPreservationService = new FullModAddonPreservationService(
                        configService, new DllModificationService(configService, transactionLog), transactionLog);
                    FullModAddonSnapshot? addonSnapshot;
                    try
                    {
                        addonSnapshot = await addonPreservationService.CaptureFromInstallationMapAsync(new ModConfiguration
                        {
                            Id = modItem.Id, ModName = modItem.Name, ModType = "full",
                            ModVersion = modConfig.ModVersion, InstallPath = target
                        });
                    }
                    catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
                    {
                        addonSnapshot = FullModAddonSnapshot.Empty(modItem.Id, modItem.Name, target);
                    }
                    catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException)
                    {
                        transactionLog.Write($"[InstallSpecificVersion] Nie da się odczytać dodatków z mapy instalacji: {ex.Message}");
                        addonSnapshot = null;
                    }
                    bool keepPreviousCopy = addonSnapshot == null;

                    var transaction = await new ModInstallTransaction(transactionLog).RunAsync(target, async () =>
                    {
                        ModInstallResult installed = platform.Equals("epic", StringComparison.OrdinalIgnoreCase)
                            ? await InstallEpicModAsync(modItem, tempModConfig, target)
                            : await InstallSteamModAsync(modItem, tempModConfig, allConfigs, target);

                        installResult = installed;
                        installFailureCode = installed.ErrorCode;
                        if (!installed.Success)
                            return false;

                        if (addonSnapshot != null)
                        {
                            var reloaded = configService.LoadConfig();
                            var installedConfig = reloaded.FirstOrDefault(c => c.Id == modItem.Id && modItem.Id > 0)
                                ?? reloaded.FirstOrDefault(c => c.ModName == modItem.Name);
                            if (installedConfig == null)
                            {
                                keepPreviousCopy = !addonSnapshot.IsEmpty;
                            }
                            else
                            {
                                var restoreResult = await addonPreservationService.RestoreToFullModAsync(installedConfig, addonSnapshot, platform);
                                keepPreviousCopy = restoreResult.HasProblems;
                            }
                        }
                        // Przypięcie wybranej wersji przed zatwierdzeniem transakcji: po skasowaniu kopii
                        // nieudany zapis zostawiłby betę bez przypięcia, a użytkownik widziałby sukces (SUS-66).
                        bool installedOlderThanLatest = !string.Equals(
                            selectedVersion.ModVersion,
                            modConfig.ModVersion,
                            StringComparison.OrdinalIgnoreCase);

                        // 3.1-11: świadoma instalacja bety jest jednorazowa, więc nie pozwalamy
                        // auto-aktualizacji cicho podmienić jej na stabilną ani na kolejną betę.
                        bool pinInstalledVersion = selectedVersion.IsBeta || installedOlderThanLatest;

                        return await InstalledVersionState.PersistAndVerifyAsync(
                            target,
                            selectedVersion.ModVersion,
                            disableAutoUpdatePrompt: pinInstalledVersion,
                            pinnedInstallVersion: pinInstalledVersion ? selectedVersion.ModVersion : null,
                            installedIsBeta: selectedVersion.IsBeta,
                            transactionLog);
                    }, new ModInstallTransaction.ExpectedOwner(modItem.Id, modItem.Name),
                    keepBackupOnSuccess: () => keepPreviousCopy);

                    if (transaction.Outcome == ModInstallTransaction.Outcome.Success && transaction.RecoveryPath != null)
                    {
                        string keptPath = transaction.RecoveryPath;
                        await Dispatcher.UIThread.InvokeAsync(() => ToastService.ShowWarning(
                            _localizationService.GetFormatted("ModOperations.VersionChangeAddonsKept", keptPath)));
                    }

                    success = transaction.Outcome == ModInstallTransaction.Outcome.Success;
                    if (!success)
                    {
                        // Decyduje wynik transakcji (co się stało z folderem moda), a nie surowy komunikat Core.
                        var details = new List<string>();
                        if (installResult != null) details.AddRange(installResult.LogLines);
                        details.AddRange(transactionLog.Lines);
                        if (transaction.ErrorMessage != null) details.Add(transaction.ErrorMessage);

                        installResult = ModInstallResult.Failed(
                            InstallTransactionFailureMessage(transaction, target, installFailureCode,
                                MapDownloadVerificationMessage(installFailureCode) ?? installResult?.ErrorMessage),
                            details,
                            transaction.Code ?? installFailureCode);
                    }

                    if (success)
                    {
                        await RefreshModsListAsync(checkUpdates: false);
                        SelectedMod = Mods.FirstOrDefault(m => m.Id == modItem.Id);
                    }
                }
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[InstallSpecificVersion] Exception: {ex.Message}");
                // E6: surowy wyjątek tylko do logu (Szczegóły); zdanie główne = bezpieczny komunikat.
                installResult = ModInstallResult.Failed(
                    _localizationService.Get("Dialogs.Error.InstallFailed"),
                    new[] { ex.ToString() });
                success = false;
            }
            });

            if (outcome == OperationOutcome.Busy)
                return;

            if (success)
                await ShowPostInstallFlowAsync(modItem, modConfig);
            else
                await ShowPostInstallFailureFlowAsync(modItem, installResult,
                    retry: () => InstallSpecificVersionAsync(modItem, modConfig, selectedVersion, allConfigs));
        }

        /// <summary>
        /// Zdanie główne po nieudanym wariancie wersji: mówi co się stało z folderem moda (przywrócony,
        /// nietknięty, częściowo odzyskany), a nie techniczny kod. Ścieżki są w argumentach komunikatów,
        /// które UI pokazuje w szczegółach. Tak samo jak w ścieżce aktualizacji (SUS-20).
        /// </summary>
        private string InstallTransactionFailureMessage(
            ModInstallTransaction.Result transaction,
            string target,
            string? installFailureCode,
            string? installerMessage)
            => transaction.Outcome switch
            {
                ModInstallTransaction.Outcome.RollbackPartial => _localizationService.GetFormatted(
                    "Updates.TransactionPartial", transaction.RecoveryPath ?? transaction.BackupPath ?? target),
                ModInstallTransaction.Outcome.Blocked when transaction.Code == "mod_target_not_owned" =>
                    _localizationService.GetFormatted("Updates.TransactionNotOwned", target),
                ModInstallTransaction.Outcome.Blocked when transaction.Code == "mod_backup_failed" =>
                    _localizationService.GetFormatted("Updates.TransactionBlockedBackup", target),
                ModInstallTransaction.Outcome.Blocked =>
                    _localizationService.GetFormatted("Updates.TransactionBlocked", target),
                // Straż celu odmówiła czyszczenia: instalator policzył inny folder niż przygotowany.
                _ when installFailureCode == DownloadVerificationCodes.TargetMismatch =>
                    _localizationService.Get("Updates.TargetMismatch"),
                // Bez kopii nie było czego przywracać (pierwsza instalacja w tym folderze) — nie kłam,
                // że poprzednia wersja wróciła; zostaw powód podany przez instalatora.
                _ when transaction.BackupPath == null =>
                    installerMessage ?? _localizationService.Get("Dialogs.Error.InstallFailed"),
                _ => _localizationService.Get("Updates.TransactionRolledBack")
            };

        /// <summary>
        /// 3.1-11: domyślna instalacja nie może po cichu wybrać bety. Jeśli katalog
        /// oznacza bieżącą wersję jako beta, celujemy w zadeklarowane stabilne wydanie.
        /// Gdy brak wiarygodnych danych, zostawiamy konfigurację bez zmian.
        /// </summary>
        private static ModConfiguration ResolveDefaultStableRelease(ModConfiguration modConfig)
        {
            if (!modConfig.IsBeta)
                return modConfig;

            var stable = modConfig.AvailableReleases.FirstOrDefault(r =>
                    !r.IsBeta &&
                    (string.IsNullOrWhiteSpace(modConfig.LatestStableVersion) ||
                     string.Equals(r.Version, modConfig.LatestStableVersion, StringComparison.OrdinalIgnoreCase)))
                ?? modConfig.AvailableReleases.FirstOrDefault(r => !r.IsBeta);

            if (stable is null)
                return modConfig;

            return new ModConfiguration
            {
                Id = modConfig.Id,
                ModName = modConfig.ModName,
                ModType = modConfig.ModType,
                ModVersion = stable.Version,
                AmongVersion = stable.AmongVersion,
                GitHubRepoOrLink = modConfig.GitHubRepoOrLink,
                EpicGitHubRepoOrLink = modConfig.EpicGitHubRepoOrLink,
                Description = modConfig.Description,
                PngFileName = modConfig.PngFileName,
                DllInstallPath = modConfig.DllInstallPath,
                // Bez InstallPath instalator przeliczyłby cel na katalog domyślny i przy reinstalacji
                // moda zainstalowanego gdzie indziej skasowałby cudzy folder.
                InstallPath = modConfig.InstallPath,
                IsBeta = false,
                LatestStableVersion = modConfig.LatestStableVersion,
                LatestBetaVersion = modConfig.LatestBetaVersion,
                AvailableReleases = modConfig.AvailableReleases
            };
        }

        private async Task<ModInstallResult> InstallEpicModAsync(
            ModItem currentSelectedMod,
            ModConfiguration modConfig,
            string? preparedTarget = null)
        {
            var diagnosticsOutput = new BufferingDiagnosticsOutput(new UIDiagnosticsOutput((message) =>
            {
                AppDiagnostics.Write($"[Install Epic] {message}");
            }));

            var epicUserInteraction = new EpicUserInteractionAdapter(_userInteractionService);
            var epicManager = new EpicVersionManager(diagnosticsOutput, epicUserInteraction);
            // Instalatorowi wolno czyścić tylko folder przygotowany przez transakcję; null = wywołanie
            // bez transakcji, czyli dzisiejsze zachowanie (kasuje liczony przez siebie folder).
            epicManager.PreparedInstallTarget = preparedTarget;

            // Wyczyść log przed instalacją
            epicManager.ClearLegendaryLog();

            // Subskrybuj progress
            epicManager.ProgressChanged += (percentage, message) =>
            {
                Dispatcher.UIThread.InvokeAsync(() =>
                {
                    currentSelectedMod.InstallProgress = percentage;
                    currentSelectedMod.InstallStatusMessage = message;
                    AppDiagnostics.Write($"[Epic Progress] {percentage}% - {message}");
                });
            };

            // Subskrybuj prędkość pobierania z legendary
            epicManager.SpeedChanged += (speed) =>
            {
                Dispatcher.UIThread.InvokeAsync(() =>
                {
                    currentSelectedMod.DownloadSpeed = speed;
                });
            };

            // Subskrybuj zakończenie instalacji
            epicManager.InstallationCompleted += (completedModConfig) =>
            {
                Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    AppDiagnostics.Write($"🔍 DEBUG: InstallationCompleted callback for: {completedModConfig.ModName}");
                    await RefreshModsListAsync();
                    SelectedMod = Mods.FirstOrDefault(m => m.Name == completedModConfig.ModName);
                });
            };

            try
            {
                AppDiagnostics.Write($"🔍 DEBUG: Calling ModifyEpicAsync for {modConfig.ModName}");
                var epicResult = await epicManager.ModifyEpicAsync(modConfig);
                AppDiagnostics.Write($"🔍 DEBUG: ModifyEpicAsync returned {epicResult}");

                return epicResult
                    ? ModInstallResult.Succeeded(diagnosticsOutput.Lines)
                    : ModInstallResult.Failed(
                        MapDownloadVerificationMessage(epicManager.LastFailureCode)
                            ?? _localizationService.Get("Dialogs.Error.InstallFailed"),
                        diagnosticsOutput.Lines,
                        epicManager.LastFailureCode);
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"🔍 DEBUG: ModifyEpicAsync threw exception: {ex.Message}");
                diagnosticsOutput.Write($"[Install Epic] Exception: {ex.Message}");
                // E6: surowy wyjątek jest już w logu (Szczegóły); nie pokazuj go jako zdanie główne.
                return ModInstallResult.Failed(
                    MapDownloadVerificationMessage(ex.Message)
                        ?? MapDownloadVerificationMessage(epicManager.LastFailureCode)
                        ?? _localizationService.Get("Dialogs.Error.InstallFailed"),
                    diagnosticsOutput.Lines,
                    epicManager.LastFailureCode);
            }
        }

        private string? MapDownloadVerificationMessage(string? codeOrMessage)
        {
            if (string.IsNullOrWhiteSpace(codeOrMessage))
                return null;

            return codeOrMessage switch
            {
                DownloadVerificationCodes.HashMismatch =>
                    _localizationService.Get("Security.DownloadHashMismatch"),
                DownloadVerificationCodes.HashMissing =>
                    _localizationService.Get("Security.DownloadHashMissing"),
                DownloadVerificationCodes.ToolHashMismatch =>
                    _localizationService.Get("Security.ToolHashMismatch"),
                DownloadVerificationCodes.ToolDownloadFailed =>
                    _localizationService.Get("Security.ToolDownloadFailed"),
                DownloadVerificationCodes.ArtifactVerificationFailed =>
                    _localizationService.Get("Security.ArtifactVerificationFailed"),
                // Straż celu: instalator policzył inny folder niż przygotowany, więc nic nie usunął.
                DownloadVerificationCodes.TargetMismatch =>
                    _localizationService.Get("Updates.TargetMismatch"),
                DownloadVerificationCodes.TargetUndeclared =>
                    _localizationService.Get("Updates.TargetUndeclared"),
                _ => null
            };
        }

        private async Task<ModInstallResult> InstallSteamModAsync(
            ModItem currentSelectedMod,
            ModConfiguration modConfig,
            System.Collections.Generic.List<ModConfiguration> allConfigs,
            string? preparedTarget = null)
        {
            var progressReporter = new UIProgressReporter((percentage, message) =>
            {
                currentSelectedMod.InstallProgress = percentage;
                currentSelectedMod.InstallStatusMessage = message;
            });

            var logCollector = new BufferingDiagnosticsOutput(new UIDiagnosticsOutput(message =>
            {
                AppDiagnostics.Write($"[Install Steam] {message}");
            }));

            var configuration = _configuration ?? App.GetService<IConfiguration>();

            var modManager = new ModManager(configuration);
            // Tak jak po stronie Epic: instalatorowi wolno czyścić tylko folder przygotowany przez transakcję.
            modManager.PreparedInstallTarget = preparedTarget;

            try
            {
                var callbacks = CreateModManagerCallbacks();

                var result = ModifyOverride is { } modify
                    ? await modify(modConfig, allConfigs, preparedTarget, logCollector)
                    : await modManager.ModifyAsync(
                    modConfig,
                    allConfigs,
                    progressReporter,
                    logCollector,
                    callbacks,
                    "steam",
                    onSpeedUpdate: (speed) =>
                    {
                        Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            currentSelectedMod.DownloadSpeed = speed;
                        });
                    });

                if (!result.Success)
                {
                    return ModInstallResult.Failed(
                        MapDownloadVerificationMessage(result.ErrorCode)
                            ?? result.ErrorMessage
                            ?? _localizationService.Get("Dialogs.Error.InstallFailed"),
                        logCollector.Lines,
                        result.ErrorCode);
                }

                var installedConfig = allConfigs.FirstOrDefault(c => c.Id == modConfig.Id);

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    currentSelectedMod.InstallPath = installedConfig?.InstallPath ?? modConfig.InstallPath;
                });

                RefreshModsSortingKeepSelection(currentSelectedMod);
                return ModInstallResult.Succeeded(logCollector.Lines);
            }
            catch (Exception ex)
            {
                logCollector.Write($"[Install Steam] Exception: {ex.Message}");
                // E6: surowy wyjątek tylko do logu (Szczegóły); zdanie główne = bezpieczny komunikat.
                return ModInstallResult.Failed(
                    _localizationService.Get("Dialogs.Error.InstallFailed"),
                    logCollector.Lines);
            }
        }

        private async Task<ModVersionHistory?> ShowVersionSelectionModalAsync(VersionSelectionViewModel versionSelectionVM)
        {
            var completion = new TaskCompletionSource<ModVersionHistory?>(TaskCreationOptions.RunContinuationsAsynchronously);

            EventHandler<ModVersionHistory?>? onVersionSelected = null;
            EventHandler? onCancelled = null;

            onVersionSelected = (_, version) => completion.TrySetResult(version);
            onCancelled = (_, _) => completion.TrySetResult(null);

            versionSelectionVM.VersionSelected += onVersionSelected;
            versionSelectionVM.Cancelled += onCancelled;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                IsInfoPanelVisible = false;
                IsAdditionalActionsVisible = false;
                IsDllModificationsVisible = false;
                IsSUStatsConfigVisible = false;
                IsAppSettingsVisible = false;
                IsRepairOptionsVisible = false;
                IsDllInstallDialogVisible = false;
                IsDllSelectionModalVisible = false;

                VersionSelectionModalViewModel = versionSelectionVM;
                IsVersionSelectionModalVisible = true;
            });

            var selectedVersion = await completion.Task;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                IsVersionSelectionModalVisible = false;
                VersionSelectionModalViewModel = null;
                this.RaisePropertyChanged(nameof(IsModPanelVisible));
            });

            versionSelectionVM.VersionSelected -= onVersionSelected;
            versionSelectionVM.Cancelled -= onCancelled;
            versionSelectionVM.Dispose();

            return selectedVersion;
        }

        private void ShowDllSelectionFromSelectedMod()
        {
            if (SelectedMod == null || string.IsNullOrEmpty(SelectedMod.InstallPath))
            {
                return;
            }

            string platform = DeterminePlatform().ToLower();
            ShowDllSelectionWindow(SelectedMod, platform);
        }

        private void ShowDllSelectionWindow(ModItem mod, string platform)
        {
            lock (_installationLock)
            {
                if (_activeInstallationsCount > 0 || IsDllSelectionModalVisible)
                {
                    // Jeśli są aktywne instalacje, dodaj dialog do kolejki
                    _pendingDllDialogs.Add((mod, platform));
                    AppDiagnostics.Write($"[DLL Dialog] Dodano do kolejki: {mod.Name} ({platform}). Oczekujących dialogów: {_pendingDllDialogs.Count}");
                    return;
                }
            }

            // Jeśli nie ma aktywnych instalacji, pokaż dialog od razu
            ShowDllSelectionWindowInternal(mod, platform);
        }

        private void ShowDllSelectionWindowInternal(ModItem mod, string platform)
        {
            AppDiagnostics.Write($"[DLL Dialog] Pokazywanie okna dla: {mod.Name} ({platform})");
            
            // Załaduj świeżą konfigurację z pliku, aby mieć aktualne InstallPath
            var allConfigs = ConfigManager.LoadConfig();
            var targetModConfig = allConfigs.FirstOrDefault(c => c.Id == mod.Id);
            
            if (targetModConfig == null)
            {
                AppDiagnostics.Write($"[DLL Dialog] ⚠️ Nie znaleziono konfiguracji dla moda {mod.Name} (ID: {mod.Id})");
                return;
            }
            
            AppDiagnostics.Write($"[DLL Dialog] Załadowano konfigurację: InstallPath = {targetModConfig.InstallPath}");

            // Uwaga: nie wołamy CloseDllSelectionModal() tutaj, ponieważ
            // modal nie jest widoczny w momencie wywołania — ShowDllSelectionWindowInternal
            // jest zawsze wołane gdy IsDllSelectionModalVisible == false
            // (z queue lub z ShowDllSelectionWindow z guardem). Wywołanie
            // CloseDllSelectionModal() powodowało flashowanie UI (najpierw false, potem true)
            // i w niektórych przypadkach dialog zamykał się natychmiast.

            var dllSelectionVm = new DllModSelectionViewModel(
                _dllModificationService,
                targetModConfig, // Użyj świeżo załadowanej konfiguracji zamiast konwersji z ModItem
                platform,
                _configuration, // Przekaż konfigurację dla CompatibilityService
                _diagnosticsOutput // Przekaż diagnostykę dla CompatibilityService
            );
            dllSelectionVm.CloseRequested += OnDllSelectionCloseRequested;
            DllSelectionModalViewModel = dllSelectionVm;

            IsPaneOpen = false;
            IsInfoPanelVisible = false;
            IsAdditionalActionsVisible = false;
            IsDllModificationsVisible = false;
            IsSUStatsConfigVisible = false;
            IsAppSettingsVisible = false;
            IsRepairOptionsVisible = false;
            IsDllInstallDialogVisible = false;
            IsDllSelectionModalVisible = true;

            this.RaisePropertyChanged(nameof(IsModPanelVisible));
            AppDiagnostics.Write($"DEBUG {platform} Path: {targetModConfig.InstallPath}");
        }

        /// <summary>
        /// Sprawdza czy dialog poinstalacyjny ma być pominięty (flag DontShowPostInstallDialog).
        /// </summary>
        private async Task<bool> IsPostInstallDialogSuppressedAsync(ModItem modItem)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(modItem.InstallPath))
                    return false;

                var installMap = await InstallationMapManager.LoadInstallationMapAsync(modItem.InstallPath);
                return installMap?.FullMod?.DontShowPostInstallDialog ?? false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Współdzielony flow poinstalacyjny: odświeża listę, pokazuje modal sukcesu i opcjonalnie toast.
        /// Toast pokazywany TYLKO gdy dialog jest pominięty (DontShowAgain).
        /// </summary>
        private async Task ShowPostInstallFlowAsync(ModItem modItem, ModConfiguration? modConfig)
        {
            await RefreshModsListAsync(checkUpdates: false);
            SelectedMod = Mods.FirstOrDefault(m => m.Id == modItem.Id);
            if (SelectedMod != null)
                IsModContentVisible = true;

            string platform = DeterminePlatform();
            bool supportsDll = !string.IsNullOrEmpty(modConfig?.DllInstallPath);
            bool dialogSuppressed = await IsPostInstallDialogSuppressedAsync(modItem);

            if (dialogSuppressed)
            {
                // Toast tylko gdy dialog pominięty — bo modal sam w sobie jest powiadomieniem
                ToastService.ShowSuccess(
                    _localizationService.GetFormatted("Toast.ModInstalled", modItem.Name),
                    _localizationService.GetFormatted("Toast.ModInstalledDesc", modItem.ModVersion));
                return;
            }

            // Pokaż modal inline (jak DLL selection, a nie osobne okienko)
            bool isPinnedVersion = SelectedMod?.IsPinnedVersionInstall == true;
            var vm = new PostInstallSuccessViewModel(
                modItem.Name,
                modItem.Id,
                modItem.ModVersion,
                supportsDll,
                _localizationService,
                defaultAutoUpdateEnabled: !isPinnedVersion,
                showAutoUpdateCheckbox: !isPinnedVersion);
            vm.CloseRequested += OnPostInstallSuccessCloseRequested;
            vm.ChangelogRequested += OnPostInstallChangelogRequested;
            IsLaunchDiagnosticsVisible = false;
            IsPostInstallFailureVisible = false;
            PostInstallFailureViewModel = null;
            PostInstallSuccessViewModel = vm;
            IsPostInstallSuccessVisible = true;
        }

        /// <summary>E6: flow ponowienia instalacji po błędzie (ten sam wariant instalacji).</summary>
        private Func<Task>? _postInstallFailureRetry;

        private async Task ShowPostInstallFailureFlowAsync(ModItem modItem, ModInstallResult? installResult, Func<Task>? retry = null)
        {
            await RefreshModsListAsync(checkUpdates: false);
            SelectedMod = Mods.FirstOrDefault(m => m.Id == modItem.Id) ?? modItem;
            if (SelectedMod != null)
                IsModContentVisible = true;

            var errorMessage = installResult?.ErrorMessage
                ?? _localizationService.Get("Dialogs.Error.InstallFailed");
            var logText = installResult?.GetLogText() ?? string.Empty;

            var vm = new PostInstallFailureViewModel(
                modItem.Name,
                errorMessage,
                logText,
                _localizationService);
            vm.CloseRequested += OnPostInstallFailureCloseRequested;
            vm.AiSupportRequested += OnPostInstallFailureAiSupportRequested;
            vm.RetryRequested += OnPostInstallFailureRetryRequested;
            _postInstallFailureRetry = retry;
            IsLaunchDiagnosticsVisible = false;
            IsPostInstallSuccessVisible = false;
            PostInstallSuccessViewModel = null;
            PostInstallFailureViewModel = vm;
            IsPostInstallFailureVisible = true;
        }

        private void OnPostInstallFailureAiSupportRequested(object? sender, EventArgs e)
        {
            if (sender is not PostInstallFailureViewModel vm)
                return;

            vm.AiSupportRequested -= OnPostInstallFailureAiSupportRequested;
            vm.CloseRequested -= OnPostInstallFailureCloseRequested;
            vm.RetryRequested -= OnPostInstallFailureRetryRequested;
            _postInstallFailureRetry = null;

            IsPostInstallFailureVisible = false;
            PostInstallFailureViewModel = null;
            ShowAiSupportForInstallFailure(vm.ModName, vm.Message, vm.LogText);
        }

        private void OnPostInstallFailureRetryRequested(object? sender, EventArgs e)
        {
            if (sender is not PostInstallFailureViewModel vm)
                return;

            vm.AiSupportRequested -= OnPostInstallFailureAiSupportRequested;
            vm.CloseRequested -= OnPostInstallFailureCloseRequested;
            vm.RetryRequested -= OnPostInstallFailureRetryRequested;

            var retry = _postInstallFailureRetry;
            _postInstallFailureRetry = null;
            IsPostInstallFailureVisible = false;
            PostInstallFailureViewModel = null;

            if (retry != null)
                _ = retry();
        }

        private void OnPostInstallFailureCloseRequested(object? sender, EventArgs e)
        {
            if (sender is PostInstallFailureViewModel vm)
            {
                vm.AiSupportRequested -= OnPostInstallFailureAiSupportRequested;
                vm.CloseRequested -= OnPostInstallFailureCloseRequested;
                vm.RetryRequested -= OnPostInstallFailureRetryRequested;
                _postInstallFailureRetry = null;
                IsPostInstallFailureVisible = false;
                PostInstallFailureViewModel = null;

                if (SelectedMod != null)
                    IsModContentVisible = true;
            }
        }

        private void OnPostInstallChangelogRequested(object? sender, EventArgs e)
        {
            if (sender is PostInstallSuccessViewModel vm)
            {
                // Otw�rz modal changeloga dla zainstalowanego moda
                _ = OpenModChangelogAsync();
            }
        }

        private void OnPostInstallSuccessCloseRequested(object? sender, EventArgs e)
        {
            if (sender is PostInstallSuccessViewModel vm)
            {
                vm.CloseRequested -= OnPostInstallSuccessCloseRequested;
                vm.ChangelogRequested -= OnPostInstallChangelogRequested;

                // Zapisz flag� "Nie pokazuj wi�cej" jeśli zaznaczona
                if (vm.DontShowAgain && SelectedMod != null && !string.IsNullOrWhiteSpace(SelectedMod.InstallPath))
                {
                    _ = SaveDontShowPostInstallDialogAsync(SelectedMod.InstallPath);
                }

                if (vm.IsAutoUpdateCheckboxVisible && SelectedMod != null)
                {
                    _ = ToggleAutoUpdateAsync(SelectedMod, vm.AutoUpdateEnabled);
                }

                // Ukryj modal
                IsPostInstallSuccessVisible = false;
                PostInstallSuccessViewModel = null;

                // Wykonaj wybraną akcję
                if (vm.Result == PostInstallAction.Launch)
                {
                    _ = LaunchAsync();
                }
                else if (vm.Result == PostInstallAction.AddDll)
                {
                    string platform = DeterminePlatform();
                    ShowDllSelectionWindowInternal(SelectedMod!, platform);
                }
                else if (SelectedMod != null)
                {
                    IsModContentVisible = true;
                }
            }
        }

        /// <summary>
        /// Zapisuje flagę DontShowPostInstallDialog w installation-map.json.
        /// </summary>
        private async Task SaveDontShowPostInstallDialogAsync(string installPath)
        {
            try
            {
                await InstallationMapManager.UpdateInstallationMapAsync(installPath, installMap =>
                {
                    if (installMap.FullMod == null)
                        return false;

                    installMap.FullMod.DontShowPostInstallDialog = true;
                    installMap.FullMod.LastUpdated = DateTime.Now;
                    return true;
                });
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[PostInstall] Błąd podczas zapisywania flagi: {ex.Message}");
            }
        }

        private async Task PersistInstalledVersionStateAsync(
            int modId,
            string? installedVersion,
            bool disableAutoUpdatePrompt,
            string? pinnedInstallVersion,
            bool installedIsBeta = false)
        {
            try
            {
                var configService = new ConfigService();
                var configs = configService.LoadConfig();
                var targetConfig = configs.FirstOrDefault(c => c.Id == modId);

                if (targetConfig == null || string.IsNullOrWhiteSpace(targetConfig.InstallPath))
                {
                    return;
                }

                await InstalledVersionState.PersistAndVerifyAsync(
                    targetConfig.InstallPath, installedVersion, disableAutoUpdatePrompt,
                    pinnedInstallVersion, installedIsBeta, new DebugDiagnosticsOutput());
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[Install] Nie udało się zapisać stanu wersji moda: {ex.Message}");
            }
        }

        private void OnDllSelectionCloseRequested(object? sender, EventArgs e)
        {
            CloseDllSelectionModal();
            ShowNextQueuedDllSelectionIfNeeded();
        }

        private void CloseDllSelectionModal()
        {
            if (DllSelectionModalViewModel != null)
            {
                DllSelectionModalViewModel.CloseRequested -= OnDllSelectionCloseRequested;
                DllSelectionModalViewModel = null;
            }

            IsDllSelectionModalVisible = false;
            RestoreModDetailPanelAfterToolModal();
        }

        private void ShowNextQueuedDllSelectionIfNeeded()
        {
            (ModItem mod, string platform)? nextDialog = null;

            lock (_installationLock)
            {
                if (_activeInstallationsCount > 0 || _pendingDllDialogs.Count == 0 || IsDllSelectionModalVisible)
                {
                    return;
                }

                nextDialog = _pendingDllDialogs[0];
                _pendingDllDialogs.RemoveAt(0);
            }

            ShowDllSelectionWindowInternal(nextDialog.Value.mod, nextDialog.Value.platform);
        }

        private async Task ShowPendingDllDialogsIfNeeded()
        {
            await Dispatcher.UIThread.InvokeAsync(ShowNextQueuedDllSelectionIfNeeded);
        }

        #endregion

        #region Update

        private async Task UpdateSelectedModAsync()
        {
            if (_isInitializing)
                return;

            if (SelectedMod == null || SelectedMod.IsInstalling)
                return;

            var currentSelectedMod = SelectedMod;
            bool showNoUpdateMessage = false;
            string? successMessage = null;

            // SUS-49 etap 4: rezerwacja moda i blokada karty od sprawdzenia katalogu do końca aktualizacji
            // (wcześniej rezerwacja dopiero w rdzeniu, więc aktualizacja w tle mogła wejść między sprawdzenie a start).
            // Rdzeń wołany bezpośrednio: rezerwację trzyma ten runner, a cofnięcie konfiguracji biegnie w jej trakcie.
            // Licznik instalacji dopiero od faktycznej aktualizacji (review #107): przy liczniku > 0 synchronizacja
            // katalogu pomija przeładowanie listy na stałe, a „Dodaj DLL" trafia do kolejki.
            await Operations.RunAsync(new ModItemOperationTarget(currentSelectedMod), new OperationOptions
            {
                OnBusy = () =>
                {
                    ToastService.ShowWarning(_localizationService.Get("ModOperations.ModBusy"));
                    return Task.CompletedTask;
                },
                OnError = _ => ShowErrorDialogAsync(
                    _localizationService.Get("ModOperations.UpdateError"),
                    _localizationService.Get("ModOperations.UpdateConfigError")),
                After = async _ =>
                {
                    await ShowPendingDllDialogsIfNeeded();
                    await RefreshStatusBarAsync();
                    AvailableUpdatesCount = 0;
                    await CheckForModUpdatesForStatusBarAsync(force: true);
                }
            }, async () =>
            {
                currentSelectedMod.InstallStatusMessage = _localizationService.Get("Updates.CheckingUpdate");
                currentSelectedMod.InstallProgress = 10;

                var configService = new ConfigService();
                var updatedModConfig = await configService.CheckSingleModUpdateAsync(currentSelectedMod.Name);
                if (updatedModConfig == null && configService.CatalogUnavailable)
                {
                    await ShowErrorDialogAsync(
                        _localizationService.Get("Updates.CheckFailedWithoutDetails"),
                        _localizationService.Get("ModOperations.UpdateConfigError"));
                    return OperationOutcome.Failed;
                }
                if (updatedModConfig == null)
                {
                    currentSelectedMod.InstallStatusMessage = _localizationService.Get("ModOperations.NoUpdatesAvailable");
                    currentSelectedMod.InstallProgress = 100;
                    await Task.Delay(1500);
                    showNoUpdateMessage = true;
                    ToastService.ShowInfo(_localizationService.Get("Toast.AllModsUpToDate"));
                    return OperationOutcome.Succeeded;
                }

                string? failureMessage = null;
                bool updated;
                try
                {
                    EnterInstallation(); // podbija licznik jako pierwsze, więc Exit w finally jest zawsze sparowane
                    updated = await UpdateModCoreAsync(currentSelectedMod, null, onFailure: message => failureMessage = message, checkedUpdate: updatedModConfig);
                }
                finally
                {
                    ExitInstallation();
                }

                if (!updated)
                {
                    // Dialog błędu, gdy karta jest jeszcze zablokowana (jak przed migracją).
                    if (failureMessage != null)
                        await ShowErrorDialogAsync(failureMessage, _localizationService.Get("ModOperations.UpdateConfigError"));
                    return OperationOutcome.Failed;
                }

                currentSelectedMod.InstallProgress = 100;
                currentSelectedMod.InstallStatusMessage = _localizationService.Get("ModOperations.UpdateComplete");
                successMessage = _localizationService.GetFormatted("ModOperations.ModUpdatedSuccess", currentSelectedMod.Name, currentSelectedMod.ModVersion);
                ToastService.ShowSuccess(_localizationService.GetFormatted("Toast.ModUpdated", currentSelectedMod.Name, currentSelectedMod.ModVersion));
                RefreshModsSortingKeepSelection(currentSelectedMod);
                return OperationOutcome.Succeeded;
            });

            if (showNoUpdateMessage)
            {
                await ShowMessageAsync(
                    _localizationService.Get("ModOperations.InfoTitle"),
                    _localizationService.GetFormatted("ModOperations.AlreadyLatestVersion", currentSelectedMod.Name));
            }
            else if (successMessage != null)
            {
                await ShowMessageAsync(_localizationService.Get("ModOperations.SuccessTitle"), successMessage);
            }
        }

        #endregion

        #region Uninstall

        private async Task UninstallAsync()
        {
            if (_isInitializing)
                return;

            if (SelectedMod == null || SelectedMod.IsInstalling)
                return;

            var currentSelectedMod = SelectedMod;

            // SUS-49: rezerwacja moda (jak instalacja, aktualizacja i odinstalowanie zbiorcze, C1) i blokada karty
            // na czas decyzji idą przez wspólny runner. Bez licznika instalacji: odświeżenie katalogu pominięte przy
            // liczniku > 0 przepada (StatusBar), a odłożone dialogi DLL czekałyby na następną instalację.
            await Operations.RunAsync(new ModItemOperationTarget(currentSelectedMod), new OperationOptions
            {
                OnBusy = () =>
                {
                    ToastService.ShowWarning(_localizationService.Get("ModOperations.ModBusy"));
                    return Task.CompletedTask;
                },
                OnError = _ => ShowErrorDialogAsync(
                    _localizationService.GetFormatted("ModOperations.UninstallFailed", currentSelectedMod.Name),
                    _localizationService.Get("Dialogs.Error.Title")),
                // Odśwież statystyki status bara
                After = _ => RefreshStatusBarAsync()
            }, async () =>
            {
                if (string.IsNullOrEmpty(currentSelectedMod.InstallPath))
                {
                    AppDiagnostics.Write("Mod nie jest zainstalowany.");
                    return OperationOutcome.Failed;
                }

                if (!ModsInstallPathGuard.IsSafeToDelete(currentSelectedMod.InstallPath, PathSettings.ModsInstallPath))
                {
                    await ShowErrorDialogAsync(
                        _localizationService.GetFormatted("ModOperations.UnsafeUninstallPath", currentSelectedMod.Name, currentSelectedMod.InstallPath),
                        _localizationService.Get("Dialogs.Error.Title"));
                    return OperationOutcome.Failed;
                }

                currentSelectedMod.InstallProgress = 25;
                currentSelectedMod.InstallStatusMessage = _localizationService.Get("ModOperations.StartingUninstall");

                // Pokaż ładny dialog potwierdzenia usunięcia
                bool confirmed = false;
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var dialog = new UninstallConfirmDialog(currentSelectedMod.Name, currentSelectedMod.InstallPath);
                    
                    var uninstallWindow = Services.Desktop.GetMainWindow();
                    if (uninstallWindow != null)
                    {
                        await dialog.ShowDialog(uninstallWindow);
                        confirmed = dialog.Result;
                    }
                });

                if (!confirmed)
                    return OperationOutcome.Cancelled;

                currentSelectedMod.InstallProgress = 25;
                currentSelectedMod.InstallStatusMessage = _localizationService.Get("ModOperations.DeletingFiles");

                // Użyj nowego FileSystemUtilities z Core
                var diagnosticsOutput = new UIDiagnosticsOutput((message) =>
                {
                    AppDiagnostics.Write($"[Uninstall] {message}");
                });

                bool deleteSuccess = await FileSystemUtilities.SafeDeleteDirectoryAsync(
                    currentSelectedMod.InstallPath,
                    currentSelectedMod.Name,
                    diagnosticsOutput,
                    ShowConfirmDialogAsync
                );

                if (!deleteSuccess)
                {
                    await ShowErrorDialogAsync(
                        _localizationService.GetFormatted("ModOperations.IncompleteUninstall", currentSelectedMod.Name, currentSelectedMod.InstallPath),
                        _localizationService.Get("ModOperations.IncompleteUninstallTitle")
                    );

                    // InstallPath zostaje w konfiguracji: mod nadal ma pliki na dysku i da się ponowić odinstalowanie.
                    AppDiagnostics.Write($"OSTRZEŻENIE: Niepełne usunięcie katalogu: {currentSelectedMod.InstallPath}");
                    return OperationOutcome.Failed;
                }

                AppDiagnostics.Write($"Pomyślnie usunięto katalog: {currentSelectedMod.InstallPath}");

                currentSelectedMod.InstallProgress = 75;
                currentSelectedMod.InstallStatusMessage = _localizationService.Get("ModOperations.UpdatingConfig");

                // Aktualizuj konfigurację
                var configService = new ConfigService();
                var configs = configService.LoadConfig();
                var modConfig = configs.FirstOrDefault(c => c.ModName == currentSelectedMod.Name);

                if (modConfig != null)
                {
                    try
                    {
                        var remoteConfigs = await configService.LoadConfigFromApiAsync(diagnosticsOutput);
                        var remoteModConfig = remoteConfigs?.FirstOrDefault(c => c.Id == modConfig.Id);
                        if (remoteModConfig != null)
                        {
                            modConfig.ModVersion = remoteModConfig.ModVersion;
                            modConfig.AmongVersion = remoteModConfig.AmongVersion;
                            modConfig.Description = remoteModConfig.Description;
                            modConfig.GitHubRepoOrLink = remoteModConfig.GitHubRepoOrLink;
                            modConfig.EpicGitHubRepoOrLink = remoteModConfig.EpicGitHubRepoOrLink;
                        }
                    }
                    catch (Exception ex)
                    {
                        AppDiagnostics.Write($"[Uninstall] Nie udało się odświeżyć meta moda z API: {ex.Message}");
                    }

                    modConfig.InstallPath = string.Empty;
                    ConfigManager.SaveConfig(configs);
                }

                // Aktualizuj UI
                currentSelectedMod.InstallPath = string.Empty;
                currentSelectedMod.InstallProgress = 100;
                currentSelectedMod.InstallStatusMessage = _localizationService.Get("ModOperations.UninstallComplete");

                // Odśwież sortowanie bez utraty zaznaczenia
                RefreshModsSortingKeepSelection(currentSelectedMod);

                AppDiagnostics.Write($"[Uninstall] SUCCESS: Odinstalowanie moda '{currentSelectedMod.Name}' zakończone pomyślnie");

                // Powiadomienie toast
                ToastService.ShowInfo(
                    _localizationService.GetFormatted("Toast.ModDeleted", currentSelectedMod.Name));
                return OperationOutcome.Succeeded;
            });
        }

        /// <summary>
        /// Przełącza auto-aktualizację dla wybranego moda i zapisuje stan.
        /// </summary>
        public async Task ToggleAutoUpdateAsync(ModItem modItem, bool enabled)
        {
            try
            {
                if (modItem == null || string.IsNullOrWhiteSpace(modItem.InstallPath))
                    return;

                modItem.AutoUpdateEnabled = enabled;

                await InstallationMapManager.UpdateInstallationMapAsync(modItem.InstallPath, installMap =>
                {
                    if (installMap.FullMod == null)
                        return false;

                    installMap.FullMod.AutoUpdateEnabled = enabled;
                    installMap.FullMod.LastUpdated = DateTime.Now;
                    return true;
                });
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[AutoUpdate] Błąd podczas zapisywania ustawienia: {ex.Message}");
            }
        }

        #endregion
    }
}
