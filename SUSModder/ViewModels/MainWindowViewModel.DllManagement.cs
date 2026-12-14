using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using ReactiveUI;
using SUSModder.Core.Configuration;
using SUSModder.Core.Api;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Services;
using SUSModder.ViewModels.Helpers;

namespace SUSModder.ViewModels
{
    /// <summary>
    /// Zarządzanie dodatkami DLL w układzie Browser + Inspector (zakładka Dodatki DLL).
    /// </summary>
    public partial class MainWindowViewModel
    {
        private readonly ObservableCollection<DllInstallTargetItem> _dllInstallTargets = new();
        private readonly ObservableCollection<DllCompatibilityLineItem> _dllCompatibilityLines = new();
        private readonly CompositeDisposable _dllTargetItemSubscriptions = new();
        private CompatibilityService? _dllCompatibilityService;
        private CancellationTokenSource? _dllCompatibilityLoadCts;

        public ObservableCollection<DllInstallTargetItem> DllInstallTargets => _dllInstallTargets;
        public ObservableCollection<DllCompatibilityLineItem> DllCompatibilityLines => _dllCompatibilityLines;
        public bool HasDllCompatibilityLines => DllCompatibilityLines.Count > 0;
        public bool IsDllCompatibilityLoading { get; private set; }

        public bool IsDllAddonsGridVisible =>
            IsDllAddonsTab && !IsModsLoading && !ShowBrowserNoResults;
        /// <summary>E4: stan pusty listy DLL bez aktywnego filtra (makieta 13).</summary>
        public bool ShowDllAddonsEmptyState =>
            IsDllAddonsTab && !IsModsLoading && DllMods.Count == 0 && !ShowBrowserNoResults;
        public bool IsDllPanelVisible => SelectedDllMod != null && !IsAnyToolModalOpen;
        public bool HasDllInstalledInTargets => DllInstallTargets.Any(t => t.WasInstalled);
        public bool HasDllTargetPendingChanges => DllInstallTargets.Any(t => t.HasPendingChange);
        public int DllHiddenIncompatibleTargetCount { get; private set; }
        public bool HasDllHiddenIncompatibleTargets => DllHiddenIncompatibleTargetCount > 0;

        public string SelectedDllModVersion => SelectedDllMod?.ModVersion ?? string.Empty;
        public string SelectedDllDescription => SelectedDllMod?.Description ?? string.Empty;

        public string SelectedDllInstalledInText =>
            string.Join(Environment.NewLine,
                DllInstallTargets.Where(t => t.WasInstalled).Select(t => $"• {t.DisplayName}"));

        public ReactiveCommand<Unit, Unit> CloseDllDetailCommand { get; private set; } = null!;
        public ReactiveCommand<Unit, Unit> ApplyDllTargetChangesCommand { get; private set; } = null!;
        public ReactiveCommand<ModItem, Unit> ToggleDllAutoUpdateCommand { get; private set; } = null!;

        // ── E4: rozwijane sekcje szczegółów DLL (presentation-only, wzorzec E3) ──
        private bool _isDllTargetsSectionExpanded;
        private bool _isDllCompatSectionExpanded;
        private int _dllCompatNotWorkCount;
        private int _dllCompatNotTestedCount;
        private bool _dllCompatSummaryKnown;

        public bool IsDllTargetsSectionExpanded
        {
            get => _isDllTargetsSectionExpanded;
            private set => this.RaiseAndSetIfChanged(ref _isDllTargetsSectionExpanded, value);
        }

        public bool IsDllCompatSectionExpanded
        {
            get => _isDllCompatSectionExpanded;
            private set => this.RaiseAndSetIfChanged(ref _isDllCompatSectionExpanded, value);
        }

        /// <summary>E4: podsumowanie „Sprawdzenie zgodności" DLL z istniejącej macierzy DLL→mody.</summary>
        public bool DllCompatSummaryKnown => _dllCompatSummaryKnown;
        public bool DllCompatHasError => _dllCompatSummaryKnown && _dllCompatNotWorkCount > 0;
        public bool DllCompatHasWarning =>
            _dllCompatSummaryKnown && _dllCompatNotWorkCount == 0 && _dllCompatNotTestedCount > 0;
        public bool DllCompatIsReady =>
            !IsDllCompatibilityLoading && _dllCompatSummaryKnown &&
            _dllCompatNotWorkCount == 0 && _dllCompatNotTestedCount == 0;

        /// <summary>Braki/„nieprzetestowane" nie są pełną zgodnością — osobna etykieta.</summary>
        public bool DllCompatHasPartial => DllCompatHasError || DllCompatHasWarning;

        public ReactiveCommand<Unit, Unit> ToggleDllTargetsSectionCommand { get; private set; } = null!;
        public ReactiveCommand<Unit, Unit> ToggleDllCompatSectionCommand { get; private set; } = null!;

        private void InitializeDllBrowser()
        {
            if (_configuration != null)
            {
                try
                {
                    _dllCompatibilityService = new CompatibilityService(
                        _diagnosticsOutput ?? new UIDiagnosticsOutput(_ => { }));
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[DllInspector] CompatibilityService: {ex.Message}");
                }
            }

            CloseDllDetailCommand = ReactiveCommand.Create(CloseDllDetail);
            ApplyDllTargetChangesCommand = ReactiveCommand.CreateFromTask(ApplyDllTargetChangesAsync);
            ToggleDllAutoUpdateCommand = ReactiveCommand.Create<ModItem>(ToggleDllAutoUpdate);
            ToggleDllTargetsSectionCommand = ReactiveCommand.Create(() =>
            {
                IsDllTargetsSectionExpanded = !IsDllTargetsSectionExpanded;
            });
            ToggleDllCompatSectionCommand = ReactiveCommand.Create(() =>
            {
                IsDllCompatSectionExpanded = !IsDllCompatSectionExpanded;
            });
        }

        private void ActivateDllAddonsTab()
        {
            IsPaneOpen = false;
            IsDllModificationsVisible = false;
            IsDllInstallDialogVisible = false;
            IsInfoPanelVisible = false;
            IsAdditionalActionsVisible = false;
            IsSUStatsConfigVisible = false;
            IsAppSettingsVisible = false;
            IsRepairOptionsVisible = false;
            SelectedMod = null;
            SelectedPackInstance = null;
            _ = LoadDllMods();
            this.RaisePropertyChanged(nameof(IsDllAddonsGridVisible));
            this.RaisePropertyChanged(nameof(IsModPanelVisible));
            this.RaisePropertyChanged(nameof(IsDllPanelVisible));
            this.RaisePropertyChanged(nameof(IsBrowserDetailPanelVisible));
        }

        private void SelectDllMod(ModItem? dllMod)
        {
            if (dllMod == null)
                return;

            if (IsBulkSelectionMode && dllMod.IsDllBulkEligible)
            {
                dllMod.IsCheckedForBulk = !dllMod.IsCheckedForBulk;
                RaiseBulkUiProperties();
                return;
            }

            SelectedDllMod = dllMod;
            IsDllInstallDialogVisible = false;
            IsDllModificationsVisible = false;
            IsDllTargetsSectionExpanded = false;
            IsDllCompatSectionExpanded = false;
            LoadDllInstallTargets();
            NotifyDllInspectorProperties();
        }

        private void CloseDllDetail()
        {
            _dllCompatibilityLoadCts?.Cancel();
            SelectedDllMod = null;
            DllInstallTargets.Clear();
            DllCompatibilityLines.Clear();
            _dllCompatibilityDisplay.Clear();
            IsDllCompatibilityExpanded = false;
            IsDllTargetsSectionExpanded = false;
            IsDllCompatSectionExpanded = false;
            DllHiddenIncompatibleTargetCount = 0;
            _dllCompatNotWorkCount = 0;
            _dllCompatNotTestedCount = 0;
            _dllCompatSummaryKnown = false;
            NotifyDllInspectorProperties();
        }

        private void CloseDllDialog()
        {
            IsDllInstallDialogVisible = false;
        }

        private async Task LoadDllMods()
        {
            var generation = System.Threading.Interlocked.Increment(ref _dllBrowserRefreshGeneration);
            var navigationVersion = _browserNavigationVersion;
            if (IsDllAddonsTab && SelectedDllMod != null)
                _browserSession.For(ModBrowserTab.DllAddons).ModId = SelectedDllMod.Id;
            try
            {
                var dllConfigs = _dllModificationService.GetDllMods();
                var platform = DeterminePlatform();
                var instanceRepo = App.GetService<IModInstanceRepository>();
                var instances = instanceRepo.GetPackInstances()
                    .Where(i => !string.IsNullOrEmpty(i.InstallPath) && Directory.Exists(i.InstallPath))
                    .ToList();
                var catalog = new ConfigService().LoadConfig();

                var refreshedItems = new List<ModItem>();
                // Pobierz listę zainstalowanych modów FULL (dla InstallationMap)
                var fullMods = catalog
                    .Where(c => c.ModType == "full" && !string.IsNullOrEmpty(c.InstallPath))
                    .ToList();

                foreach (var config in dllConfigs)
                {
                    var item = ModItemAdapter.FromConfig(config);
                    var dllConfig = ModItemAdapter.ToConfig(item);
                    var count = CountDllInstallationsForMod(dllConfig, platform, instances, catalog);
                    item.InstalledInCount = count;
                    item.InstalledInSummary = count == 0
                        ? _localizationService.Get("UI.DllManager.NotInstalledAnywhere")
                        : _localizationService.GetFormatted("UI.DllManager.InstalledInCount", count);

                    // ── Wczytaj stan auto-update DLL ──
                    var autoUpdateState = await InstallationMapManager.GetDllAutoUpdateStateAsync(
                        config.Id, fullMods);
                    item.DllInstallationCount = count;
                    item.DllAutoUpdateNotInstalled = autoUpdateState == InstallationMapManager.DllAutoUpdateState.NotInstalled;
                    item.DllAutoUpdateIsMixed = autoUpdateState == InstallationMapManager.DllAutoUpdateState.Mixed;
                    item.DllAutoUpdateEnabled = autoUpdateState == InstallationMapManager.DllAutoUpdateState.Enabled;
                    refreshedItems.Add(item);
                }

                if (generation != _dllBrowserRefreshGeneration)
                    return;
                var preserveView = IsDllAddonsTab && navigationVersion == _browserNavigationVersion;
                var liveSelectedId = preserveView ? SelectedDllMod?.Id : null;
                if (preserveView) BrowserScrollCaptureRequested?.Invoke(ModBrowserTab.DllAddons);
                foreach (var old in DllMods)
                    old.PropertyChanged -= OnDllItemAutoUpdateChanged;
                DllMods.Clear();
                foreach (var item in refreshedItems)
                    DllMods.Add(item);

                this.RaisePropertyChanged(nameof(ShowDllAddonsEmptyState));
                CaptureDllModsSnapshot();
                if (preserveView)
                {
                    SelectedDllMod = DllMods.FirstOrDefault(item => item.Id == liveSelectedId);
                    BrowserScrollRestoreRequested?.Invoke(ModBrowserTab.DllAddons,
                        _browserSession.For(ModBrowserTab.DllAddons).ScrollOffset);
                }
                SubscribeToDllAutoUpdateChanges();
                System.Diagnostics.Debug.WriteLine($"Loaded {DllMods.Count} DLL mods");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error loading DLL mods: {ex.Message}");
            }
        }

        private int CountDllInstallationsForMod(
            ModConfiguration dllConfig,
            string platform,
            IReadOnlyList<ModInstance> instances,
            List<ModConfiguration> catalog)
        {
            var count = 0;
            var instancePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var instance in instances)
            {
                if (!string.IsNullOrEmpty(instance.InstallPath))
                    instancePaths.Add(Path.GetFullPath(instance.InstallPath));

                var catalogMod = catalog.FirstOrDefault(c => c.Id == instance.BaseModId);
                var target = BuildDllTargetConfig(instance, catalogMod);
                if (_dllModificationService.IsDllInstalledInMod(dllConfig, target, platform))
                    count++;
            }

            foreach (var mod in catalog.Where(m =>
                         m.ModType.Equals("full", StringComparison.OrdinalIgnoreCase) &&
                         !string.IsNullOrEmpty(m.InstallPath) &&
                         Directory.Exists(m.InstallPath)))
            {
                var installPath = mod.InstallPath!;
                if (instancePaths.Contains(Path.GetFullPath(installPath)))
                    continue;

                if (_dllModificationService.IsDllInstalledInMod(dllConfig, mod, platform))
                    count++;
            }

            return count;
        }

        private void LoadDllInstallTargets()
        {
            _ = LoadDllInstallTargetsAndCompatibilityAsync();
        }

        private async Task LoadDllInstallTargetsAndCompatibilityAsync()
        {
            DllInstallTargets.Clear();
            _dllTargetItemSubscriptions.Clear();
            DllHiddenIncompatibleTargetCount = 0;

            if (SelectedDllMod == null)
                return;

            _dllCompatibilityLoadCts?.Cancel();
            _dllCompatibilityLoadCts = new CancellationTokenSource();
            var token = _dllCompatibilityLoadCts.Token;

            IsDllCompatibilityExpanded = false;
            IsDllCompatibilityLoading = true;
            _dllCompatNotWorkCount = 0;
            _dllCompatNotTestedCount = 0;
            _dllCompatSummaryKnown = false;
            this.RaisePropertyChanged(nameof(IsDllCompatibilityLoading));

            try
            {
                var matrix = new Dictionary<int, CompatibilityInfo>();
                if (_dllCompatibilityService != null)
                {
                    matrix = await _dllCompatibilityService.GetCompatibilityMatrixAsync(SelectedDllMod.Id, token);
                    if (token.IsCancellationRequested)
                        return;
                }

                string platform = DeterminePlatform();
                var dllConfig = ModItemAdapter.ToConfig(SelectedDllMod);
                var instanceRepo = App.GetService<IModInstanceRepository>();
                var instances = instanceRepo.GetPackInstances()
                    .Where(i => !string.IsNullOrEmpty(i.InstallPath) && Directory.Exists(i.InstallPath))
                    .OrderBy(i => i.DisplayName)
                    .ToList();
                var instancePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var catalog = new ConfigService().LoadConfig();
                var hiddenIncompatible = 0;
                // Per-version matrices: an instance on an older main-mod version has its own
                // statuses, the per-mod matrix above only reflects the current version.
                var versionMatrices = new Dictionary<(int, string), Dictionary<int, CompatibilityInfo>>();

                foreach (var instance in instances)
                {
                    instancePaths.Add(Path.GetFullPath(instance.InstallPath!));
                    var catalogMod = catalog.FirstOrDefault(c => c.Id == instance.BaseModId);
                    var target = BuildDllTargetConfig(instance, catalogMod);
                    var fullModId = catalogMod?.Id ?? instance.BaseModId;
                    var compat = await GetInstanceCompatibilityAsync(
                        matrix, versionMatrices, SelectedDllMod.Id, fullModId, instance.FullModVersion, token);
                    if (token.IsCancellationRequested)
                        return;
                    var installed = _dllModificationService.IsDllInstalledInMod(dllConfig, target, platform);

                    var item = ModItemAdapter.FromConfig(target);
                    item.TargetInstanceId = instance.InstanceId;
                    item.Name = instance.DisplayName;
                    AddDllInstallTargetRow(CreateDllInstallTargetRow(item, installed, compat?.Status == CompatibilityStatus.NotWork ? null : compat));
                }

                var legacyTargets = _dllModificationService.GetModsWithDllInstalled(dllConfig, platform)
                    .Concat(_dllModificationService.GetModsWithoutDllInstalled(dllConfig, platform))
                    .GroupBy(m => m.Id)
                    .Select(g => g.First())
                    .Where(m => !string.IsNullOrEmpty(m.InstallPath)
                                && Directory.Exists(m.InstallPath)
                                && !instancePaths.Contains(Path.GetFullPath(m.InstallPath)))
                    .OrderBy(m => m.ModName);

                foreach (var target in legacyTargets)
                {
                    matrix.TryGetValue(target.Id, out var compat);
                    var installed = _dllModificationService.IsDllInstalledInMod(dllConfig, target, platform);

                    var item = ModItemAdapter.FromConfig(target);
                    AddDllInstallTargetRow(CreateDllInstallTargetRow(item, installed, compat?.Status == CompatibilityStatus.NotWork ? null : compat));
                }

                DllHiddenIncompatibleTargetCount = hiddenIncompatible;
                PopulateDllCompatibilityLines(matrix, catalog);
                NotifyDllInspectorProperties();
            }
            catch (OperationCanceledException)
            {
                // Ignoruj anulowanie przy szybkim przełączaniu DLL
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error loading DLL targets: {ex.Message}");
            }
            finally
            {
                IsDllCompatibilityLoading = false;
                NotifyDllInspectorProperties();
            }
        }

        private async Task<CompatibilityInfo?> GetInstanceCompatibilityAsync(
            Dictionary<int, CompatibilityInfo> modMatrix,
            Dictionary<(int, string), Dictionary<int, CompatibilityInfo>> versionMatrices,
            int dllModId,
            int fullModId,
            string? fullModVersion,
            CancellationToken token)
        {
            modMatrix.TryGetValue(fullModId, out var modCompat);
            if (_dllCompatibilityService == null || string.IsNullOrWhiteSpace(fullModVersion))
                return modCompat;

            var key = (fullModId, fullModVersion);
            if (!versionMatrices.TryGetValue(key, out var versionMatrix))
            {
                versionMatrix = await _dllCompatibilityService.GetCompatibilityMatrixForFullModAsync(fullModId, fullModVersion, token);
                versionMatrices[key] = versionMatrix;
            }

            return ChooseInstanceCompatibility(modCompat, versionMatrix, dllModId);
        }

        /// <summary>
        /// Status of a DLL for an instance: the matrix of the instance's main-mod version wins;
        /// a DLL missing there is unknown (not the current version's status). Only with no
        /// data for that version at all (offline, unknown version) the per-mod status stays.
        /// </summary>
        internal static CompatibilityInfo? ChooseInstanceCompatibility(
            CompatibilityInfo? modCompat,
            IReadOnlyDictionary<int, CompatibilityInfo>? versionMatrix,
            int dllModId)
        {
            if (versionMatrix == null || versionMatrix.Count == 0)
                return modCompat;
            return versionMatrix.TryGetValue(dllModId, out var compat) ? compat : null;
        }

        private DllInstallTargetItem CreateDllInstallTargetRow(
            ModItem item,
            bool installed,
            CompatibilityInfo? compat)
        {
            var tooltip = CompatibilityDisplayHelper.GetStatusLabel(compat, _localizationService);
            var warning = CompatibilityDisplayHelper.GetWarning(compat, _localizationService);
            if (!string.IsNullOrWhiteSpace(warning))
                tooltip = $"{tooltip}\n{warning}";

            return new DllInstallTargetItem(item, installed, compat, tooltip);
        }

        private void AddDllInstallTargetRow(DllInstallTargetItem row)
        {
            DllInstallTargets.Add(row);
            _dllTargetItemSubscriptions.Add(
                row.WhenAnyValue(r => r.IsSelected)
                    .Subscribe(_ => this.RaisePropertyChanged(nameof(HasDllTargetPendingChanges))));
        }

        private void PopulateDllCompatibilityLines(
            IReadOnlyDictionary<int, CompatibilityInfo> matrix,
            IReadOnlyList<ModConfiguration> catalog)
        {
            var fullMods = catalog
                .Where(c => c.ModType.Equals("full", StringComparison.OrdinalIgnoreCase) && c.Id > 0)
                .OrderBy(c => c.ModName)
                .ToList();

            var lines = new List<(int Priority, DllCompatibilityLineItem Line)>();
            foreach (var fullMod in fullMods)
            {
                matrix.TryGetValue(fullMod.Id, out var compat);

                var status = compat?.Status ?? CompatibilityStatus.NotTested;
                if (status == CompatibilityStatus.NotWork)
                    _dllCompatNotWorkCount++;
                else if (status == CompatibilityStatus.NotTested)
                    _dllCompatNotTestedCount++;

                var line = CreateCompatLine(fullMod.ModName, compat);
                if (line == null)
                    continue;

                var priority = CompatibilityDisplayHelper.GetSortPriority(line.Status);
                lines.Add((priority, line));
            }

            DllCompatibilityLines.Clear();
            foreach (var entry in lines.OrderBy(x => x.Priority).ThenBy(x => x.Line.TargetName))
                DllCompatibilityLines.Add(entry.Line);

            _dllCompatSummaryKnown = true;
            RefreshDllCompatibilityDisplay();
        }

        private void NotifyDllInspectorProperties()
        {
            this.RaisePropertyChanged(nameof(IsDllPanelVisible));
            this.RaisePropertyChanged(nameof(IsBrowserDetailPanelVisible));
            this.RaisePropertyChanged(nameof(SelectedDllModName));
            this.RaisePropertyChanged(nameof(SelectedDllModVersion));
            this.RaisePropertyChanged(nameof(SelectedDllDescription));
            this.RaisePropertyChanged(nameof(SelectedDllInstalledInText));
            this.RaisePropertyChanged(nameof(HasDllInstalledInTargets));
            this.RaisePropertyChanged(nameof(HasDllTargetPendingChanges));
            this.RaisePropertyChanged(nameof(HasDllCompatibilityLines));
            this.RaisePropertyChanged(nameof(IsDllCompatibilityLoading));
            this.RaisePropertyChanged(nameof(ShowDllCompatibilityToggle));
            this.RaisePropertyChanged(nameof(DllCompatibilityToggleLabel));
            this.RaisePropertyChanged(nameof(DllHiddenIncompatibleTargetCount));
            this.RaisePropertyChanged(nameof(HasDllHiddenIncompatibleTargets));
            this.RaisePropertyChanged(nameof(DllCompatSummaryKnown));
            this.RaisePropertyChanged(nameof(DllCompatHasError));
            this.RaisePropertyChanged(nameof(DllCompatHasWarning));
            this.RaisePropertyChanged(nameof(DllCompatIsReady));
            this.RaisePropertyChanged(nameof(DllCompatHasPartial));
        }

        private async Task ApplyDllTargetChangesAsync()
        {
            if (SelectedDllMod == null)
                return;

            var pending = DllInstallTargets.Where(t => t.HasPendingChange).ToList();
            if (pending.Count == 0)
                return;

            foreach (var row in pending)
            {
                if (row.IsSelected && !row.WasInstalled)
                {
                    await InstallDllToMod(row.Target);
                }
                else if (!row.IsSelected && row.WasInstalled)
                    await UninstallDllFromMod(row.Target);
            }

            LoadDllInstallTargets();
            await LoadDllMods();
            await RefreshPackInstancesAsync();
        }

        private async Task InstallDllToMod(ModItem targetMod)
        {
            if (SelectedDllMod == null || targetMod == null)
                return;

            try
            {
                var dllConfig = ModItemAdapter.ToConfig(SelectedDllMod);
                var targetConfig = ModItemAdapter.ToConfig(targetMod);
                string platform = DeterminePlatform();

                string? amongVersion;
                string? fullModVersion;
                if (!string.IsNullOrEmpty(targetMod.TargetInstanceId))
                {
                    var instance = App.GetService<IModInstanceRepository>().GetInstance(targetMod.TargetInstanceId);
                    if (instance == null)
                        throw new InvalidOperationException("Target instance not found");
                    targetConfig = BuildDllTargetConfig(instance, targetConfig);
                    amongVersion = instance.AmongVersion;
                    fullModVersion = instance.FullModVersion;
                }
                else
                {
                    var map = await InstallationMapManager.LoadInstallationMapAsync(targetConfig.InstallPath);
                    amongVersion = map?.FullMod?.AmongVersion;
                    // Game and FULL versions must describe the same installation (catalog may be newer).
                    fullModVersion = map?.FullMod?.ModVersion;
                }
                var resolution = await new DllReleaseResolver(App.GetService<ISUSModderApiClient>())
                    .ResolveAsync(dllConfig, amongVersion, platform, null);
                if (resolution.Kind != DllResolutionKind.Matched || resolution.PinnedConfig == null)
                {
                    await ShowErrorDialogAsync(_localizationService.GetFormatted(
                        resolution.Kind == DllResolutionKind.NoCompatibleRelease ? "DllResolve.NoCompatibleRelease" : "DllResolve.ServerUnavailable", dllConfig.ModName),
                        _localizationService.Get("UI.DllManager.InstallTitle"));
                    return;
                }
                dllConfig = resolution.PinnedConfig;
                if (!resolution.IsCurrent)
                    ToastService.ShowInfo(_localizationService.GetFormatted("DllResolve.SelectedVersion", dllConfig.ModName ?? "", resolution.Version ?? ""), "");

                if (await IsDllInstallBlockedForTargetAsync(dllConfig.Id, targetConfig, resolution.Version, fullModVersion))
                {
                    await ShowErrorDialogAsync(
                        _localizationService.GetFormatted(
                            "UI.DllManager.InstallBlockedIncompatible",
                            targetMod.Name),
                        _localizationService.Get("UI.DllManager.InstallTitle"));
                    return;
                }

                if (!string.IsNullOrEmpty(targetMod.TargetInstanceId))
                {
                    await App.GetService<ModInstanceInstaller>()
                        .InstallDllToInstanceAsync(dllConfig, targetMod.TargetInstanceId, platform);
                    ToastService.ShowSuccess(
                        _localizationService.GetFormatted("Toast.DllInstalled", dllConfig.ModName ?? ""),
                        _localizationService.GetFormatted("Toast.DllInstalledIn", targetMod.Name));
                    return;
                }

                string? installedPath = await _dllModificationService.InstallDllToModAsync(dllConfig, targetConfig, platform);

                if (!string.IsNullOrEmpty(installedPath))
                {
                    ToastService.ShowSuccess(
                        _localizationService.GetFormatted("Toast.DllInstalled", dllConfig.ModName ?? ""),
                        _localizationService.GetFormatted("Toast.DllInstalledIn", targetMod.Name));
                }
                else
                {
                    // LastFailureCode to stan współdzielony serwisu: czytamy go od razu po wywołaniu.
                    await ShowErrorDialogAsync(
                        MapDownloadVerificationMessage(_dllModificationService.LastFailureCode)
                            ?? _localizationService.Get("UI.DllManager.InstallFailed"),
                        _localizationService.Get("UI.DllManager.InstallTitle"));
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error installing DLL: {ex.Message}");
                await ShowErrorDialogAsync(
                    _localizationService.GetFormatted("UI.DllManager.InstallError", ex.Message),
                    _localizationService.Get("UI.DllManager.InstallTitle"));
            }
            finally { NotifyStorageFilesChanged(); }
        }

        private async Task UninstallDllFromMod(ModItem targetMod)
        {
            if (SelectedDllMod == null || targetMod == null)
                return;

            try
            {
                bool confirm = await ShowConfirmDialogAsync(
                    _localizationService.GetFormatted(
                        "UI.DllManager.UninstallConfirm",
                        SelectedDllMod.Name,
                        targetMod.Name),
                    _localizationService.Get("UI.DllManager.UninstallTitle"));

                if (!confirm)
                    return;

                var dllConfig = ModItemAdapter.ToConfig(SelectedDllMod);
                var targetConfig = ModItemAdapter.ToConfig(targetMod);
                string platform = DeterminePlatform();

                bool success = await _dllModificationService.UninstallDllFromModAsync(dllConfig, targetConfig, platform);

                if (success)
                {
                    if (!string.IsNullOrEmpty(targetMod.TargetInstanceId))
                        RemoveDllRowsForInstance(targetMod.TargetInstanceId, dllConfig.Id);

                    ToastService.ShowInfo(
                        _localizationService.GetFormatted("Toast.DllRemoved", SelectedDllMod.Name),
                        _localizationService.GetFormatted("Toast.DllRemovedFrom", targetMod.Name));
                }
                else
                {
                    await ShowErrorDialogAsync(
                        _localizationService.Get("UI.DllManager.UninstallFailed"),
                        _localizationService.Get("UI.DllManager.UninstallTitle"));
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error uninstalling DLL: {ex.Message}");
                await ShowErrorDialogAsync(
                    _localizationService.GetFormatted("UI.DllManager.UninstallError", ex.Message),
                    _localizationService.Get("UI.DllManager.UninstallTitle"));
            }
            finally { NotifyStorageFilesChanged(); }
        }

        private async Task<bool> IsDllInstallBlockedForTargetAsync(int dllModId, ModConfiguration targetConfig, string? resolvedVersion, string? fullModVersion)
        {
            if (_dllCompatibilityService == null || targetConfig.Id <= 0)
                return false;

            var compat = await _dllCompatibilityService.CheckCompatibilityAsync(
                dllModId,
                resolvedVersion,
                targetConfig.Id,
                string.IsNullOrEmpty(fullModVersion) ? targetConfig.ModVersion : fullModVersion);

            return compat?.Status == CompatibilityStatus.NotWork;
        }

        private static void RemoveDllRowsForInstance(string instanceId, int dllModId)
        {
            var repo = App.GetService<IModInstanceRepository>();
            foreach (var row in repo.GetDlls(instanceId).Where(d => d.DllModId == dllModId).ToList())
                repo.RemoveDll(row.Id);
        }

        private static ModConfiguration BuildDllTargetConfig(ModInstance instance, ModConfiguration? catalogMod)
        {
            catalogMod ??= new ModConfiguration
            {
                Id = instance.BaseModId,
                ModName = instance.BaseModName,
                ModType = "full"
            };

            return new ModConfiguration
            {
                Id = catalogMod.Id,
                ModName = instance.DisplayName,
                ModType = "full",
                ModVersion = instance.FullModVersion,
                AmongVersion = instance.AmongVersion,
                InstallPath = instance.InstallPath,
                GitHubRepoOrLink = catalogMod.GitHubRepoOrLink,
                EpicGitHubRepoOrLink = catalogMod.EpicGitHubRepoOrLink,
                PngFileName = catalogMod.PngFileName
            };
        }

        // ─────────────────────────────────────────────
        // DLL Auto-Update Toggle
        // ─────────────────────────────────────────────

        /// <summary>
        /// Przełącza auto-update dla danego DLL (globalnie we wszystkich lokalizacjach).
        /// </summary>
        private void ToggleDllAutoUpdate(ModItem dllItem)
        {
            if (dllItem == null || dllItem.DllAutoUpdateNotInstalled)
                return;

            // Ustaw przeciwny stan; Mixed → ON
            bool newState = !dllItem.DllAutoUpdateEnabled || dllItem.DllAutoUpdateIsMixed;

            _ = ToggleDllAutoUpdateAsync(dllItem, newState);
        }

        private async Task ToggleDllAutoUpdateAsync(ModItem dllItem, bool enabled)
        {
            try
            {
                var configService = new ConfigService();
                var fullMods = configService.LoadConfig()
                    .Where(c => c.ModType == "full" && !string.IsNullOrEmpty(c.InstallPath))
                    .ToList();

                var updatedCount = await InstallationMapManager.SetDllAutoUpdateAsync(
                    dllItem.Id, fullMods, enabled);

                System.Diagnostics.Debug.WriteLine(
                    $"[DllAutoUpdate] Toggle {dllItem.Name} → {(enabled ? "ON" : "OFF")} ({updatedCount} lokalizacji)");

                // Odśwież stan w UI
                dllItem.DllAutoUpdateEnabled = enabled;
                dllItem.DllAutoUpdateIsMixed = false;
                dllItem.DllAutoUpdateNotInstalled = updatedCount == 0;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DllAutoUpdate] Error toggling {dllItem.Name}: {ex.Message}");
            }
        }

        /// <summary>
        /// Podpina się pod PropertyChanged każdego elementu DllMods, aby
        /// zapisywać zmiany DllAutoUpdateEnabled do InstallationMap.
        /// </summary>
        private void SubscribeToDllAutoUpdateChanges()
        {
            foreach (var item in DllMods)
            {
                // Unikaj wielokrotnych subskrypcji — odepnij najpierw
                item.PropertyChanged -= OnDllItemAutoUpdateChanged;
                item.PropertyChanged += OnDllItemAutoUpdateChanged;
            }
        }

        private void OnDllItemAutoUpdateChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(ModItem.DllAutoUpdateEnabled))
                return;

            if (sender is not ModItem dllItem)
                return;

            if (dllItem.DllAutoUpdateNotInstalled)
                return;

            // Wywołaj persystencję z aktualnym stanem (już ustawionym przez binding)
            _ = ToggleDllAutoUpdateAsync(dllItem, dllItem.DllAutoUpdateEnabled);
        }
    }
}
