using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Services;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Utilities;
using SUSModder.Core.Models;
using SUSModder.Services;
using SUSModder.Views;
using SUSModder.ViewModels.Helpers;

namespace SUSModder.ViewModels
{
    /// <summary>
    /// Partial class zawierający logikę sprawdzania i przetwarzania aktualizacji modów
    /// </summary>
    public partial class MainWindowViewModel
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _updateFailureDetails = new();

        private sealed record CompletedModUpdate(
            int ModId,
            string ModName,
            string CurrentVersion,
            string NewVersion);
        private DateTime _lastInteractiveModUpdateCheckUtc = DateTime.MinValue;
        private static readonly TimeSpan InteractiveModUpdateCheckCooldown = TimeSpan.FromMinutes(2);

        private bool ShouldRunInteractiveModUpdateCheck()
            => DateTime.UtcNow - _lastInteractiveModUpdateCheckUtc > InteractiveModUpdateCheckCooldown;

        private async Task CheckForModUpdatesAsync()
        {
            try
            {
                _lastInteractiveModUpdateCheckUtc = DateTime.UtcNow;
                var updateManager = new ModUpdateManager();
                var result = await updateManager.CheckForUpdatesAsync();

                if (!result.Success)
                {
                    await ShowErrorDialogAsync(
                        _localizationService.GetFormatted("Updates.CheckFailed", result.ErrorMessage ?? string.Empty),
                        _localizationService.Get("Dialogs.Error.Title"));
                    return;
                }

                // Jeśli config został zaktualizowany, odśwież listę modów
                if (result.ConfigWasUpdated)
                {
                    await RefreshModsListAsync(deferIfToolModalOpen: true);
                }

                // Pokaż dialogi aktualizacji dla każdego moda z dostępną aktualizacją
                if (result.InstalledModUpdates.Any())
                {
                    // Powiadomienie toast o znalezionych aktualizacjach
                    ToastService.ShowInfo(
                        _localizationService.GetFormatted("Toast.ModUpdatesFound", result.InstalledModUpdates.Count));

                    await ProcessUpdatesWithIndividualDialogsAsync(result.InstalledModUpdates);
                }
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"Error during update check: {ex.Message}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Updates.CheckFailedWithoutDetails"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
        }

        /// <summary>
        /// Automatycznie aktualizuje mody z włączoną auto-aktualizacją — w tle, bez dialogów.
        /// Wywoływane z okresowego odświeżania (timer co 5 minut) oraz po sprawdzeniu ręcznym.
        /// Ładuje AutoUpdateEnabled bezpośrednio z Installation Map, aby uniknąć
        /// problemów z timingiem (flaga jest ustawiana asynchronicznie w tle podczas RefreshModsListAsync).
        /// </summary>
        private async Task ProcessAutoUpdatesSilentlyAsync(List<ModUpdateInfo> availableUpdates)
        {
            try
            {
                int updatedCount = 0;

                // 3.1-06: katalog pobieramy raz dla całego przebiegu — bez dodatkowych
                // round-tripów do API dla każdego moda. Okno dryfu to czas przebiegu.
                var catalog = await LoadRemoteCatalogAsync();

                foreach (var modUpdate in availableUpdates)
                {
                    try
                    {
                        // Ładujemy AutoUpdateEnabled bezpośrednio z Installation Map,
                        // aby uniknąć race condition z fire-and-forget taskiem w RefreshModsListAsync
                        bool isAutoUpdateEnabled = await IsModAutoUpdateEnabledAsync(modUpdate.ModName, modUpdate.LocalMod?.InstallPath);

                        if (!isAutoUpdateEnabled)
                        {
                            AppDiagnostics.Write($"[AutoUpdate] {modUpdate.ModName}: auto-aktualizacja wyłączona - pomijam");
                            continue;
                        }

                        // Znajdź ModItem dla aktualizacji (może być null jeśli nie załadowany)
                        var modItem = Mods.FirstOrDefault(m => m.Name == modUpdate.ModName);
                        if (modItem == null)
                        {
                            AppDiagnostics.Write($"[AutoUpdate] {modUpdate.ModName}: ModItem nie znaleziony w kolekcji - pomijam");
                            continue;
                        }

                        // Cicha aktualizacja — bez żadnych dialogów.
                        // 3.1-06: cel jest przypięty do wersji ogłoszonej w tym przebiegu;
                        // przy dryfcie pozycja jest pomijana (bez nowego okna).
                        AppDiagnostics.Write($"[AutoUpdate] {modUpdate.ModName}: rozpoczynam cichą aktualizację ({modUpdate.CurrentVersion} → {modUpdate.NewVersion})");

                        // Toast informacyjny na start (użytkownik widzi co się dzieje)
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            ToastService.ShowInfo(
                                _localizationService.GetFormatted("Toast.ModUpdateStarted", modUpdate.ModName));
                        });

                        bool success = await TryUpdateModSilentlyAsync(modItem, modUpdate, catalog);

                        if (success)
                        {
                            updatedCount++;

                            await Dispatcher.UIThread.InvokeAsync(() =>
                            {
                                ToastService.ShowInfo(
                                    _localizationService.GetFormatted("Toast.ModUpdated", modUpdate.ModName, modUpdate.NewVersion));
                            });

                            AppDiagnostics.Write($"[AutoUpdate] {modUpdate.ModName}: aktualizacja zakończona sukcesem");
                        }
                        else
                        {
                            AppDiagnostics.Write($"[AutoUpdate] {modUpdate.ModName}: aktualizacja nie powiodła się");
                        }
                    }
                    catch (Exception ex)
                    {
                        AppDiagnostics.Write($"[AutoUpdate] Błąd auto-aktualizacji {modUpdate.ModName}: {ex.Message}");
                    }
                }

                if (updatedCount > 0)
                {
                    // Odśwież listę i status (cicho — bez skeletonu i bez zamykania paneli)
                    await RefreshModsListAsync(deferIfToolModalOpen: true);
                    AvailableUpdatesCount = 0;
                    await CheckForModUpdatesForStatusBarAsync(force: true);
                }
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[AutoUpdate] Błąd w ProcessAutoUpdatesSilentlyAsync: {ex.Message}");
            }
        }

        /// <summary>
        /// Sprawdza czy mod ma włączoną auto-aktualizację, ładując ustawienie
        /// bezpośrednio z Installation Map (omija asynchroniczne ładowanie w RefreshModsListAsync).
        /// </summary>
        private async Task<bool> IsModAutoUpdateEnabledAsync(string modName, string? installPath)
        {
            // 1. Najpierw sprawdź w Mods (szybka ścieżka jeśli już załadowane)
            var modItem = Mods.FirstOrDefault(m => m.Name == modName);
            if (modItem != null)
                return modItem.AutoUpdateEnabled;

            // 2. Jeśli nie ma w Mods, spróbuj załadować z Installation Map
            if (!string.IsNullOrWhiteSpace(installPath))
            {
                try
                {
                    var installMap = await InstallationMapManager.LoadInstallationMapAsync(installPath);
                    if (installMap?.FullMod != null)
                        return installMap.FullMod.AutoUpdateEnabled;
                }
                catch (Exception ex)
                {
                    AppDiagnostics.Write($"[AutoUpdate] Błąd ładowania Installation Map dla {modName}: {ex.Message}");
                }
            }

            return false;
        }

        private async Task<UpdateModConfirmDialog?> ShowUpdateModConfirmDialogAsync(ModUpdateInfo updateInfo)
        {
            return await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var dialog = new UpdateModConfirmDialog(updateInfo);
                var mainWindow = Services.Desktop.GetMainWindow();

                if (mainWindow != null)
                {
                    await dialog.ShowDialog(mainWindow);
                    return dialog;
                }

                return null;
            });
        }

        /// <summary>
        /// 3.1-06 — wiąże zatwierdzenie użytkownika z konkretną parą (wersja moda, wersja gry).
        ///
        /// Gdy katalog zmieni się między podglądem a zatwierdzeniem, dialog jest pokazywany
        /// ponownie z nową wersją docelową. Bez ponownego potwierdzenia nie instalujemy
        /// innej wersji — również wtedy, gdy katalog jest chwilowo niedostępny.
        /// </summary>
        private async Task<ApprovedUpdateTarget?> ApproveUpdateTargetAsync(
            ModUpdateInfo modUpdate,
            UpdateModConfirmDialog dialog)
        {
            const int MaxReconfirmations = 1;

            var currentInfo = modUpdate;
            string approvedVersion = dialog.ApprovedTargetVersion ?? modUpdate.NewVersion;
            string? approvedAmongVersion = dialog.ApprovedTargetAmongVersion;

            for (int attempt = 0; attempt <= MaxReconfirmations; attempt++)
            {
                var validation = await RevalidateApprovedUpdateTargetAsync(
                    currentInfo,
                    approvedVersion,
                    approvedAmongVersion);

                var decision = UpdateTargetApproval.Decide(validation);

                if (decision == UpdateTargetApproval.Decision.Approved)
                {
                    return new ApprovedUpdateTarget(currentInfo, approvedVersion, approvedAmongVersion);
                }

                if (decision != UpdateTargetApproval.Decision.RequiresConfirmation)
                {
                    ShowUpdateTargetUnavailable(modUpdate.ModName, validation);
                    return null;
                }

                if (attempt == MaxReconfirmations)
                {
                    ShowUpdateTargetUnavailable(modUpdate.ModName, validation);
                    return null;
                }

                var refreshed = await RefreshUpdateInfoFromCatalogAsync(currentInfo);
                if (refreshed == null)
                {
                    ShowUpdateTargetUnavailable(modUpdate.ModName, validation);
                    return null;
                }

                var reDialog = await ShowUpdateModConfirmDialogAsync(refreshed);
                if (reDialog?.Result != true)
                {
                    // Użytkownik anulował ponowne potwierdzenie — bez zmiany celu.
                    return null;
                }

                currentInfo = refreshed;
                approvedVersion = reDialog.ApprovedTargetVersion ?? refreshed.NewVersion;
                approvedAmongVersion = reDialog.ApprovedTargetAmongVersion;
            }

            // Cel zmienia się w trakcie operacji — przerywamy bez cichej instalacji.
            ShowUpdateTargetUnavailable(modUpdate.ModName, null);
            return null;
        }

        /// <summary>
        /// 3.1-06 — cicha aktualizacja z przypiętą parą (wersja moda, wersja gry).
        ///
        /// Gdy katalog zmieni się po ogłoszeniu aktualizacji, pozycja jest pomijana:
        /// nie instalujemy innej wersji po cichu i nie otwieramy nowego okna
        /// (zasady auto-update pozostają bez zmian).
        /// </summary>
        private async Task<bool> TryUpdateModSilentlyAsync(
            ModItem modItem,
            ModUpdateInfo modUpdate,
            List<ModConfiguration>? catalog = null)
        {
            string pinnedVersion = modUpdate.NewVersion;
            string? pinnedAmongVersion = modUpdate.RemoteMod?.AmongVersion;

            if (IsPinnableVersion(pinnedVersion))
            {
                var validation = ValidateApprovedTargetAgainstCatalog(
                    catalog,
                    modUpdate,
                    pinnedVersion,
                    pinnedAmongVersion);

                if (UpdateTargetApproval.Decide(validation) != UpdateTargetApproval.Decision.Approved)
                {
                    AppDiagnostics.Write(
                        $"[AutoUpdate] {modUpdate.ModName}: wersja docelowa zmieniła się " +
                        $"({pinnedVersion} → {validation.AvailableVersion}) — pomijam pozycję.");
                    ShowUpdateTargetUnavailable(modUpdate.ModName, validation);
                    return false;
                }
            }

            var approvedTarget = new ApprovedUpdateTarget(modUpdate, pinnedVersion, pinnedAmongVersion);
            return await UpdateSingleModWithDialogAsync(
                modItem,
                progressDialog: null,
                approvedTarget: approvedTarget);
        }

        /// <summary>
        /// 3.1-06 — informacja o przerwanej operacji (dryft celu lub brak możliwości
        /// potwierdzenia wersji docelowej). Kanał: toast — bez dodatkowego modala.
        /// </summary>
        private void ShowUpdateTargetUnavailable(string modName, UpdateTargetValidationResult? validation)
        {
            bool changed = validation?.Status == UpdateTargetValidationStatus.TargetChanged;

            string message = changed
                ? _localizationService.GetFormatted(
                    "Toast.ModUpdateTargetChanged",
                    modName)
                : _localizationService.GetFormatted(
                    "Toast.ModUpdateTargetUnavailable",
                    modName);

            AppDiagnostics.Write($"[Update] {message}");

            Dispatcher.UIThread.Post(() => ToastService.ShowWarning(message));
        }

        private async Task ProcessUpdatesWithIndividualDialogsAsync(List<ModUpdateInfo> availableUpdates)
        {
            var successfulUpdates = new List<CompletedModUpdate>();
            var failedUpdates = new List<string>();
            var skippedUpdates = new List<string>();
            var autoUpdatedMods = new List<string>();

            // 3.1-06: katalog dla wykrywania dryftu celu pobieramy raz na przebieg
            // (leniwie — tylko gdy w kolejce jest pozycja auto-update).
            List<ModConfiguration>? catalog = null;
            bool catalogLoaded = false;

            foreach (var modUpdate in availableUpdates)
            {
                try
                {
                    // Stwórz lub znajdź ModItem (potrzebny do sprawdzenia auto-update)
                    var modItem = await GetOrCreateModItemAsync(modUpdate);

                    // Sprawdź czy auto-aktualizacja jest włączona (skip dialog potwierdzenia)
                    bool isAutoUpdate = modItem.AutoUpdateEnabled;

                    // 3.1-06: cel zatwierdzony przez użytkownika (pusta = brak przypięcia).
                    ApprovedUpdateTarget? approvedTarget = null;
                    var effectiveUpdate = modUpdate;

                    if (!isAutoUpdate)
                    {
                        // Pokaż dialog potwierdzenia tylko gdy auto-update jest wyłączone
                        var dialog = await ShowUpdateModConfirmDialogAsync(modUpdate);

                        if (dialog?.Result != true)
                        {
                            skippedUpdates.Add(modUpdate.ModName);
                            continue;
                        }

                        // Zatwierdzenie wiąże operację z konkretną parą (wersja moda, wersja gry).
                        // Gdy cel się zmienił, dialog jest pokazywany ponownie.
                        approvedTarget = await ApproveUpdateTargetAsync(modUpdate, dialog);

                        if (approvedTarget == null)
                        {
                            skippedUpdates.Add(modUpdate.ModName);
                            continue;
                        }

                        effectiveUpdate = approvedTarget.UpdateInfo;
                    }

                    if (isAutoUpdate)
                    {
                        // AUTO-UPDATE: cicha aktualizacja w tle (bez dialogów).
                        // 3.1-06: przy dryfcie celu pozycja jest pomijana, bez nowego okna.
                        if (!catalogLoaded)
                        {
                            catalog = await LoadRemoteCatalogAsync();
                            catalogLoaded = true;
                        }

                        bool success = await TryUpdateModSilentlyAsync(modItem, modUpdate, catalog);

                        if (success)
                        {
                            autoUpdatedMods.Add(modUpdate.ModName);

                            // Toast z informacją o zaktualizowanym modzie
                            await Dispatcher.UIThread.InvokeAsync(() =>
                            {
                                ToastService.ShowInfo(
                                    _localizationService.GetFormatted("Toast.ModUpdated", modUpdate.ModName, modUpdate.NewVersion));
                            });
                        }
                        else
                        {
                            failedUpdates.Add(modUpdate.ModName);
                        }
                    }
                    else
                    {
                        // INTERAKTYWNA AKTUALIZACJA: pokaż dialog postępu
                        UpdateProgressDialog? progressDialog = null;
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            progressDialog = new UpdateProgressDialog(effectiveUpdate.ModName);
                            var mainWindow = Services.Desktop.GetMainWindow();
                            if (mainWindow != null)
                            {
                                progressDialog.Show(mainWindow);
                            }
                        });

                        // Wykonaj aktualizację z przekazaniem dialogu do aktualizacji postępu
                        // oraz zatwierdzoną parą wersji (3.1-06: brak instalacji innego celu).
                        bool success = await UpdateSingleModWithDialogAsync(
                            modItem,
                            progressDialog,
                            approvedTarget: approvedTarget);

                        // Zamknij dialog postępu
                        if (progressDialog != null && progressDialog.IsOpen)
                        {
                            await Dispatcher.UIThread.InvokeAsync(() =>
                            {
                                progressDialog.Close();
                            });
                        }

                        if (success)
                        {
                            successfulUpdates.Add(new CompletedModUpdate(
                                effectiveUpdate.LocalMod?.Id ?? 0,
                                effectiveUpdate.ModName,
                                effectiveUpdate.CurrentVersion,
                                effectiveUpdate.NewVersion));
                        }
                        else
                        {
                            failedUpdates.Add(effectiveUpdate.ModName);
                        }
                    }
                }
                catch (Exception ex)
                {
                    AppDiagnostics.Write($"Error updating {modUpdate.ModName}: {ex.Message}");
                    failedUpdates.Add(modUpdate.ModName);
                }
            }

            // Odśwież listę modów
            await RefreshModsListAsync();

            // Natychmiast wyzeruj licznik dostępnych aktualizacji po udanej aktualizacji
            AvailableUpdatesCount = 0;
            await CheckForModUpdatesForStatusBarAsync(force: true);

            // Pokaż podsumowanie dla interaktywnych aktualizacji
            if (successfulUpdates.Any() || failedUpdates.Any() || skippedUpdates.Any())
            {
                await ShowUpdateSummaryAsync(successfulUpdates, failedUpdates, skippedUpdates);
            }

            // Toast podsumowujący auto-aktualizacje
            if (autoUpdatedMods.Any())
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    ToastService.ShowInfo(
                        _localizationService.GetFormatted("Toast.ModUpdatesAutoUpdated", autoUpdatedMods.Count));
                });
            }
        }

        private async Task ShowUpdateSummaryAsync(
            List<CompletedModUpdate> successful, List<string> failed, List<string> skipped)
        {
            if (successful.Count == 0 && failed.Count == 0 && skipped.Count == 0)
                return;

            var title = _localizationService.Get("MainWindow.UpdateSuccess.Title");
            var messageBuilder = new System.Text.StringBuilder();

            if (successful.Any())
            {
                var successLine = _localizationService.GetFormatted(
                    "MainWindow.UpdateSuccess.SuccessCount", successful.Count);
                messageBuilder.AppendLine(successLine);
                foreach (var update in successful)
                {
                    messageBuilder.AppendLine(
                        $"   • {update.ModName} ({update.CurrentVersion} → {update.NewVersion})");
                }
                messageBuilder.AppendLine();

                // Dodaj informację o changelogu
                var changelogHint = _localizationService.Get(
                    "ModChangelog.Button") + " — " +
                    _localizationService.Get("MainWindow.UpdateSuccess.ChangelogHint");
                messageBuilder.AppendLine(changelogHint);
                messageBuilder.AppendLine();
            }

            if (failed.Any())
            {
                var failLine = _localizationService.GetFormatted(
                    "MainWindow.UpdateSuccess.FailCount", failed.Count);
                messageBuilder.AppendLine(failLine);
                foreach (var failure in failed)
                {
                    messageBuilder.AppendLine($"   • {failure}");
                    if (_updateFailureDetails.TryRemove(failure, out var detail))
                        messageBuilder.AppendLine($"      {detail}");
                }
                messageBuilder.AppendLine();
            }

            if (skipped.Any())
            {
                var skipLine = _localizationService.GetFormatted(
                    "MainWindow.UpdateSuccess.SkipCount", skipped.Count);
                messageBuilder.AppendLine(skipLine);
                foreach (var skippedMod in skipped)
                {
                    messageBuilder.AppendLine($"   • {skippedMod}");
                }
            }

            await ShowMessageAsync(title, messageBuilder.ToString());
        }

        private async Task<ModItem> GetOrCreateModItemAsync(ModUpdateInfo modUpdate)
        {
            var existingModItem = Mods.FirstOrDefault(m => m.Name == modUpdate.ModName);

            if (existingModItem == null)
            {
                var modItem = new ModItem
                {
                    Id = modUpdate.LocalMod?.Id ?? 0,
                    Name = modUpdate.LocalMod?.ModName ?? modUpdate.ModName,
                    ModVersion = modUpdate.LocalMod?.ModVersion ?? modUpdate.CurrentVersion,
                    InstallPath = modUpdate.LocalMod?.InstallPath ?? "",
                    Description = modUpdate.LocalMod?.Description ?? "",
                };

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    Mods.Add(modItem);
                });

                return modItem;
            }

            return existingModItem;
        }

        /// <summary>
        /// Aktualizacja moda przez wspólny runner (SUS-49 etap 4): rezerwacja moda i blokada karty razem, licznik
        /// instalacji, sprzątanie zawsze. Wejście tylko po rezerwacji (IgnoreTargetBusy): flaga karty nie decyduje
        /// o odmowie, a cudzej flagi runner nie zdejmuje. Z oknem postępu karta jest zablokowana bez paska (C1).
        /// Wołający, który sam trzyma rezerwację moda (ręczne „Aktualizuj"), woła <see cref="UpdateModCoreAsync"/>.
        /// </summary>
        private async Task<bool> UpdateSingleModWithDialogAsync(
            ModItem modItem,
            UpdateProgressDialog? progressDialog,
            ApprovedUpdateTarget? approvedTarget = null,
            Action? onTargetDrift = null,
            Action<string>? onFailure = null)
        {
            // Odmowa i wyjątek spoza rdzenia idą tym samym kanałem co błąd aktualizacji (podsumowanie, onFailure),
            // bez cofania konfiguracji: nic jeszcze nie zostało zapisane.
            Task RecordFailure(string key)
            {
                var message = _localizationService.Get(key);
                _updateFailureDetails[modItem.Name] = message;
                onFailure?.Invoke(message);
                return Task.CompletedTask;
            }

            var outcome = await Operations.RunAsync(new ModItemOperationTarget(modItem), new OperationOptions
            {
                CountsAsInstallation = true,
                IgnoreTargetBusy = true,
                ShowProgress = progressDialog == null,
                OnBusy = () => RecordFailure("Updates.ModBusy"),
                OnError = _ => RecordFailure("Updates.TransactionNotStarted"),
                // „Dodaj DLL" kliknięte w trakcie trafia do kolejki (licznik > 0); opróżniamy ją po zejściu licznika.
                After = _ => ShowPendingDllDialogsIfNeeded()
            }, async () => await UpdateModCoreAsync(modItem, progressDialog, approvedTarget, onTargetDrift, onFailure)
                ? OperationOutcome.Succeeded
                : OperationOutcome.Failed);
            return outcome == OperationOutcome.Succeeded;
        }

        /// <summary>
        /// Rdzeń aktualizacji moda: transakcja, kopia zapasowa, cofnięcie konfiguracji i karty po błędzie.
        /// Wołający musi trzymać rezerwację moda i licznik instalacji (runner), bo cofnięcie biegnie w jej trakcie.
        /// </summary>
        private async Task<bool> UpdateModCoreAsync(
            ModItem modItem,
            UpdateProgressDialog? progressDialog,
            ApprovedUpdateTarget? approvedTarget = null,
            Action? onTargetDrift = null,
            Action<string>? onFailure = null,
            ModConfiguration? checkedUpdate = null)
        {
            var configService = new ConfigService();
            var diagnosticsOutput = new UIDiagnosticsOutput(message =>
                AppDiagnostics.Write($"[Update-{modItem.Name}] {message}"));
            ModConfiguration? previousEntry = null;
            ModConfiguration? updatedModConfig = null;
            var previousCard = (modItem.ModVersion, modItem.AmongVersion, modItem.Description,
                modItem.GitHubRepoOrLink, modItem.EpicGitHubRepoOrLink, modItem.InstallPath);
            bool configTouched = false;

            // dataAtRisk = częściowe wycofanie (RollbackPartial): poprzednia instalacja nie wróciła na miejsce.
            async Task FailAsync(string message, bool dataAtRisk = false)
            {
                bool restoreFailed = false;
                if (configTouched && updatedModConfig != null)
                {
                    try
                    {
                        // Cofa tylko to, co zapisała ta próba, na aktualnym wierszu: pełny wiersz sprzed
                        // próby cofnąłby dane katalogu zapisane w tym czasie przez synchronizację (SUS-66).
                        var written = updatedModConfig;
                        ConfigManager.UpdateMods(rows => FailedUpdateConfigRollback.Revert(
                            rows, previousEntry, written, previousInstallRestored: !dataAtRisk));
                    }
                    catch (Exception ex)
                    {
                        restoreFailed = true;
                        AppDiagnostics.Write($"[Update] Config restore failed: {ex}");
                    }
                    try
                    {
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            modItem.ModVersion = previousCard.ModVersion;
                            modItem.AmongVersion = previousCard.AmongVersion;
                            modItem.Description = previousCard.Description;
                            modItem.GitHubRepoOrLink = previousCard.GitHubRepoOrLink;
                            modItem.EpicGitHubRepoOrLink = previousCard.EpicGitHubRepoOrLink;
                            // Karta nie może pokazywać częściowo zapisanego katalogu jako gotowego do
                            // uruchomienia; dane są w folderze z komunikatu (recovery/backup).
                            modItem.InstallPath = dataAtRisk ? string.Empty : previousCard.InstallPath;
                        });
                    }
                    catch (Exception ex)
                    {
                        restoreFailed = true;
                        AppDiagnostics.Write($"[Update] Card restore failed: {ex}");
                    }
                }
                if (restoreFailed)
                    message += "\n" + _localizationService.Get("Updates.TransactionStateUncertain");
                _updateFailureDetails[modItem.Name] = message;
                if (dataAtRisk)
                    Dispatcher.UIThread.Post(() => ToastService.ShowWarning(message));
                onFailure?.Invoke(message);
            }

            try
            {
                previousEntry = configService.LoadConfig().FirstOrDefault(c => c.ModName == modItem.Name)?.Copy();
                UpdateModProgress(modItem, progressDialog, 10, _localizationService.Get("Updates.CheckingUpdate"));
                // Ścieżka ręczna przekazuje wynik swojego sprawdzenia: drugie pobranie katalogu mogłoby
                // chwilowo zawieść i zamienić znalezioną aktualizację w „transakcja nie rozpoczęta".
                updatedModConfig = checkedUpdate ?? await configService.CheckSingleModUpdateAsync(modItem.Name);
                if (updatedModConfig == null)
                {
                    if (approvedTarget != null)
                    {
                        onTargetDrift?.Invoke();
                        ShowUpdateTargetUnavailable(modItem.Name, null);
                    }
                    await FailAsync(_localizationService.Get("Updates.TransactionNotStarted"));
                    return false;
                }
                if (approvedTarget != null && !IsApprovedPairStillValid(approvedTarget, updatedModConfig))
                {
                    onTargetDrift?.Invoke();
                    UpdateModProgress(modItem, progressDialog, 100, _localizationService.Get("Updates.TargetDrift"));
                    await Dispatcher.UIThread.InvokeAsync(() => ToastService.ShowWarning(
                        _localizationService.GetFormatted("Toast.ModUpdateTargetChanged", modItem.Name)));
                    await FailAsync(_localizationService.Get("Updates.TargetDrift"));
                    return false;
                }

                // Platforma czytana i sprawdzana RAZ, przed zmianą konfiguracji i przed transakcją.
                // Nieznany lub nieczytelny tryb = odmowa, żeby nic nie zostało zapisane ani zastąpione (SUS-44).
                string platform;
                try
                {
                    platform = ModInstallTargetResolver.ReadPlatform(
                        () => _userSettingsService.LoadUserSettings().Mode);
                }
                catch (Exception ex)
                {
                    AppDiagnostics.Write($"[Update] Platform settings read failed: {ex}");
                    // configTouched == false: FailAsync nic nie przywraca, tylko zapisuje powód dla
                    // podsumowania i woła onFailure. Bez własnego modala — w przepływie zbiorczym/cichym
                    // modal byłby doklejony do każdego moda (SUS-44).
                    await FailAsync(_localizationService.Get("Updates.PlatformUnknown"));
                    return false;
                }

                configTouched = true;
                if (!await configService.UpdateSingleModConfigAsync(updatedModConfig))
                    throw new InvalidOperationException("Could not save updated mod configuration.");
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    modItem.ModVersion = updatedModConfig.ModVersion;
                    modItem.AmongVersion = updatedModConfig.AmongVersion;
                    modItem.Description = updatedModConfig.Description;
                    modItem.GitHubRepoOrLink = updatedModConfig.GitHubRepoOrLink;
                    modItem.EpicGitHubRepoOrLink = updatedModConfig.EpicGitHubRepoOrLink;
                });

                var updatedConfigs = configService.LoadConfig();
                var updatedConfig = updatedConfigs.FirstOrDefault(c => c.Id == modItem.Id && modItem.Id > 0)
                    ?? updatedConfigs.FirstOrDefault(c => c.ModName == modItem.Name)
                    ?? throw new InvalidOperationException("Updated mod configuration is missing.");
                var configuration = _configuration ?? App.GetService<IConfiguration>();
                var modManager = new ModManager(configuration);
                string target = ModInstallTargetResolver.Resolve(platform, updatedConfig);
                // Cel zwalidowany i zbackupowany przez transakcję jest jedynym katalogiem, jaki instalator
                // może wyczyścić; bez tego dowiązania instalator liczy ścieżkę osobno i mógłby skasować
                // cudze dane, a transakcja i tak zgłosiłaby sukces (SUS-20).
                modManager.PreparedInstallTarget = target;
                var dllModificationService = new DllModificationService(configService, diagnosticsOutput);
                var addonPreservationService = new FullModAddonPreservationService(configService, dllModificationService, diagnosticsOutput);
                var snapshotPath = string.IsNullOrEmpty(previousCard.InstallPath) ? target : previousCard.InstallPath;
                FullModAddonSnapshot addonSnapshot;
                try
                {
                    addonSnapshot = await addonPreservationService.CaptureFromInstallationMapAsync(new ModConfiguration
                {
                    Id = modItem.Id, ModName = modItem.Name, ModType = "full",
                    ModVersion = previousCard.ModVersion, InstallPath = snapshotPath
                    });
                }
                catch (FileNotFoundException ex)
                {
                    AppDiagnostics.Write($"[Update] Installation map not found: {ex.Message}");
                    addonSnapshot = FullModAddonSnapshot.Empty(modItem.Id, modItem.Name, snapshotPath);
                }
                catch (DirectoryNotFoundException ex)
                {
                    AppDiagnostics.Write($"[Update] Installation directory not found: {ex.Message}");
                    addonSnapshot = FullModAddonSnapshot.Empty(modItem.Id, modItem.Name, snapshotPath);
                }
                ModConfiguration? installedConfig = null;
                // Kod błędu instalatora, żeby odmowa straży celu (mod_target_mismatch) miała własny,
                // zrozumiały komunikat zamiast ogólnego „spróbuj ponownie" w pętli.
                string? installFailureCode = null;
                var result = await new ModInstallTransaction(diagnosticsOutput).RunAsync(target, async () =>
                {
                    var progressReporter = new UIProgressReporter((percentage, message) =>
                        UpdateModProgress(modItem, progressDialog, 50 + percentage / 2, message));
                    if (platform.Equals("epic", StringComparison.OrdinalIgnoreCase))
                    {
                        if (_userInteractionService == null) return false;
                        var epicManager = new EpicVersionManager(diagnosticsOutput, new EpicUserInteractionAdapter(_userInteractionService));
                        epicManager.PreparedInstallTarget = target;
                        epicManager.SpeedChanged += speed => Dispatcher.UIThread.Post(() => modItem.DownloadSpeed = speed);
                        if (!await epicManager.ModifyEpicAsync(updatedConfig))
                        {
                            installFailureCode = epicManager.LastFailureCode;
                            return false;
                        }
                    }
                    else
                    {
                        var silent = new InstallationSilentUserInteraction();
                        var callbacks = new ModManagerUserCallbacks
                        {
                            ConfirmAsync = silent.ShowConfirmAsync, ShowErrorAsync = silent.ShowErrorAsync,
                            ShowInfoAsync = silent.ShowInfoAsync, RunSteamQrDownloadAsync = _userInteractionService.RunSteamQrDownloadAsync
                        };
                        var installResult = ModifyOverride is { } modify
                            ? await modify(updatedConfig, updatedConfigs, target, diagnosticsOutput)
                            : await modManager.ModifyAsync(updatedConfig, updatedConfigs, progressReporter,
                            diagnosticsOutput, callbacks, "steam", onSpeedUpdate: speed =>
                                Dispatcher.UIThread.Post(() => modItem.DownloadSpeed = speed));
                        if (!installResult.Success)
                        {
                            installFailureCode = installResult.ErrorCode;
                            return false;
                        }
                    }
                    var reloaded = configService.LoadConfig();
                    installedConfig = reloaded.FirstOrDefault(c => c.Id == modItem.Id && modItem.Id > 0)
                        ?? reloaded.FirstOrDefault(c => c.ModName == modItem.Name)
                        ?? throw new InvalidOperationException("Installed mod configuration is missing.");
                    if (!addonSnapshot.IsEmpty)
                        UpdateModProgress(modItem, progressDialog, 90, _localizationService.GetFormatted("Updates.FullMod.RestoringDllAddons", addonSnapshot.DllAddons.Count));
                    var restoreResult = await addonPreservationService.RestoreToFullModAsync(installedConfig, addonSnapshot, platform);
                    if (restoreResult.HasProblems)
                        await Dispatcher.UIThread.InvokeAsync(() => ToastService.ShowWarning(_localizationService.GetFormatted(
                            "Updates.FullMod.DllRestorePartialSuccess", restoreResult.RestoredCount, restoreResult.SkippedCount, restoreResult.FailedCount)));
                    return true;
                }, new ModInstallTransaction.ExpectedOwner(modItem.Id, modItem.Name));

                if (result.Outcome != ModInstallTransaction.Outcome.Success)
                {
                    string message = result.Outcome switch
                    {
                        ModInstallTransaction.Outcome.RollbackPartial => _localizationService.GetFormatted("Updates.TransactionPartial", result.RecoveryPath ?? result.BackupPath ?? target),
                        ModInstallTransaction.Outcome.Blocked when result.Code == "mod_target_not_owned" => _localizationService.GetFormatted("Updates.TransactionNotOwned", target),
                        ModInstallTransaction.Outcome.Blocked when result.Code == "mod_backup_failed" => _localizationService.GetFormatted("Updates.TransactionBlockedBackup", target),
                        ModInstallTransaction.Outcome.Blocked => _localizationService.GetFormatted("Updates.TransactionBlocked", target),
                        // Straż celu odmówiła kasowania, bo instalator policzył inny katalog: dane zostały
                        // przywrócone, ale ogólny komunikat wysłałby użytkownika w pętlę „spróbuj ponownie"
                        // bez wskazania, co sprawdzić.
                        _ when installFailureCode == DownloadVerificationCodes.TargetMismatch => _localizationService.Get("Updates.TargetMismatch"),
                        _ => _localizationService.Get("Updates.TransactionRolledBack")
                    };
                    await FailAsync(message, result.Outcome == ModInstallTransaction.Outcome.RollbackPartial);
                    return false;
                }
                await Dispatcher.UIThread.InvokeAsync(() => modItem.InstallPath = string.IsNullOrEmpty(installedConfig?.InstallPath) ? target : installedConfig.InstallPath);
                UpdateModProgress(modItem, progressDialog, 100, _localizationService.Get("ModOperations.UpdateComplete"));
                await Task.Delay(500);
                return true;
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"Error updating single mod {modItem.Name}: {ex}");
                await FailAsync(_localizationService.Get("Updates.TransactionNotStarted"));
                return false;
            }
        }

        /// <summary>
        /// Aktualizuje postęp zarówno na dialogu (jeśli istnieje), jak i na karcie moda.
        /// Gdy progressDialog jest null (auto-aktualizacja), postęp widoczny jest na modItem.
        /// </summary>
        private void UpdateModProgress(ModItem modItem, UpdateProgressDialog? progressDialog, int progress, string message)
        {
            progressDialog?.UpdateProgress(progress, message);

            if (progressDialog == null)
            {
                // Auto-aktualizacja: pokaż postęp na karcie moda
                Dispatcher.UIThread.Post(() =>
                {
                    modItem.ShowProgress = true;
                    modItem.InstallProgress = progress;
                    modItem.InstallStatusMessage = message;
                });
            }
        }

        private async Task<bool> SafeDeleteDirectoryAsync(string directoryPath, string modName = "")
        {
            var diagnosticsOutput = new UIDiagnosticsOutput((message) =>
            {
                AppDiagnostics.Write($"[Delete] {message}");
            });

            // Używamy nowego FileSystemUtilities z Core
            return await SUSModder.Core.Utilities.FileSystemUtilities.SafeDeleteDirectoryAsync(
                directoryPath,
                modName,
                diagnosticsOutput,
                ShowConfirmDialogAsync
            );
        }

        /// <summary>
        /// Sprawdza dostępne aktualizacje modów DLL i wyświetla dialog
        /// </summary>
        private async Task CheckDllUpdates()
        {
            try
            {
                _diagnosticsOutput?.Write("[CheckDllUpdates] Rozpoczynam sprawdzanie aktualizacji DLL...");

                var configService = new ConfigService();
                var dllUpdateManager = new DllUpdateManager(_dllModificationService, configService, _diagnosticsOutput ?? new UIDiagnosticsOutput(_ => { }), new DllReleaseResolver(App.GetService<SUSModder.Core.Api.ISUSModderApiClient>()));

                // Pobierz platform (steam/epic)
                string platform = DeterminePlatform().ToLower();

                // Pobierz listę aktualizacji
                var updates = await dllUpdateManager.CheckDllUpdatesAsync(platform);

                if (updates == null || !updates.Any())
                {
                    _diagnosticsOutput?.Write("[CheckDllUpdates] Brak dostępnych aktualizacji");
                    return;
                }

                // F3g: paczka pinuje wersje modów — lokalizacje DLL w instancjach paczkowych
                // (SourcePackCode) nie mogą być flagowane do aktualizacji z katalogu.
                var instanceRepo = App.GetService<SUSModder.Core.Data.IModInstanceRepository>();
                var (unpinnedUpdates, skippedLocations) = ExcludePinnedPackDllLocations(updates, instanceRepo.GetPackInstances());
                if (skippedLocations > 0)
                    _diagnosticsOutput?.Write($"[CheckDllUpdates] Pominięto {skippedLocations} lokalizacji DLL przypiętych do paczek");
                updates = unpinnedUpdates;

                if (!updates.Any())
                {
                    _diagnosticsOutput?.Write("[CheckDllUpdates] Brak dostępnych aktualizacji (po pominięciu paczek)");
                    return;
                }

                _diagnosticsOutput?.Write($"[CheckDllUpdates] Znaleziono {updates.Count} aktualizacji");

                // ── Podziel na auto-update i manualne ──
                var installedFullMods = configService.LoadConfig()
                    .Where(c => c.ModType == "full" && !string.IsNullOrEmpty(c.InstallPath))
                    .ToList();

                var (autoUpdates, manualUpdates) = await dllUpdateManager.FilterAutoUpdateDllsAsync(updates);

                // ── Wykonaj ciche auto-update ──
                if (autoUpdates.Any())
                {
                    _diagnosticsOutput?.Write($"[CheckDllUpdates] Uruchamiam ciche auto-update {autoUpdates.Count} DLL...");
                    var autoResults = await dllUpdateManager.RunAutoUpdatesAsync(autoUpdates, platform);

                    int autoSuccess = autoResults.Sum(r => r.SuccessfulUpdates);
                    int autoFailed = autoResults.Sum(r => r.FailedUpdates);

                    if (autoSuccess > 0)
                    {
                        // Użyj klucza i18n dla auto-aktualizacji
                        var msg = _localizationService.GetFormatted("Dialogs.ModUpdatesAutoUpdated", autoSuccess);
                        ToastService.ShowInfo(msg);
                    }
                    else if (autoFailed > 0)
                    {
                        _diagnosticsOutput?.Write($"[CheckDllUpdates] ⚠ Wszystkie auto-update DLL nieudane ({autoFailed}), ponowna próba przy następnym sprawdzeniu");
                    }

                    _diagnosticsOutput?.Write($"[CheckDllUpdates] Auto-update zakończone: {autoSuccess} OK, {autoFailed} FAIL");
                }

                // Jeśli nie ma ręcznych aktualizacji, zakończ
                if (!manualUpdates.Any())
                {
                    if (autoUpdates.Any())
                    {
                        // Odśwież listę modów po auto-update
                        await RefreshModsListAsync();
                    }
                    _diagnosticsOutput?.Write("[CheckDllUpdates] Brak ręcznych aktualizacji DLL do pokazania");
                    return;
                }

                // ── Pokaż dialogi dla ręcznych aktualizacji ──
                foreach (var updateInfo in manualUpdates)
                {
                    try
                    {
                        // Pokaż dialog potwierdzenia dla tego DLL
                        bool confirmed = await ShowDllUpdateConfirmDialogAsync(updateInfo);
                        
                        if (!confirmed)
                        {
                            _diagnosticsOutput?.Write($"[CheckDllUpdates] Użytkownik pominął aktualizację {updateInfo.DllMod.ModName}");
                            continue;
                        }

                        var downgrades = updateInfo.LocationUpdates
                            .Where(l => l.Relation == "downgrade" && updateInfo.SelectedLocations.Contains(l.FullMod))
                            .Select(l => l.VersionChangeText).ToList();
                        if (downgrades.Any() && !await ShowConfirmDialogAsync(
                            _localizationService.GetFormatted("Updates.DllDowngradeMessage", string.Join("\n", downgrades)),
                            _localizationService.Get("Updates.DllDowngradeTitle")))
                            continue;

                        // Pokaż dialog postępu
                        DllUpdateProgressDialog? progressDialog = null;
                        await Dispatcher.UIThread.InvokeAsync(() =>
                        {
                            progressDialog = new DllUpdateProgressDialog(updateInfo.DllMod.ModName);
                            var mainWindow = Services.Desktop.GetMainWindow();
                            if (mainWindow != null)
                            {
                                progressDialog.Show(mainWindow);
                            }
                        });

                        // Wykonaj aktualizację z progresem
                        var result = await UpdateDllWithProgressAsync(dllUpdateManager, updateInfo, platform, progressDialog);

                        // Zamknij dialog postępu
                        if (progressDialog != null && progressDialog.IsOpen)
                        {
                            await Task.Delay(1000); // Krótka pauza żeby użytkownik zobaczył "100%"
                            await Dispatcher.UIThread.InvokeAsync(() =>
                            {
                                progressDialog.Close();
                            });
                        }

                        // Pokaż wynik
                        if (result.SuccessfulUpdates > 0)
                        {
                            var successMessage = _localizationService.GetFormatted(
                                "Updates.DllUpdateSuccess",
                                updateInfo.DllMod.ModName,
                                result.SuccessfulUpdates);
                            if (result.FailedUpdates > 0)
                            {
                                successMessage += "\n\n" + _localizationService.GetFormatted(
                                    "Updates.FailedUpdates", result.FailedUpdates) + "\n• " +
                                    string.Join("\n• ", result.FailedLocations);
                            }
                            await ShowMessageAsync(
                                _localizationService.Get("Updates.UpdateCompleted"),
                                successMessage);
                        }
                        else
                        {
                            await ShowErrorDialogAsync(
                                _localizationService.GetFormatted(
                                    "Updates.DllUpdateFailed",
                                    updateInfo.DllMod.ModName,
                                    string.Join("\n• ", result.FailedLocations)),
                                _localizationService.Get("Updates.DllUpdateFailedTitle"));
                        }
                    }
                    catch (Exception ex)
                    {
                        _diagnosticsOutput?.Write($"[CheckDllUpdates ERROR] Błąd dla {updateInfo.DllMod.ModName}: {ex.Message}");
                        await ShowErrorDialogAsync(
                            _localizationService.GetFormatted(
                                "Updates.DllUpdateError",
                                updateInfo.DllMod.ModName),
                            _localizationService.Get("Updates.DllUpdateFailedTitle"));
                    }
                }

                // Odśwież listę modów po wszystkich aktualizacjach
                await RefreshModsListAsync();
                _diagnosticsOutput?.Write("[CheckDllUpdates] Wszystkie aktualizacje DLL zakończone");
            }
            catch (Exception ex)
            {
                _diagnosticsOutput?.Write($"[CheckDllUpdates ERROR] {ex.Message}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Updates.DllCheckError"),
                    _localizationService.Get("Updates.DllUpdateFailedTitle"));
            }
        }

        /// <summary>
        /// F3g: czysta reguła origin-paczki — usuwa lokalizacje aktualizacji DLL należące do instancji
        /// paczkowych (SourcePackCode niepuste), bo paczka pinuje wersje. Aktualizacja jest pomijana
        /// w całości, gdy wszystkie jej lokalizacje są przypięte. Instancje bez SourcePackCode nie pinują.
        /// </summary>
        internal static (List<DllUpdateInfo> Updates, int SkippedLocations) ExcludePinnedPackDllLocations(
            List<DllUpdateInfo> updates, IEnumerable<ModInstance> instances)
        {
            var pinnedPaths = instances
                .Where(i => !string.IsNullOrWhiteSpace(i.SourcePackCode) && !string.IsNullOrWhiteSpace(i.InstallPath))
                .Select(i => NormalizeInstallPath(i.InstallPath))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (pinnedPaths.Count == 0)
                return (updates, 0);

            var result = new List<DllUpdateInfo>();
            var skipped = 0;
            foreach (var update in updates)
            {
                var kept = update.LocationUpdates
                    .Where(l => !pinnedPaths.Contains(NormalizeInstallPath(l.FullMod.InstallPath)))
                    .ToList();
                skipped += update.LocationUpdates.Count - kept.Count;
                if (kept.Count == 0)
                    continue;
                if (kept.Count != update.LocationUpdates.Count)
                {
                    update.LocationUpdates = kept;
                    update.InstallLocations = kept.Select(l => l.FullMod).ToList();
                    update.SelectedLocations = kept.Select(l => l.FullMod).ToList();
                }
                result.Add(update);
            }
            return (result, skipped);
        }

        private static string NormalizeInstallPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return string.Empty;
            try
            {
                return Path.GetFullPath(path).TrimEnd('\\', '/');
            }
            catch (Exception)
            {
                return path.Trim().TrimEnd('\\', '/');
            }
        }

        /// <summary>
        /// Pokazuje dialog potwierdzenia aktualizacji DLL
        /// </summary>
        private async Task<bool> ShowDllUpdateConfirmDialogAsync(DllUpdateInfo updateInfo)
        {
            return await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var dialog = new DllUpdateConfirmDialog(updateInfo);
                var mainWindow = Services.Desktop.GetMainWindow();

                if (mainWindow != null)
                {
                    await dialog.ShowDialog(mainWindow);
                    return dialog.Result;
                }

                return false;
            });
        }

        /// <summary>
        /// Aktualizuje DLL z pokazaniem postępu
        /// </summary>
        private async Task<DllUpdateResult> UpdateDllWithProgressAsync(
            DllUpdateManager manager, DllUpdateInfo updateInfo,
            string platform,
            DllUpdateProgressDialog? progressDialog)
        {
            progressDialog?.UpdateProgress(0, updateInfo.SelectedLocations.Count,
                updateInfo.DllMod.ModName, _localizationService.Get("Updates.DllUpdateInstalling"));
            var result = await manager.UpdateDllInLocationsAsync(updateInfo, platform);

            progressDialog?.SetCompleted();
            return result;
        }

    }
}
