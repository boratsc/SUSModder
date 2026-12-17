using System;
using System.Collections.Generic;
using System.Linq;
using System.Reactive;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ReactiveUI;
using SUSModder.Core.Api;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Utilities;
using SUSModder.Services;
using SUSModder.ViewModels.Helpers;
using SUSModder.Views;

namespace SUSModder.ViewModels
{
    public partial class MainWindowViewModel
    {
        private bool _isBulkSelectionMode;
        private bool _isBulkQueueRunning;
        private int _bulkQueueCurrent;
        private int _bulkQueueTotal;
        private string _bulkQueueStatusText = string.Empty;
        private readonly ModInstallQueue _modInstallQueue = new();
        private List<string> _modsWithAvailableUpdates = new();

        public bool IsBulkSelectionMode
        {
            get => _isBulkSelectionMode;
            set
            {
                this.RaiseAndSetIfChanged(ref _isBulkSelectionMode, value);
                this.RaisePropertyChanged(nameof(IsBulkActionBarVisible));
                this.RaisePropertyChanged(nameof(ShowBulkSelectedBadge));
                if (!value)
                    ClearBulkSelection();
            }
        }

        public bool IsBulkQueueRunning
        {
            get => _isBulkQueueRunning;
            private set
            {
                this.RaiseAndSetIfChanged(ref _isBulkQueueRunning, value);
                this.RaisePropertyChanged(nameof(IsBulkActionBarVisible));
            }
        }


        public bool IsBulkActionBarVisible => IsBulkSelectionMode || IsBulkQueueRunning;

        private bool IsBulkPacksContext => IsMyPacksTab;
        private bool IsBulkDllContext => IsDllAddonsTab;

        public int BulkSelectedCount => IsBulkPacksContext
            ? GetBulkSelectedPacks().Count
            : IsBulkDllContext
                ? GetBulkSelectedDlls().Count
                : GetBulkSelectedMods().Count;

        public bool ShowBulkSelectedBadge => IsBulkSelectionMode && BulkSelectedCount > 0;

        public int BulkInstallEligibleCount => IsBulkPacksContext
            ? 0
            : GetBulkSelectedMods().Count(m => !m.IsInstalled);

        public int BulkUpdateEligibleCount => IsBulkPacksContext
            ? GetBulkSelectedPacks().Count(p => p.HasUpdateAvailable)
            : GetBulkSelectedMods().Count(m => m.IsInstalled && m.HasUpdateAvailable && !m.IsInstalledBeta);

        public int BulkUninstallEligibleCount => IsBulkPacksContext
            ? GetBulkSelectedPacks().Count
            : GetBulkSelectedMods().Count(m => m.IsInstalled);

        public bool ShowBulkInstallButton => !IsBulkPacksContext && !IsBulkDllContext && BulkInstallEligibleCount > 0;
        public bool ShowBulkUpdateButton => !IsBulkDllContext && BulkUpdateEligibleCount > 0;
        public bool ShowBulkUninstallButton => !IsBulkDllContext && BulkUninstallEligibleCount > 0;
        public bool ShowBulkDllInspectButton => IsBulkDllContext && BulkSelectedCount > 0;

        public string BulkSelectedCountText => IsBulkPacksContext
            ? _localizationService.GetFormatted("UI.Bulk.Packs.SelectedCount", BulkSelectedCount)
            : IsBulkDllContext
                ? _localizationService.GetFormatted("UI.Bulk.SelectedDlls", BulkSelectedCount)
                : _localizationService.GetFormatted("UI.Bulk.SelectedCount", BulkSelectedCount);

        public string BulkInstallButtonLabel =>
            _localizationService.GetFormatted("UI.Bulk.InstallSelected", BulkInstallEligibleCount);

        public string BulkUpdateButtonLabel => IsBulkPacksContext
            ? _localizationService.GetFormatted("UI.Bulk.Packs.UpdateSelected", BulkUpdateEligibleCount)
            : _localizationService.GetFormatted("UI.Bulk.UpdateSelected", BulkUpdateEligibleCount);

        public string BulkUninstallButtonLabel => IsBulkPacksContext
            ? _localizationService.GetFormatted("UI.Bulk.Packs.DeleteSelected", BulkUninstallEligibleCount)
            : _localizationService.GetFormatted("UI.Bulk.UninstallSelected", BulkUninstallEligibleCount);

        private void RaiseBulkUiProperties()
        {
            this.RaisePropertyChanged(nameof(BulkSelectedCount));
            this.RaisePropertyChanged(nameof(ShowBulkSelectedBadge));
            this.RaisePropertyChanged(nameof(BulkInstallEligibleCount));
            this.RaisePropertyChanged(nameof(BulkUpdateEligibleCount));
            this.RaisePropertyChanged(nameof(BulkUninstallEligibleCount));
            this.RaisePropertyChanged(nameof(ShowBulkInstallButton));
            this.RaisePropertyChanged(nameof(ShowBulkUpdateButton));
            this.RaisePropertyChanged(nameof(ShowBulkUninstallButton));
            this.RaisePropertyChanged(nameof(ShowBulkDllInspectButton));
            this.RaisePropertyChanged(nameof(BulkSelectedCountText));
            this.RaisePropertyChanged(nameof(BulkInstallButtonLabel));
            this.RaisePropertyChanged(nameof(BulkUpdateButtonLabel));
            this.RaisePropertyChanged(nameof(BulkUninstallButtonLabel));
        }

        public int BulkQueueCurrent
        {
            get => _bulkQueueCurrent;
            private set => this.RaiseAndSetIfChanged(ref _bulkQueueCurrent, value);
        }

        public int BulkQueueTotal
        {
            get => _bulkQueueTotal;
            private set => this.RaiseAndSetIfChanged(ref _bulkQueueTotal, value);
        }

        public string BulkQueueStatusText
        {
            get => _bulkQueueStatusText;
            private set => this.RaiseAndSetIfChanged(ref _bulkQueueStatusText, value);
        }

        public ReactiveCommand<Unit, Unit> ToggleBulkSelectionModeCommand { get; private set; } = null!;
        public ReactiveCommand<Unit, Unit> CloseModDetailCommand { get; private set; } = null!;
        public ReactiveCommand<Unit, Unit> BulkInstallSelectedCommand { get; private set; } = null!;
        public ReactiveCommand<Unit, Unit> BulkUpdateSelectedCommand { get; private set; } = null!;
        public ReactiveCommand<Unit, Unit> BulkUninstallSelectedCommand { get; private set; } = null!;
        public ReactiveCommand<ModItem, Unit> ToggleBulkModCheckCommand { get; private set; } = null!;
        public ReactiveCommand<ModInstanceItem, Unit> ToggleBulkPackCheckCommand { get; private set; } = null!;
        public ReactiveCommand<Unit, Unit> BulkOpenSelectedDllInspectorCommand { get; private set; } = null!;

        private void InitializeBulkOperations()
        {
            ToggleBulkSelectionModeCommand = ReactiveCommand.Create(ToggleBulkSelectionMode);
            CloseModDetailCommand = ReactiveCommand.Create(CloseModDetail);
            ToggleBulkModCheckCommand = ReactiveCommand.Create<ModItem>(ToggleBulkModCheck);
            ToggleBulkPackCheckCommand = ReactiveCommand.Create<ModInstanceItem>(ToggleBulkPackCheck);
            BulkOpenSelectedDllInspectorCommand = ReactiveCommand.Create(OpenFirstBulkSelectedDllInInspector);
            BulkInstallSelectedCommand = ReactiveCommand.CreateFromTask(BulkInstallSelectedAsync);
            BulkUpdateSelectedCommand = ReactiveCommand.CreateFromTask(BulkUpdateSelectedAsync);
            BulkUninstallSelectedCommand = ReactiveCommand.CreateFromTask(BulkUninstallSelectedAsync);

            // SUS-49 C5: wyjątek z prologu albo odświeżenia po kolejce to dialog, nie zamknięcie aplikacji.
            BulkInstallSelectedCommand.ThrownExceptions.Subscribe(HandleCommandError);
            BulkUpdateSelectedCommand.ThrownExceptions.Subscribe(HandleCommandError);
            BulkUninstallSelectedCommand.ThrownExceptions.Subscribe(HandleCommandError);
        }

        private void ToggleBulkSelectionMode()
        {
            IsBulkSelectionMode = !IsBulkSelectionMode;
            RaiseBulkUiProperties();
        }

        private void CloseModDetail()
        {
            if (SelectedMod?.IsInstalling == true)
                return;

            SelectedMod = null;
        }

        private void ClearBulkSelection()
        {
            foreach (var mod in Mods)
                mod.IsCheckedForBulk = false;

            foreach (var pack in PackInstances)
                pack.IsCheckedForBulk = false;

            foreach (var dll in DllMods)
                dll.IsCheckedForBulk = false;

            RaiseBulkUiProperties();
        }

        private void ToggleBulkModCheck(ModItem mod)
        {
            if (mod == null || !IsBulkSelectionMode || IsBulkPacksContext)
                return;

            if (IsBulkDllContext)
            {
                if (!mod.IsDllBulkEligible)
                    return;
            }
            else if (!mod.IsBulkEligible)
            {
                return;
            }

            mod.IsCheckedForBulk = !mod.IsCheckedForBulk;
            RaiseBulkUiProperties();
        }

        private void OpenFirstBulkSelectedDllInInspector()
        {
            var first = GetBulkSelectedDlls().FirstOrDefault();
            if (first == null)
                return;

            IsBulkSelectionMode = false;
            SelectDllMod(first);
        }

        private void ToggleBulkPackCheck(ModInstanceItem? pack)
        {
            if (pack == null || !IsBulkSelectionMode || !pack.IsBulkEligible || !IsBulkPacksContext)
                return;

            pack.IsCheckedForBulk = !pack.IsCheckedForBulk;
            RaiseBulkUiProperties();
        }

        /// <summary>
        /// Ustawia badge aktualizacji na kafelkach po sprawdzeniu aktualizacji.
        /// </summary>
        internal void SyncModUpdateBadges(IEnumerable<string> modNamesWithUpdates)
        {
            _modsWithAvailableUpdates = modNamesWithUpdates.ToList();
            var names = new HashSet<string>(_modsWithAvailableUpdates, StringComparer.OrdinalIgnoreCase);

            foreach (var mod in Mods)
                mod.HasUpdateAvailable = names.Contains(mod.Name);

            RaiseBulkUiProperties();
        }

        private List<ModItem> GetBulkSelectedMods() =>
            Mods.Where(m => m.IsCheckedForBulk && m.IsBulkEligible).ToList();

        private List<ModInstanceItem> GetBulkSelectedPacks() =>
            PackInstances.Where(p => p.IsCheckedForBulk && p.IsBulkEligible).ToList();

        private List<ModItem> GetBulkSelectedDlls() =>
            DllMods.Where(d => d.IsCheckedForBulk && d.IsDllBulkEligible).ToList();

        private async Task BulkInstallSelectedAsync()
        {
            if (IsBulkPacksContext)
                return;

            var selected = GetBulkSelectedMods()
                .Where(m => !m.IsInstalled)
                .ToList();

            if (selected.Count == 0)
                return;

            // ── VirusTotal bulk security gate (czyta z DB) ──
            var riskyMods = selected
                .Where(m => !m.IsVanilla && m.IsVtRisky)
                .ToList();

            if (riskyMods.Count > 0)
            {
                var title = _localizationService.Get("SecurityScan.BulkWarningTitle");
                var message = BuildBulkSecurityWarningMessageFromDb(riskyMods);

                bool proceed = await ShowConfirmDialogAsync(message, title);
                if (!proceed)
                {
                    AppDiagnostics.Write(
                        $"[BulkInstall] Anulowano z powodu ostrzeżeń VT dla {riskyMods.Count} modów.");
                    return;
                }
            }
            // ── Koniec VT bulk gate ──

            await BulkInstallSummaryFlow.RunAsync(
                () => RunBulkQueueAsync(
                    selected.Select(m => new ModQueueItem
                    {
                        ModId = m.Id,
                        ModName = m.Name,
                        Operation = ModQueueOperation.Install
                    }).ToList(),
                    async (item, _) =>
                    {
                        var mod = Mods.FirstOrDefault(m => m.Id == item.ModId);
                        if (mod == null)
                        {
                            return new ModInstallQueueItemResult
                            {
                                ModName = item.ModName,
                                Success = false,
                                ErrorMessage = "Mod not found"
                            };
                        }

                        var success = await InstallModItemAsync(mod, showPostInstallFlow: false);
                        return new ModInstallQueueItemResult
                        {
                            ModName = item.ModName,
                            Success = success
                        };
                    }),
                _localizationService,
                ShowMessageAsync);
        }

        private async Task BulkUpdateSelectedAsync()
        {
            if (IsBulkPacksContext)
            {
                await BulkUpdateSelectedPacksAsync();
                return;
            }

            // 3.1-11: bety są jednorazowym, świadomym wyborem — bulk ich nie podmienia.
            var selected = GetBulkSelectedMods()
                .Where(m => m.HasUpdateAvailable && m.IsInstalled && !m.IsInstalledBeta)
                .ToList();

            if (selected.Count == 0)
                return;

            var updateManager = new ModUpdateManager();
            var check = await updateManager.CheckForUpdatesAsync();
            if (!check.Success || check.CatalogUnavailable)
            {
                // SUS-49 C7: ten sam komunikat co „Sprawdź aktualizacje"; wcześniej przycisk kończył się bez reakcji.
                // Niedostępny katalog (np. HTTP 503) daje Success=true z pustą listą, więc sprawdzamy go osobno.
                await ShowErrorDialogAsync(
                    check.Success
                        ? _localizationService.Get("Updates.CheckFailedWithoutDetails")
                        : _localizationService.GetFormatted("Updates.CheckFailed", check.ErrorMessage ?? string.Empty),
                    _localizationService.Get("Dialogs.Error.Title"));
                return;
            }

            var updatesByName = check.InstalledModUpdates
                .ToDictionary(u => u.ModName, StringComparer.OrdinalIgnoreCase);

            // 3.1-06: jedno wspólne podsumowanie dla całej paczki (bez modala na mod).
            var bulkUpdates = selected
                .Select(m => updatesByName.TryGetValue(m.Name, out var info) ? info : null)
                .Where(info => info != null)
                .Select(info => info!)
                .ToList();

            if (bulkUpdates.Count == 0)
                return;

            var approval = await ApproveBulkUpdateTargetsAsync(bulkUpdates);
            if (approval == null)
            {
                AppDiagnostics.Write("[BulkUpdate] Anulowano wspólne podsumowanie aktualizacji.");
                return;
            }

            var skippedUpdates = approval.Skipped.ToList();
            var results = await RunBulkQueueAsync(
                selected.Where(m => approval.Targets.ContainsKey(m.Name)).Select(m => new ModQueueItem
                {
                    ModId = m.Id,
                    ModName = m.Name,
                    Operation = ModQueueOperation.Update
                }).ToList(),
                async (item, _) =>
                {
                    var mod = Mods.FirstOrDefault(m => m.Id == item.ModId);
                    if (mod == null)
                    {
                        return new ModInstallQueueItemResult
                        {
                            ModName = item.ModName,
                            Success = false,
                            ErrorMessage = "No update info"
                        };
                    }

                    if (!approval.Targets.TryGetValue(item.ModName, out var approved))
                    {
                        // Pozycja pominięta z powodu dryftu celu (albo brak danych o aktualizacji).
                        return new ModInstallQueueItemResult
                        {
                            ModName = item.ModName,
                            Success = false,
                            ErrorMessage = approval.Skipped.Contains(item.ModName)
                                ? "Target version changed — update skipped"
                                : "No update info"
                        };
                    }

                    // 3.1-06: instalacja dokładnie zatwierdzonej pary (wersja moda, wersja gry).
                    var success = await UpdateSingleModWithDialogAsync(
                        mod,
                        progressDialog: null,
                        approvedTarget: approved,
                        onTargetDrift: () => skippedUpdates.Add(item.ModName));

                    return new ModInstallQueueItemResult
                    {
                        ModName = item.ModName,
                        Success = success,
                        ErrorMessage = success ? null : (_updateFailureDetails.TryGetValue(item.ModName, out var detail) ? detail : "Update failed")
                    };
                });

            // 3.1-06: pokazujemy rzeczywisty wynik operacji (nie plan z podsumowania).
            var successful = new List<CompletedModUpdate>();
            var failed = new List<string>();
            ApprovedUpdateTarget? approvedTarget = null;

            foreach (var result in results)
            {
                approvedTarget = approval.Targets.TryGetValue(result.ModName, out var approvedOk)
                    ? approvedOk
                    : null;

                if (result.Success)
                {
                    successful.Add(new CompletedModUpdate(
                        approvedTarget?.UpdateInfo.LocalMod?.Id ?? 0,
                        result.ModName,
                        approvedTarget?.UpdateInfo.CurrentVersion ?? string.Empty,
                        approvedTarget?.Version ?? string.Empty));
                }
                else if (!skippedUpdates.Contains(result.ModName))
                {
                    failed.Add(result.ModName);
                }
            }

            if (successful.Any() || failed.Any() || skippedUpdates.Any())
            {
                await ShowUpdateSummaryAsync(successful, failed, skippedUpdates);
            }

            await CheckForModUpdatesForStatusBarAsync(force: true);
        }

        /// <summary>
        /// 3.1-06 — wspólne zatwierdzenie paczki aktualizacji.
        ///
        /// Kolejność: odświeżenie wersji docelowych ze świeżego katalogu → jedno podsumowanie
        /// dla wszystkich modów → potwierdzenie → przypięcie pary (wersja moda, wersja gry)
        /// dla każdej pozycji. Pozycje, których cel zmienił się po podsumowaniu,
        /// są pomijane (bez modala) i raportowane w toaście.
        /// </summary>
        private async Task<BulkUpdateApproval?> ApproveBulkUpdateTargetsAsync(IReadOnlyList<ModUpdateInfo> updates)
        {
            if (updates == null || updates.Count == 0)
                return null;

            // 1) Wersje docelowe pokazujemy te, które są aktualnie w katalogu.
            // Katalog pobieramy raz dla całej paczki — bez round-tripu na mod.
            var catalog = await LoadRemoteCatalogAsync();

            var refreshed = new List<ModUpdateInfo>(updates.Count);
            foreach (var update in updates)
            {
                var fresh = catalog != null
                    ? RefreshUpdateInfoFromCatalog(update, catalog)
                    : null;
                refreshed.Add(fresh ?? update);
            }

            // 2) Jedno podsumowanie dla całej paczki.
            var previews = await BuildUpdatePreviewsAsync(refreshed);

            var entries = new List<BulkUpdateSummaryEntry>(refreshed.Count);
            for (int i = 0; i < refreshed.Count; i++)
            {
                var update = refreshed[i];
                entries.Add(new BulkUpdateSummaryEntry
                {
                    ModName = update.ModName,
                    CurrentVersion = update.CurrentVersion,
                    TargetVersion = update.NewVersion,
                    TargetAmongVersion = update.RemoteMod?.AmongVersion ?? string.Empty,
                    Preview = i < previews.Count ? previews[i] : null
                });
            }

            var confirmed = await ShowBulkUpdateSummaryDialogAsync(entries);
            if (!confirmed)
                return null;

            // 3) Po potwierdzeniu — ponowna walidacja celu i przypięcie pary wersji.
            var confirmedCatalog = await LoadRemoteCatalogAsync();
            var targets = new Dictionary<string, ApprovedUpdateTarget>(StringComparer.OrdinalIgnoreCase);
            var skipped = new List<string>();

            foreach (var update in refreshed)
            {
                string version = update.NewVersion;
                string? amongVersion = update.RemoteMod?.AmongVersion;

                if (IsPinnableVersion(version))
                {
                    var validation = ValidateApprovedTargetAgainstCatalog(
                        confirmedCatalog,
                        update,
                        version,
                        amongVersion);

                    if (UpdateTargetApproval.Decide(validation) != UpdateTargetApproval.Decision.Approved)
                    {
                        AppDiagnostics.Write(
                            $"[BulkUpdate] {update.ModName}: wersja docelowa zmieniła się " +
                            $"({version} → {validation.AvailableVersion}) — pozycja pominięta.");
                        skipped.Add(update.ModName);
                        continue;
                    }
                }

                targets[update.ModName] = new ApprovedUpdateTarget(update, version, amongVersion);
            }

            if (skipped.Count > 0)
            {
                string message = _localizationService.Get("Toast.ModUpdateTargetsChanged");
                await Dispatcher.UIThread.InvokeAsync(() => ToastService.ShowWarning(message));
            }

            return new BulkUpdateApproval
            {
                Targets = targets,
                Skipped = skipped
            };
        }

        private async Task<bool> ShowBulkUpdateSummaryDialogAsync(IReadOnlyList<BulkUpdateSummaryEntry> entries)
        {
            return await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var dialog = new BulkUpdateSummaryDialog(entries);
                var mainWindow = Services.Desktop.GetMainWindow();

                if (mainWindow == null)
                    return false;

                await dialog.ShowDialog(mainWindow);
                return dialog.Result;
            });
        }

        private async Task BulkUninstallSelectedAsync()
        {
            if (IsBulkPacksContext)
            {
                await BulkDeleteSelectedPacksAsync();
                return;
            }

            var selected = GetBulkSelectedMods()
                .Where(m => m.IsInstalled)
                .ToList();

            if (selected.Count == 0)
                return;

            var confirmed = await _userInteractionService.ShowConfirmAsync(
                _localizationService.GetFormatted("UI.Bulk.UninstallConfirm", selected.Count),
                _localizationService.Get("UI.Bulk.UninstallTitle"));

            if (!confirmed)
                return;

            var results = await RunBulkQueueAsync(
                selected.Select(m => new ModQueueItem
                {
                    ModId = m.Id,
                    ModName = m.Name,
                    Operation = ModQueueOperation.Uninstall
                }).ToList(),
                async (item, _) =>
                {
                    var mod = Mods.FirstOrDefault(m => m.Id == item.ModId);
                    if (mod == null)
                    {
                        return new ModInstallQueueItemResult
                        {
                            ModName = item.ModName,
                            Success = false,
                            ErrorMessage = "Mod not found"
                        };
                    }

                    await Dispatcher.UIThread.InvokeAsync(() => SelectedMod = mod);
                    var success = await UninstallModItemSilentAsync(mod);
                    return new ModInstallQueueItemResult
                    {
                        ModName = item.ModName,
                        Success = success
                    };
                });

            await RefreshModsListAsync();
            await ShowBulkFailuresAsync(results.Where(r => !r.Success).Select(r => r.ModName), "UI.Bulk.UninstallFailed", "UI.Bulk.UninstallTitle");
        }

        private async Task BulkUpdateSelectedPacksAsync()
        {
            var selected = GetBulkSelectedPacks()
                .Where(p => p.HasUpdateAvailable)
                .ToList();

            if (selected.Count == 0)
                return;

            var configService = new ConfigService();
            var catalog = configService.LoadConfig();
            var installer = App.GetService<ModInstanceInstaller>();
            var silentInteraction = new InstallationSilentUserInteraction();
            var callbacks = new ModManagerUserCallbacks
            {
                ConfirmAsync = silentInteraction.ShowConfirmAsync,
                ShowErrorAsync = silentInteraction.ShowErrorAsync,
                ShowInfoAsync = silentInteraction.ShowInfoAsync,
                RunSteamQrDownloadAsync = _userInteractionService.RunSteamQrDownloadAsync
            };
            var repo = App.GetService<IModInstanceRepository>();

            var failed = await RunPackBulkQueueAsync(selected, async (pack, _) =>
            {
                var instance = repo.GetInstance(pack.InstanceId);
                if (instance == null)
                    return true;

                var updatedMod = await configService.CheckInstanceUpdateAsync(instance);
                if (updatedMod == null)
                    return true;
                // Nie podmieniaj moda głównego, gdy DLL zestawu nie ma wydania dla nowej wersji gry.
                if (await ModInstanceUpdateChecker.IsUpdateBlockedByDllsAsync(instance, updatedMod,
                        repo.GetDlls(instance.InstanceId), catalog,
                        new DllReleaseResolver(App.GetService<ISUSModderApiClient>()), DeterminePlatform()))
                {
                    if (!pack.HasManifestPackUpdate) // aktualizacja z manifestu nie zależy od celu katalogowego
                        pack.HasUpdateAvailable = false;
                    ToastService.ShowWarning($"{pack.DisplayName}: {_localizationService.Get("UI.Packs.UpdateBlockedByDll")}");
                    return false;
                }

                var progressReporter = new UIProgressReporter((percent, _) =>
                {
                    pack.Progress = percent;
                });

                await installer.UpdateInstanceAsync(
                    pack.InstanceId,
                    updatedMod,
                    catalog,
                    DeterminePlatform(),
                    progressReporter,
                    _diagnosticsOutput,
                    callbacks);

                return true;
            });
            await ShowBulkFailuresAsync(failed, "UI.Bulk.Packs.UpdateFailed", "UI.Bulk.Packs.UpdateSelectedTitle");
        }

        private async Task BulkDeleteSelectedPacksAsync()
        {
            var selected = GetBulkSelectedPacks();
            if (selected.Count == 0)
                return;

            if (!await ShowConfirmDialogAsync(
                    _localizationService.GetFormatted("UI.Bulk.Packs.DeleteConfirm", selected.Count),
                    _localizationService.Get("UI.Packs.DeleteTitle")))
                return;

            var deleteFiles = await ShowConfirmDialogAsync(
                _localizationService.Get("UI.Packs.DeleteFilesConfirmation"),
                _localizationService.Get("UI.Packs.DeleteTitle"));

            var installer = App.GetService<ModInstanceInstaller>();

            var failed = await RunPackBulkQueueAsync(selected, async (pack, _) =>
            {
                try
                {
                    await installer.DeleteInstanceAsync(pack.InstanceId, deleteFiles, _diagnosticsOutput);
                    return true;
                }
                catch (Exception ex)
                {
                    AppDiagnostics.Write($"[BulkDeletePacks] {ex}");
                    return false;
                }
            });

            SelectedPackInstance = null;
            await ShowBulkFailuresAsync(failed, "UI.Bulk.Packs.DeleteFailed", "UI.Packs.DeleteTitle");
        }

        private async Task ShowBulkFailuresAsync(IEnumerable<string> failedNames, string messageKey, string titleKey)
        {
            var names = failedNames.ToList();
            if (names.Count == 0)
                return;

            await ShowErrorDialogAsync(
                _localizationService.GetFormatted(messageKey, names.Count, string.Join(", ", names)),
                _localizationService.Get(titleKey));
        }

        private async Task<IReadOnlyList<string>> RunPackBulkQueueAsync(
            IReadOnlyList<ModInstanceItem> packs,
            Func<ModInstanceItem, CancellationToken, Task<bool>> processAsync)
        {
            if (packs.Count == 0)
                return Array.Empty<string>();

            var failed = new List<string>();
            IsBulkSelectionMode = false;
            IsBulkQueueRunning = true;
            BulkQueueTotal = packs.Count;
            BulkQueueCurrent = 0;

            try
            {
                for (var i = 0; i < packs.Count; i++)
                {
                    var pack = packs[i];
                    BulkQueueCurrent = i + 1;
                    BulkQueueStatusText = _localizationService.GetFormatted(
                        "UI.Bulk.QueueProgress",
                        i + 1,
                        packs.Count,
                        pack.DisplayName);

                    // SUS-49: ta sama rezerwacja zestawu co pojedyncze operacje: zestaw w trakcie aktualizacji,
                    // naprawy albo uruchomienia trafia na listę porażek zamiast działać równolegle.
                    var outcome = await Operations.RunAsync(new PackOperationTarget(pack), new OperationOptions(),
                        async () => await processAsync(pack, CancellationToken.None)
                            ? OperationOutcome.Succeeded
                            : OperationOutcome.Failed);
                    if (outcome != OperationOutcome.Succeeded)
                        failed.Add(pack.DisplayName);
                }
            }
            finally
            {
                await Dispatcher.UIThread.InvokeAsync(() => { IsBulkQueueRunning = false; });
                BulkQueueStatusText = string.Empty;
                ClearBulkSelection();
                await RefreshPackInstancesAsync();
                await CheckForModUpdatesForStatusBarAsync(force: true);
                RefreshTrayQuickLaunchList();
            }

            return failed;
        }

        private async Task<IReadOnlyList<ModInstallQueueItemResult>> RunBulkQueueAsync(
            IReadOnlyList<ModQueueItem> items,
            Func<ModQueueItem, CancellationToken, Task<ModInstallQueueItemResult>> processItemAsync)
        {
            if (items.Count == 0)
                return Array.Empty<ModInstallQueueItemResult>();

            IsBulkSelectionMode = false;
            IsBulkQueueRunning = true;
            BulkQueueTotal = items.Count;
            BulkQueueCurrent = 0;

            var progress = new Progress<ModInstallQueueProgress>(p =>
            {
                BulkQueueCurrent = p.CurrentIndex;
                BulkQueueTotal = p.Total;
                BulkQueueStatusText = _localizationService.GetFormatted(
                    "UI.Bulk.QueueProgress",
                    p.CurrentIndex,
                    p.Total,
                    p.CurrentModName);
            });

            try
            {
                return await _modInstallQueue.RunAsync(items, processItemAsync, progress);
            }
            finally
            {
                await Dispatcher.UIThread.InvokeAsync(() => { IsBulkQueueRunning = false; });
                BulkQueueStatusText = string.Empty;
                ClearBulkSelection();
                await RefreshModsListAsync();
                await RefreshStatusBarAsync();
            }
        }

        /// <summary>
        /// Odinstalowanie bez dialogu (po potwierdzeniu bulk).
        /// </summary>
        private async Task<bool> UninstallModItemSilentAsync(ModItem currentSelectedMod)
        {
            if (!ModsInstallPathGuard.IsSafeToDelete(currentSelectedMod.InstallPath, PathSettings.ModsInstallPath))
                return false;

            // Metoda działa na wątku puli (kolejka bulk), a IsInstalling jest bindowane do UI: rezerwacja (ta sama co
            // instalacja i aktualizacja, SUS-66), blokada karty i sprzątanie robi OperationRunner na wątku UI (bez
            // licznika instalacji, jak pojedyncze odinstalowanie). Odmowa i wyjątek = false (zbiorcza lista porażek).
            var outcome = await Operations.RunAsync(new ModItemOperationTarget(currentSelectedMod),
                new OperationOptions(),
                async () =>
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                        currentSelectedMod.InstallStatusMessage = _localizationService.Get("ModOperations.DeletingFiles"));

                    var diagnosticsOutput = new UIDiagnosticsOutput(msg =>
                        AppDiagnostics.Write($"[BulkUninstall] {msg}"));

                    bool deleteSuccess = await FileSystemUtilities.SafeDeleteDirectoryAsync(
                        currentSelectedMod.InstallPath!,
                        currentSelectedMod.Name,
                        diagnosticsOutput,
                        ShowConfirmDialogAsync);

                    if (!deleteSuccess)
                        return OperationOutcome.Failed;

                    var configService = new ConfigService();
                    var configs = configService.LoadConfig();
                    var modConfig = configs.FirstOrDefault(c => c.ModName == currentSelectedMod.Name);
                    if (modConfig != null)
                    {
                        modConfig.InstallPath = string.Empty;
                        ConfigManager.SaveConfig(configs);
                    }

                    currentSelectedMod.InstallPath = string.Empty;
                    return OperationOutcome.Succeeded;
                });

            return outcome == OperationOutcome.Succeeded;
        }

        /// <summary>
        /// Buduje komunikat ostrzegawczy dla zbiorczego dialogu przy bulk install (czyta z DB).
        /// </summary>
        private string BuildBulkSecurityWarningMessageFromDb(List<ModItem> riskyMods)
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine(_localizationService.Get("SecurityScan.BulkWarningIntro"));
            sb.AppendLine();

            foreach (var mod in riskyMods)
            {
                sb.AppendLine($"\u25b8 {mod.Name} ({mod.ModVersion})");
                sb.AppendLine($"  {_localizationService.Get("SecurityScan.WarningStatus")}: {mod.VtScanStatus}");
                if (!string.IsNullOrWhiteSpace(mod.VtAiReviewSummary))
                    sb.AppendLine($"  {_localizationService.Get("SecurityScan.WarningAiReview")}: {mod.VtAiReviewSummary}");
                sb.AppendLine();
            }

            sb.Append(_localizationService.Get("SecurityScan.BulkWarningFooter"));
            return sb.ToString();
        }
    }
}
