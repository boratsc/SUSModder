using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Services
{
    /// <summary>
    /// Instalacja paczki modów: full mod, DLL katalogowe, external DLL i config ToU.
    /// Domyślnie tworzy nową lokalną instancję (InstallAsNewInstance).
    /// </summary>
    public sealed partial class ModPackInstaller
    {
        private static readonly HttpClient HttpClient = new() { Timeout = TimeSpan.FromMinutes(5) };

        private readonly HttpClient _httpClient;
        private readonly IConfiguration _configuration;
        private readonly ConfigService _configService;
        private readonly DllModificationService _dllService;
        private readonly ModInstanceInstaller? _instanceInstaller;
        private readonly IModInstanceRepository? _instanceRepository;
        private readonly IDiagnosticsOutput _log;
        private readonly EpicVersionManager? _epicVersionManager;
        private readonly LegendaryCommandRunner? _legendaryRunner;
        private ModVersionService? _versionService;
        private readonly string _apiV2BaseUrl;

        /// <summary>
        /// Fabryka managera do izolowanej instalacji gry w naprawie Epic. Aplikacja przekazuje własny
        /// <see cref="EpicVersionManager"/> (manager tworzy menedżera na osobnej konfiguracji legendary); bez managera
        /// naprawa Epic jest fail-closed — jedyny wyjątek to DI, gdy menedżer jest leniwie wstrzykiwany przez fabrykę
        /// (<see cref="ModPackInstaller(IConfiguration, ConfigService, DllModificationService, IDiagnosticsOutput,
        /// ModInstanceInstaller?, IModInstanceRepository?, Func{EpicVersionManager})"/>).
        /// </summary>
        private Func<IDiagnosticsOutput, string, string, IIsolatedEpicGameInstaller>? _repairEpicManagerFactory;

        public ModPackInstaller(
            IConfiguration configuration,
            ConfigService configService,
            DllModificationService dllService,
            IDiagnosticsOutput log,
            ModInstanceInstaller? instanceInstaller = null,
            IModInstanceRepository? instanceRepository = null)
            : this(configuration, configService, dllService, log, instanceInstaller, instanceRepository, (ModVersionService?)null)
        {
        }

        /// <summary>
        /// Instalator paczek z menedżerem Epic. Gdy manager jest podany, naprawa Epic potrafi odtworzyć przypiętą grę
        /// na osobnej konfiguracji legendary (sesja użytkownika jest tylko czytana); bez managera naprawa Epic jest
        /// fail-closed. Overlay zestawu instaluje zwykły instalator instancji.
        /// </summary>
        public ModPackInstaller(
            IConfiguration configuration,
            ConfigService configService,
            DllModificationService dllService,
            IDiagnosticsOutput log,
            ModInstanceInstaller? instanceInstaller,
            IModInstanceRepository? instanceRepository,
            EpicVersionManager epicVersionManager)
            : this(configuration, configService, dllService, log, instanceInstaller, instanceRepository, null, epicVersionManager)
        {
            EnableEpicRepair(epicVersionManager);
        }

        /// <summary>Spina zdolność naprawy Epic: instalacja gry na konfiguracji operacji (poza konfiguracją użytkownika).</summary>
        private void EnableEpicRepair(EpicVersionManager manager)
            => EnableEpicRepairWithRunner(manager, useConfigRunner: true);

        /// <summary>
        /// Spina naprawę Epic na managerze aplikacji. Oba warianty kopiują sesję przez guard; testy mogą jawnie
        /// wstrzyknąć runner instancji, a produkcja używa procesu legendary z konfiguracją operacji.
        /// </summary>
        private void EnableEpicRepairWithRunner(
            EpicVersionManager manager,
            bool useConfigRunner,
            LegendaryConfigCommandRunner? commandRunner = null)
            => _repairEpicManagerFactory = (log, configDirectory, _) => useConfigRunner
                ? manager.CreateIsolatedGameInstallerWithRunner(
                    configDirectory,
                    commandRunner ?? ((executablePath, arguments, timeout, onOutput, config) =>
                        manager.ExecuteLegendaryProcessAsync(executablePath, arguments, timeout, onOutput, config)))
                : manager.CreateIsolatedGameInstaller(
                    configDirectory,
                    (arguments, timeout, onOutput) => manager.ExecuteLegendaryProcessAsync(
                        manager.LegendaryToolPath, arguments, timeout, onOutput, configDirectory));

        /// <summary>
        /// Instalator paczek z menedżerem Epic wstrzykiwanym leniwie (DI): menedżer powstaje dopiero przy naprawie,
        /// więc tworzenie instalatora w UI nie wymaga go z góry. Bez menedżera naprawa Epic jest fail-closed.
        /// </summary>
        public ModPackInstaller(
            IConfiguration configuration,
            ConfigService configService,
            DllModificationService dllService,
            IDiagnosticsOutput log,
            ModInstanceInstaller? instanceInstaller,
            IModInstanceRepository? instanceRepository,
            Func<EpicVersionManager> epicVersionManagerFactory)
            : this(configuration, configService, dllService, log, instanceInstaller, instanceRepository, (ModVersionService?)null, null, null, null, epicVersionManagerFactory)
        {
        }

        /// <summary>Instalator naprawy z jawnie instancyjnym transportem i runnerem izolowanego managera (testy).</summary>
        internal ModPackInstaller(
            IConfiguration configuration,
            ConfigService configService,
            DllModificationService dllService,
            IDiagnosticsOutput log,
            ModInstanceInstaller? instanceInstaller,
            IModInstanceRepository? instanceRepository,
            EpicVersionManager epicVersionManager,
            HttpClient httpClient,
            LegendaryConfigCommandRunner repairLegendaryRunner,
            Func<string, Task<Stream>> repairContentFetcher)
            : this(configuration, configService, dllService, log, instanceInstaller, instanceRepository,
                (ModVersionService?)null, epicVersionManager, httpClient)
        {
            epicVersionManager.ContentFetcher = repairContentFetcher;
            EnableEpicRepairWithRunner(epicVersionManager, useConfigRunner: true, commandRunner: repairLegendaryRunner);
        }

        internal ModPackInstaller(
            IConfiguration configuration,
            ConfigService configService,
            DllModificationService dllService,
            IDiagnosticsOutput log,
            ModInstanceInstaller? instanceInstaller,
            IModInstanceRepository? instanceRepository,
            ModVersionService? versionService,
            EpicVersionManager? epicVersionManager = null,
            HttpClient? httpClient = null,
            LegendaryCommandRunner? legendaryRunner = null,
            Func<EpicVersionManager>? epicVersionManagerFactory = null)
        {
            _httpClient = httpClient ?? HttpClient;
            _configuration = configuration;
            _configService = configService;
            _dllService = dllService;
            _log = log;
            _instanceInstaller = instanceInstaller;
            _instanceRepository = instanceRepository;
            _epicVersionManager = epicVersionManager;
            _versionService = versionService;
            _legendaryRunner = legendaryRunner;
            _apiV2BaseUrl = (_configuration["Configuration:ApiV2BaseUrl"] ?? "https://susmodder.app/api/v2").TrimEnd('/');

            if (epicVersionManagerFactory != null)
            {
                // Ten sam manager, który używa aplikacja dla zwykłej instalacji Epic: menedżer naprawy dostaje
                // jego runner (fake w testach, prawdziwy proces w produkcji), a fabryka może powstać leniwie.
                var lazyManager = epicVersionManagerFactory();
                EnableEpicRepairWithRunner(lazyManager, useConfigRunner: false);
            }
        }

        public async Task<ModPackInstallResult> InstallPackAsync(
            ModPack pack,
            string platform,
            IProgress<(int percent, string message)>? progress = null,
            ModManagerUserCallbacks? modManagerCallbacks = null,
            string? displayName = null,
            CancellationToken ct = default)
        {
            if (_instanceInstaller != null)
                return await InstallPackAsNewInstanceAsync(
                    pack, platform, progress, modManagerCallbacks, displayName, ct);

            return await InstallPackLegacyAsync(pack, platform, progress, modManagerCallbacks, ct);
        }

        /// <summary>
        /// Aktualizuje istniejącą instancję zgodnie z manifestem zdalnej paczki (wersje z pack, nie latest z katalogu).
        /// </summary>
        public async Task<ModPackInstallResult> UpdateExistingInstanceAsync(
            string instanceId,
            ModPack pack,
            string platform,
            IProgress<(int percent, string message)>? progress = null,
            ModManagerUserCallbacks? modManagerCallbacks = null,
            CancellationToken ct = default)
        {
            var result = new ModPackInstallResult();

            if (_instanceInstaller == null || _instanceRepository == null)
            {
                result.ErrorMessage = "mod_instance_installer_unavailable";
                return result;
            }

            var instance = _instanceRepository.GetInstance(instanceId);
            if (instance == null)
            {
                result.ErrorMessage = "mod_instance_not_found";
                return result;
            }

            if (!TryResolveFullModConfig(pack, out var fullModConfig, out var resolveError) || fullModConfig == null)
            {
                result.ErrorMessage = resolveError ?? "mod_pack_missing_full_mod";
                return result;
            }

            var catalog = _configService.LoadConfig();
            var diag = new SimpleDiagnostics(_log);
            var callbacks = modManagerCallbacks ?? new ModManagerUserCallbacks();
            result.InstanceId = instanceId;

            try
            {
                var remoteFullVersion = pack.HasCustomFullMod
                    ? pack.CustomFullMod!.Version ?? string.Empty
                    : pack.FullMod?.Version ?? string.Empty;
                var localFullVersion = instance.FullModVersion ?? string.Empty;

                if (!string.IsNullOrWhiteSpace(remoteFullVersion) &&
                    !string.Equals(remoteFullVersion, localFullVersion, StringComparison.OrdinalIgnoreCase))
                {
                    progress?.Report((10, "full_mod"));
                    var progressReporter = new TupleProgressReporter(progress, 10, 50);
                    await _instanceInstaller.UpdateInstanceAsync(
                        instanceId,
                        fullModConfig,
                        catalog,
                        platform,
                        progressReporter,
                        diag,
                        callbacks);
                    result.InstalledMods.Add(fullModConfig.ModName ?? "full mod");
                }

                instance = _instanceRepository.GetInstance(instanceId)!;
                var localDlls = _instanceRepository.GetDlls(instanceId).ToList();

                var dllIndex = 0;
                var dllCount = pack.DllMods.Count;
                foreach (var dllEntry in pack.DllMods)
                {
                    ct.ThrowIfCancellationRequested();
                    dllIndex++;

                    var localDll = localDlls.FirstOrDefault(d => d.DllModId == dllEntry.DllModId);
                    var localVersion = localDll?.DllVersion ?? string.Empty;
                    var remoteVersion = dllEntry.DllModVersion ?? string.Empty;

                    if (string.Equals(localVersion, remoteVersion, StringComparison.OrdinalIgnoreCase))
                        continue;

                    var dllMod = catalog.FirstOrDefault(c => c.Id == dllEntry.DllModId);
                    if (dllMod == null)
                    {
                        result.FailedMods.Add($"DLL#{dllEntry.DllModId}");
                        continue;
                    }

                    var pinnedDll = CloneForInstall(dllMod, dllEntry.DllModVersion);
                    var pct = 55 + (dllIndex * 20 / Math.Max(1, dllCount));
                    progress?.Report((pct, dllMod.ModName ?? $"DLL#{dllEntry.DllModId}"));

                    try
                    {
                        await _instanceInstaller.InstallDllToInstanceAsync(pinnedDll, instanceId, platform, diag);
                        result.InstalledMods.Add(dllMod.ModName ?? $"DLL#{dllEntry.DllModId}");
                    }
                    catch (Exception ex)
                    {
                        _log.Write($"[ModPackInstaller] DLL update failed: {ex.Message}");
                        result.FailedMods.Add(dllMod.ModName ?? $"DLL#{dllEntry.DllModId}");
                    }
                }

                var targetMod = TargetModFromInstance(instance, fullModConfig);
                foreach (var ext in EnumerateExternalDlls(pack))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!string.Equals(ext.VtStatus, "clean", StringComparison.OrdinalIgnoreCase))
                    {
                        result.FailedMods.Add(ext.FileName);
                        continue;
                    }

                    var localExtDll = localDlls.FirstOrDefault(d =>
                        d.Source == "external" &&
                        string.Equals(
                            d.InstalledPath?.Split('\\', '/').LastOrDefault(),
                            ext.FileName,
                            StringComparison.OrdinalIgnoreCase));

                    if (localExtDll != null &&
                        !string.IsNullOrEmpty(ext.Sha256) &&
                        string.Equals(localExtDll.Sha256, ext.Sha256, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    progress?.Report((78, ext.FileName));
                    var ok = await InstallExternalDllAsync(pack.PackCode, ext, targetMod, ct);
                    if (ok)
                        result.InstalledMods.Add(ext.FileName);
                    else
                        result.FailedMods.Add(ext.FileName);
                }

                if (pack.TouConfig.HasValue && pack.TouConfig.Value.ValueKind != JsonValueKind.Undefined)
                {
                    progress?.Report((90, "tou_config"));
                    ModInstanceTouConfigService.ApplyJsonToGlobalFile(pack.TouConfig.Value);
                    ModInstanceTouConfigService.SaveSnapshot(_instanceRepository, instanceId, pack.TouConfig.Value);
                    result.InstalledMods.Add("ToU config");
                }

                result.Success = result.InstalledMods.Count > 0 || result.FailedMods.Count == 0;
                progress?.Report((100, "done"));
                return result;
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPackInstaller] UpdateExistingInstanceAsync: {ex.Message}");
                result.Success = false;
                result.ErrorMessage = ex.Message;
                return result;
            }
        }

        private bool TryResolveFullModConfig(ModPack pack, out ModConfiguration? fullModConfig, out string? errorMessage)
        {
            fullModConfig = null;
            errorMessage = null;

            var usingCustomFull = pack.HasCustomFullMod;
            var customFull = pack.CustomFullMod;

            if (!usingCustomFull && pack.FullMod == null)
            {
                errorMessage = "mod_pack_missing_full_mod";
                return false;
            }

            var allConfigs = _configService.LoadConfig();
            if (usingCustomFull)
            {
                if (string.IsNullOrWhiteSpace(customFull!.DownloadUrl))
                {
                    errorMessage = "custom_full_download_missing";
                    return false;
                }

                if (!TryBuildCustomFullModConfig(pack, customFull, out fullModConfig, out errorMessage))
                    return false;

                return true;
            }

            var fullMod = pack.FullMod!;
            var match = allConfigs.FirstOrDefault(c => c.Id == fullMod.Id);
            if (match == null)
            {
                errorMessage = "mod_pack_full_mod_not_in_catalog";
                return false;
            }

            fullModConfig = CloneForInstall(match, fullMod.Version);
            return true;
        }

        private async Task<(ModConfiguration? Config, string? Error)> TryResolveFullModConfigAsync(
            ModPack pack,
            CancellationToken ct,
            AmongVersionSourceMode amongVersionMode = AmongVersionSourceMode.NormalizeForInstall)
        {

            var usingCustomFull = pack.HasCustomFullMod;
            var customFull = pack.CustomFullMod;

            if (!usingCustomFull && pack.FullMod == null)
                return (null, "mod_pack_missing_full_mod");

            var allConfigs = _configService.LoadConfig();
            if (usingCustomFull)
            {
                if (string.IsNullOrWhiteSpace(customFull!.DownloadUrl))
                    return (null, "custom_full_download_missing");

                if (!TryBuildCustomFullModConfig(pack, customFull, out var customConfig, out var customError))
                    return (null, customError);

                if (amongVersionMode == AmongVersionSourceMode.StrictRawForRepair)
                {
                    // Artefakt ma wartość, ale nieścisłą: metadata (przycinana) nie może jej po cichu zastąpić —
                    // to wciąż ta sama wadliwa paczka, tylko ukryta w drugim źródle.
                    if (!string.IsNullOrWhiteSpace(customFull.AmongVersion) &&
                        !IsExactGameVersion(customFull.AmongVersion))
                        return (null, "mod_pack_full_mod_among_version_unresolved");

                    customConfig!.AmongVersion = WithExactGameVersion(
                        customConfig!, pack, bypassTrimmedMetadata: true)?.AmongVersion ?? string.Empty;
                }

                return (customConfig, null);
            }

            var fullMod = pack.FullMod!;
            var match = allConfigs.FirstOrDefault(c => c.Id == fullMod.Id);
            if (match == null)
                return (null, "mod_pack_full_mod_not_in_catalog");

            var fullModConfig = CloneForInstall(match, fullMod.Version);
            if (IsLatestVersion(fullMod.Version))
                return (fullModConfig, null);

            var requestedVersion = fullModConfig.ModVersion;
            // Domyślny tryb (NormalizeForInstall) zachowuje dotychczasowe zachowanie instalacji/aktualizacji.
            var (resolved, error) = await ResolveAmongVersionAsync(
                match, requestedVersion, amongVersionMode, ct);

            if (error != null)
                return (null, error);

            fullModConfig.AmongVersion = resolved;
            return (fullModConfig, null);
        }

        /// <summary>Tryb rozstrzygania wersji gry moda: instalacja normalizuje, naprawa wymaga surowej dokładnej daty.</summary>
        internal enum AmongVersionSourceMode
        {
            NormalizeForInstall,
            StrictRawForRepair
        }

        /// <summary>
        /// Wersja gry dla pinu: katalog (current + releases), potem historia. Zwykła instalacja/aktualizacja bez zmian
        /// (kandydaci normalizowani i porównywani po znormalizowanej wartości). Naprawa porównuje surowo — odstające
        /// spacje albo nierozróżnialne warianty to błąd przed jakimkolwiek zgadywaniem.
        /// </summary>
        private async Task<(string? AmongVersion, string? Error)> ResolveAmongVersionAsync(
            ModConfiguration match,
            string requestedVersion,
            AmongVersionSourceMode mode,
            CancellationToken ct)
            => mode == AmongVersionSourceMode.NormalizeForInstall
                ? await ResolveAmongVersionNormalizedAsync(match, requestedVersion, ct)
                : await ResolveAmongVersionStrictRawAsync(match, requestedVersion, ct);

        private async Task<(string? AmongVersion, string? Error)> ResolveAmongVersionNormalizedAsync(
            ModConfiguration match,
            string requestedVersion,
            CancellationToken ct)
        {
            var catalogCandidates = DistinctAmongVersions((match.AvailableReleases?
                .Where(r => string.Equals(r.Version, requestedVersion, StringComparison.OrdinalIgnoreCase))
                .Select(r => r.AmongVersion) ?? Enumerable.Empty<string>())
                .Append(string.Equals(match.ModVersion, requestedVersion, StringComparison.OrdinalIgnoreCase)
                    ? match.AmongVersion
                    : null));

            if (catalogCandidates.Count == 1)
                return (catalogCandidates[0], null);

            if (catalogCandidates.Count > 1)
                return (null, "mod_pack_full_mod_among_version_unresolved");

            try
            {
                var versionService = _versionService ??= new ModVersionService(_log);
                var history = await versionService.GetVersionHistoryAsync(match.Id, ct);
                var historyCandidates = DistinctAmongVersions(history
                    .Where(v => string.Equals(v.ModVersion, requestedVersion, StringComparison.OrdinalIgnoreCase))
                    .Select(v => v.AmongVersion));

                if (historyCandidates.Count == 1)
                    return (historyCandidates[0], null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPackInstaller] Nie udało się pobrać historii wersji moda {match.Id}: {ex.Message}");
            }

            _log.Write($"[ModPackInstaller] Brak jednoznacznego AmongVersion dla moda {match.Id} w wersji '{requestedVersion}'.");
            return (null, "mod_pack_full_mod_among_version_unresolved");
        }

        /// <summary>
        /// Naprawa: źródłem jest SUROWA wartość katalogu/historii dla pinu (bez normalizacji kandydatów), więc odstające
        /// spacje i warianty, które normalizacja by skleiła, są rozstrzygane jawnie. Brak / kilkuwariantowość / wariant
        /// nie będący dokładną datą = fail-closed.
        /// </summary>
        private async Task<(string? AmongVersion, string? Error)> ResolveAmongVersionStrictRawAsync(
            ModConfiguration match,
            string requestedVersion,
            CancellationToken ct)
        {
            // Surowe źródła katalogu (current + releases): bez Trim, bez scalania wariantów zapisu.
            var catalogRaw = (match.AvailableReleases?
                    .Where(r => MatchesPinnedVersion(r.Version, requestedVersion))
                    .Select(r => r.AmongVersion) ?? Enumerable.Empty<string?>())
                .Append(MatchesPinnedVersion(match.ModVersion, requestedVersion) ? match.AmongVersion : null)
                .Where(v => v != null)
                .Select(v => v!)
                .ToList();

            // Wyłącznie BRAK kandydata pozwala pytać historię: obecny, ale nierozstrzygnięty katalog to błąd — wtedy
            // historia z poprawną datą nie może przykryć wadliwego źródła, które naprawa miałaby zainstalować.
            var catalog = SelectStrictRawCandidate(catalogRaw, $"katalogu moda {match.Id} w wersji '{requestedVersion}'");
            if (catalog.AmongVersion != null)
                return catalog;

            if (catalogRaw.Count > 0)
                return catalog;

            List<ModVersionHistory> history;
            try
            {
                var versionService = _versionService ??= new ModVersionService(_log);
                history = await versionService.GetVersionHistoryAsync(match.Id, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPackInstaller] Nie udało się pobrać historii wersji moda {match.Id}: {ex.Message}");
                return (null, "mod_pack_full_mod_among_version_unresolved");
            }

            var historyRaw = history
                .Where(v => MatchesPinnedVersion(v.ModVersion, requestedVersion))
                .Select(v => v.AmongVersion)
                .ToList();

            return SelectStrictRawCandidate(historyRaw, $"historii moda {match.Id} w wersji '{requestedVersion}'");
        }

        /// <summary>
        /// Wersja pinu dla HISTORII: porównywana po trimie i bez wielkości liter. Wystarcza w obu trybach, bo samą
        /// odstającą wartość AmongVersion (spacje/warianty) rozstrzyga dopiero <see cref="SelectStrictRawCandidate"/>
        /// w trybie naprawy — a pin z odstającymi spacjami po trimie i tak nie zgadza się z wersją wpisu.
        /// </summary>
        private static bool MatchesPinnedVersion(string? candidate, string requestedVersion)
            => string.Equals(candidate?.Trim(), requestedVersion, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Jeden surowy kandydat: obecny, dokładna data, bez odstających spacji i bez dwóch różnych wartości. Wszystko
        /// inne = błąd (fail-closed). Zwraca surowy string — bez normalizacji.
        /// </summary>
        private (string? AmongVersion, string? Error) SelectStrictRawCandidate(
            IEnumerable<string?> rawCandidates,
            string where)
        {
            var candidates = rawCandidates.ToList();

            // Odstająca spacja (np. " 2026-8-18") przechodziłaby normalizację; naprawa musi ją odrzucić, nie przyciąć.
            var spaced = candidates.FirstOrDefault(
                c => !string.IsNullOrWhiteSpace(c) && c != c!.Trim());
            if (spaced != null)
            {
                _log.Write($"[ModPackInstaller] Naprawa: odstające spacje w AmongVersion ({where}): '{spaced}'.");
                return (null, "mod_pack_full_mod_among_version_unresolved");
            }

            var valid = candidates
                .Where(c => !string.IsNullOrEmpty(c) && IsExactGameVersion(c))
                .Select(c => c!)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (valid.Count == 1)
                return (valid[0], null);

            _log.Write(
                $"[ModPackInstaller] Naprawa: brak jednoznacznej dokładnej daty AmongVersion ({where}); " +
                $"kandydaci=[{string.Join(", ", candidates.Select(c => c ?? "<null>"))}].");
            return (null, "mod_pack_full_mod_among_version_unresolved");
        }

        private static List<string> DistinctAmongVersions(IEnumerable<string?> candidates) => candidates
            .Select(AmongUsVersionHelper.NormalizeAmongVersion)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        private static bool IsLatestVersion(string? version) =>
            string.IsNullOrWhiteSpace(version) ||
            string.Equals(version.Trim(), "latest", StringComparison.OrdinalIgnoreCase);

        private async Task<ModPackInstallResult> InstallPackAsNewInstanceAsync(
            ModPack pack,
            string platform,
            IProgress<(int percent, string message)>? progress,
            ModManagerUserCallbacks? modManagerCallbacks,
            string? displayName,
            CancellationToken ct)
        {
            var result = new ModPackInstallResult();

            var usingCustomFull = pack.HasCustomFullMod;
            var customFull = pack.CustomFullMod;

            if (!usingCustomFull && pack.FullMod == null)
            {
                result.ErrorMessage = "mod_pack_missing_full_mod";
                return result;
            }

            var allConfigs = _configService.LoadConfig();
            ModConfiguration fullModConfig;
            if (usingCustomFull)
            {
                if (string.IsNullOrWhiteSpace(customFull!.DownloadUrl))
                {
                    result.ErrorMessage = "custom_full_download_missing";
                    return result;
                }

                if (!TryBuildCustomFullModConfig(pack, customFull, out var built, out var buildError))
                {
                    result.ErrorMessage = buildError;
                    return result;
                }

                fullModConfig = built!;
            }
            else
            {
                var resolved = await TryResolveFullModConfigAsync(pack, ct);
                if (resolved.Config == null)
                {
                    result.ErrorMessage = resolved.Error ?? "mod_pack_missing_full_mod";
                    result.FailedMods.Add(pack.ModName ?? $"mod#{pack.FullMod!.Id}");
                    return result;
                }

                fullModConfig = resolved.Config;
            }

            var modToInstall = fullModConfig;
            var instanceName = string.IsNullOrWhiteSpace(displayName)
                ? (pack.ModName ?? fullModConfig.ModName ?? "Zestaw")
                : displayName.Trim();

            try
            {
                progress?.Report((5, "Instalacja moda głównego..."));
                var progressReporter = new TupleProgressReporter(progress, 5, 45);
                var diag = new SimpleDiagnostics(_log);
                var callbacks = modManagerCallbacks ?? new ModManagerUserCallbacks();

                var origin = usingCustomFull ? ModInstanceOrigins.SharedPackCustomFull : ModInstanceOrigins.SharedPack;
                var instance = await _instanceInstaller!.InstallFullModInstanceAsync(
                    modToInstall,
                    instanceName,
                    platform,
                    progressReporter,
                    diag,
                    callbacks,
                    origin: origin,
                    sourcePackCode: pack.PackCode);

                result.InstanceId = instance.InstanceId;
                result.InstalledMods.Add(fullModConfig.ModName ?? "full mod");

                var dllProgressBase = 50;
                var dllCount = pack.DllMods.Count;
                var dllIndex = 0;
                foreach (var dllEntry in pack.DllMods)
                {
                    ct.ThrowIfCancellationRequested();
                    dllIndex++;
                    var dllMod = allConfigs.FirstOrDefault(c => c.Id == dllEntry.DllModId);
                    if (dllMod == null)
                    {
                        result.FailedMods.Add($"DLL#{dllEntry.DllModId}");
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(dllEntry.DllModVersion) &&
                        !string.Equals(dllEntry.DllModVersion, "latest", StringComparison.OrdinalIgnoreCase))
                    {
                        dllMod = CloneForInstall(dllMod, dllEntry.DllModVersion);
                    }

                    var pct = dllProgressBase + (dllIndex * 25 / Math.Max(1, dllCount));
                    progress?.Report((pct, $"Instalacja {dllMod.ModName}..."));

                    try
                    {
                        await _instanceInstaller.InstallDllToInstanceAsync(dllMod, instance.InstanceId, platform, diag);
                        result.InstalledMods.Add(dllMod.ModName ?? $"DLL#{dllEntry.DllModId}");
                    }
                    catch (Exception ex)
                    {
                        _log.Write($"[ModPackInstaller] DLL install failed: {ex.Message}");
                        result.FailedMods.Add(dllMod.ModName ?? $"DLL#{dllEntry.DllModId}");
                    }
                }

                var targetMod = TargetModFromInstance(instance, fullModConfig);
                foreach (var ext in EnumerateExternalDlls(pack))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!string.Equals(ext.VtStatus, "clean", StringComparison.OrdinalIgnoreCase))
                    {
                        result.FailedMods.Add(ext.FileName);
                        continue;
                    }

                    progress?.Report((78, $"Pobieranie {ext.FileName}..."));
                    var ok = await InstallExternalDllAsync(pack.PackCode, ext, targetMod, ct);
                    if (ok)
                        result.InstalledMods.Add(ext.FileName);
                    else
                        result.FailedMods.Add(ext.FileName);
                }

                if (pack.TouConfig.HasValue && pack.TouConfig.Value.ValueKind != JsonValueKind.Undefined)
                {
                    progress?.Report((90, "Stosowanie configu ToU..."));
                    ModInstanceTouConfigService.ApplyJsonToGlobalFile(pack.TouConfig.Value);
                    if (!string.IsNullOrEmpty(result.InstanceId) && _instanceRepository != null)
                        ModInstanceTouConfigService.SaveSnapshot(_instanceRepository, result.InstanceId, pack.TouConfig.Value);
                    result.InstalledMods.Add("ToU config");
                }

                result.Success = result.FailedMods.Count == 0 || result.InstalledMods.Count > 0;
                progress?.Report((100, "Gotowe"));
                return result;
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPackInstaller] {ex.Message}");
                result.Success = false;
                result.ErrorMessage = ex.Message;
                return result;
            }
        }

        private async Task<ModPackInstallResult> InstallPackLegacyAsync(
            ModPack pack,
            string platform,
            IProgress<(int percent, string message)>? progress,
            ModManagerUserCallbacks? modManagerCallbacks,
            CancellationToken ct)
        {
            var result = new ModPackInstallResult();

            var usingCustomFull = pack.HasCustomFullMod;
            var customFull = pack.CustomFullMod;

            if (!usingCustomFull && pack.FullMod == null)
            {
                result.ErrorMessage = "Brak moda głównego.";
                return result;
            }

            var allConfigs = _configService.LoadConfig();
            ModConfiguration fullModConfig;

            if (usingCustomFull)
            {
                if (string.IsNullOrWhiteSpace(customFull!.DownloadUrl))
                {
                    result.ErrorMessage = "custom_full_download_missing";
                    return result;
                }

                if (!TryBuildCustomFullModConfig(pack, customFull, out var built, out var buildError))
                {
                    result.ErrorMessage = buildError;
                    return result;
                }

                fullModConfig = built!;
            }
            else
            {
                var resolved = await TryResolveFullModConfigAsync(pack, ct);
                if (resolved.Config == null)
                {
                    result.ErrorMessage = resolved.Error ?? "mod_pack_full_mod_not_in_catalog";
                    result.FailedMods.Add(pack.ModName ?? $"mod#{pack.FullMod!.Id}");
                    return result;
                }
                fullModConfig = resolved.Config;
            }

            try
            {
                progress?.Report((5, "Instalacja moda głównego..."));

                if (string.IsNullOrEmpty(fullModConfig.InstallPath))
                {
                    var modManager = new ModManager(_configuration);
                    var progressReporter = new SimpleProgressReporter(p => progress?.Report((5 + p / 2, "Pobieranie moda głównego...")));
                    var diag = new SimpleDiagnostics(_log);
                    var callbacks = modManagerCallbacks ?? new ModManagerUserCallbacks();

                    var installResult = await modManager.ModifyAsync(
                        fullModConfig,
                        allConfigs,
                        progressReporter,
                        diag,
                        callbacks,
                        platform);
                    if (!installResult.Success)
                    {
                        result.Success = false;
                        result.ErrorMessage = installResult.ErrorMessage ?? "Nie udało się zainstalować moda głównego.";
                        result.FailedMods.Add(fullModConfig.ModName ?? "full mod");
                        return result;
                    }

                    allConfigs = _configService.LoadConfig();
                    fullModConfig = allConfigs.FirstOrDefault(c => c.Id == fullModConfig.Id) ?? fullModConfig;
                    result.InstalledMods.Add(fullModConfig.ModName ?? "full mod");
                }
                else
                {
                    result.SkippedMods.Add(fullModConfig.ModName ?? "full mod");
                }

                if (string.IsNullOrEmpty(fullModConfig.InstallPath))
                {
                    result.Success = false;
                    result.ErrorMessage = "Nie udało się zainstalować moda głównego.";
                    result.FailedMods.Add(fullModConfig.ModName ?? "full mod");
                    return result;
                }

                var dllProgressBase = 50;
                var dllCount = pack.DllMods.Count;
                var dllIndex = 0;
                foreach (var dllEntry in pack.DllMods)
                {
                    ct.ThrowIfCancellationRequested();
                    dllIndex++;
                    var dllMod = allConfigs.FirstOrDefault(c => c.Id == dllEntry.DllModId);
                    if (dllMod == null)
                    {
                        result.FailedMods.Add($"DLL#{dllEntry.DllModId}");
                        continue;
                    }

                    var pct = dllProgressBase + (dllIndex * 20 / Math.Max(1, dllCount));
                    progress?.Report((pct, $"Instalacja {dllMod.ModName}..."));

                    if (_dllService.IsDllInstalledInMod(dllMod, fullModConfig, platform))
                    {
                        result.SkippedMods.Add(dllMod.ModName ?? $"DLL#{dllEntry.DllModId}");
                        continue;
                    }

                    var installResult = await _dllService.InstallDllToModAsync(dllMod, fullModConfig, platform);
                    if (installResult != null)
                        result.InstalledMods.Add(dllMod.ModName ?? $"DLL#{dllEntry.DllModId}");
                    else
                        result.FailedMods.Add(dllMod.ModName ?? $"DLL#{dllEntry.DllModId}");
                }

                foreach (var ext in EnumerateExternalDlls(pack))
                {
                    ct.ThrowIfCancellationRequested();
                    if (!string.Equals(ext.VtStatus, "clean", StringComparison.OrdinalIgnoreCase))
                    {
                        result.FailedMods.Add(ext.FileName);
                        continue;
                    }

                    progress?.Report((75, $"Pobieranie {ext.FileName}..."));
                    var ok = await InstallExternalDllAsync(pack.PackCode, ext, fullModConfig, ct);
                    if (ok)
                        result.InstalledMods.Add(ext.FileName);
                    else
                        result.FailedMods.Add(ext.FileName);
                }

                if (pack.TouConfig.HasValue && pack.TouConfig.Value.ValueKind != JsonValueKind.Undefined)
                {
                    progress?.Report((90, "Stosowanie configu ToU..."));
                    ModInstanceTouConfigService.ApplyJsonToGlobalFile(pack.TouConfig.Value);
                    result.InstalledMods.Add("ToU config");
                }

                result.Success = result.FailedMods.Count == 0 || result.InstalledMods.Count > 0;
                progress?.Report((100, "Gotowe"));
                return result;
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPackInstaller] {ex.Message}");
                result.Success = false;
                result.ErrorMessage = ex.Message;
                return result;
            }
        }

        private static ModConfiguration CloneForInstall(ModConfiguration source, string? version)
        {
            var clone = new ModConfiguration
            {
                Id = source.Id,
                ModName = source.ModName,
                ModType = source.ModType,
                ModVersion = source.ModVersion,
                AmongVersion = source.AmongVersion,
                GitHubRepoOrLink = source.GitHubRepoOrLink,
                EpicGitHubRepoOrLink = source.EpicGitHubRepoOrLink,
                Description = source.Description,
                PngFileName = source.PngFileName,
                DllInstallPath = source.DllInstallPath,
                InstallPath = source.InstallPath
            };

            var requestedVersion = version?.Trim();
            if (!IsLatestVersion(requestedVersion))
            {
                clone.ModVersion = requestedVersion!;
            }

            return clone;
        }

        internal static bool TryBuildCustomFullModConfig(
            ModPack pack,
            ModPackCustomArtifact customFull,
            out ModConfiguration? config,
            out string? errorMessage)
        {
            config = null;
            errorMessage = null;

            var amongVersion = ResolveCustomFullAmongVersion(pack, customFull);
            if (string.IsNullOrWhiteSpace(amongVersion))
            {
                errorMessage = "custom_full_among_version_missing";
                return false;
            }

            config = new ModConfiguration
            {
                Id = 0,
                ModName = string.IsNullOrWhiteSpace(customFull.DisplayName)
                    ? customFull.FileName
                    : customFull.DisplayName,
                ModType = "full",
                ModVersion = customFull.Version ?? string.Empty,
                AmongVersion = amongVersion,
                GitHubRepoOrLink = customFull.DownloadUrl ?? string.Empty,
                EpicGitHubRepoOrLink = customFull.DownloadUrl ?? string.Empty,
                DllInstallPath = "BepInEx/plugins"
            };
            return true;
        }

        /// <summary>
        /// Wersja gry zestawu musi być dokładną, prawdziwą datą <c>R-M-D</c>: normalizacja zostawia dowolny string,
        /// a instalator Epic wpisuje tę wartość do nazwy manifestu.
        /// </summary>
        internal static bool IsExactGameVersion(string? amongVersion) =>
            GameIntegration.IsolatedEpicVersionManager.TryFormatExactManifestVersion(amongVersion, out _);

        /// <summary>
        /// AmongVersion z artefaktu, potem z metadata paczki (kompatybilność ze starym API).
        /// </summary>
        internal static string? ResolveCustomFullAmongVersion(ModPack pack, ModPackCustomArtifact customFull)
        {
            var fromArtifact = AmongUsVersionHelper.NormalizeAmongVersion(customFull.AmongVersion);
            if (!string.IsNullOrWhiteSpace(fromArtifact))
                return fromArtifact;

            if (ModPackService.TryReadAmongVersionFromMetadata(pack.Metadata, out var fromMeta))
                return AmongUsVersionHelper.NormalizeAmongVersion(fromMeta);

            return null;
        }

        private static ModConfiguration TargetModFromInstance(ModInstance instance, ModConfiguration catalogMod)
        {
            return new ModConfiguration
            {
                Id = catalogMod.Id,
                ModName = catalogMod.ModName,
                ModType = "full",
                ModVersion = instance.FullModVersion,
                AmongVersion = instance.AmongVersion,
                InstallPath = instance.InstallPath,
                GitHubRepoOrLink = catalogMod.GitHubRepoOrLink,
                EpicGitHubRepoOrLink = catalogMod.EpicGitHubRepoOrLink,
                PngFileName = catalogMod.PngFileName
            };
        }

        private static IEnumerable<ModPackExternalDll> EnumerateExternalDlls(ModPack pack)
        {
            foreach (var ext in pack.ExternalDlls)
                yield return ext;

            foreach (var artifact in pack.CustomArtifacts)
            {
                if (!IsDllArtifact(artifact))
                    continue;

                yield return new ModPackExternalDll
                {
                    FileName = artifact.FileName,
                    Sha256 = artifact.Sha256,
                    FileSize = artifact.FileSize,
                    VtStatus = artifact.Status,
                    VtPermalink = artifact.VtPermalink,
                    DownloadUrl = artifact.DownloadUrl,
                    DllInstallPath = artifact.DllInstallPath,
                    Version = artifact.Version
                };
            }
        }

        private static bool IsDllArtifact(ModPackCustomArtifact artifact) =>
            string.Equals(artifact.ModType, "dll", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(artifact.SourceKind, "uploaded_dll", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(artifact.SourceKind, "github_dll", StringComparison.OrdinalIgnoreCase);

        private async Task<bool> InstallExternalDllAsync(
            string packCode, ModPackExternalDll ext, ModConfiguration targetMod, CancellationToken ct)
        {
            try
            {
                var downloadUrl = ext.DownloadUrl;
                if (string.IsNullOrEmpty(downloadUrl))
                {
                    downloadUrl = $"{_apiV2BaseUrl}/modpacks/{packCode}/dlls/{ext.Sha256}";
                }

                var response = await _httpClient.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode)
                {
                    _log.Write($"[ModPackInstaller] External DLL download failed: {response.StatusCode}");
                    return false;
                }

                if (response.Content.Headers.ContentLength > 10 * 1024 * 1024)
                {
                    _log.Write($"[ModPackInstaller] External DLL too large: {response.Content.Headers.ContentLength} bytes");
                    return false;
                }

                var bytes = await response.Content.ReadAsByteArrayAsync(ct);
                if (!string.IsNullOrWhiteSpace(ext.Sha256) &&
                    !Sha256Verifier.VerifyBytes(bytes, ext.Sha256))
                {
                    _log.Write($"[ModPackInstaller] External DLL SHA256 mismatch: {ext.FileName}");
                    return false;
                }

                var actualPath = PathSettings.GetActualModPath(targetMod.InstallPath!);
                if (!TryResolveSafeDllDirectory(actualPath, ext.DllInstallPath, out var pluginsDir))
                {
                    _log.Write($"[ModPackInstaller] Unsafe DLL install path blocked: {ext.DllInstallPath}");
                    return false;
                }

                if (!TryResolveSafeDllPath(pluginsDir, ext.FileName, out var safeDest))
                {
                    _log.Write($"[ModPackInstaller] Path traversal blocked: {ext.FileName}");
                    return false;
                }

                Directory.CreateDirectory(pluginsDir);
                var tempPath = Path.Combine(pluginsDir, $".{Path.GetFileName(safeDest)}.{Guid.NewGuid():N}.tmp");
                try
                {
                    await File.WriteAllBytesAsync(tempPath, bytes, ct);
                    File.Move(tempPath, safeDest, overwrite: true);
                }
                catch
                {
                    TryDeleteTempFile(tempPath);
                    throw;
                }
                _log.Write($"[ModPackInstaller] External DLL saved: {safeDest}");
                return true;
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPackInstaller] External DLL error: {ex.Message}");
                return false;
            }
        }

        internal static bool TryResolveSafeDllDirectory(string actualModPath, string? dllInstallPath, out string safeDirectory)
        {
            safeDirectory = string.Empty;

            if (string.IsNullOrWhiteSpace(actualModPath))
                return false;

            var relativePath = string.IsNullOrWhiteSpace(dllInstallPath)
                ? Path.Combine("BepInEx", "plugins")
                : dllInstallPath.Trim().Replace('/', Path.DirectorySeparatorChar);

            if (string.Equals(relativePath, "plugins", StringComparison.OrdinalIgnoreCase) ||
                relativePath.StartsWith("plugins" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                relativePath = Path.Combine("BepInEx", relativePath);
            }

            if (string.Equals(Path.GetExtension(relativePath), ".dll", StringComparison.OrdinalIgnoreCase))
            {
                relativePath = Path.GetDirectoryName(relativePath) ?? Path.Combine("BepInEx", "plugins");
            }

            if (Path.IsPathRooted(relativePath) ||
                relativePath.Contains("..", StringComparison.Ordinal) ||
                relativePath.Contains(':', StringComparison.Ordinal))
                return false;

            var fullActualPath = Path.GetFullPath(actualModPath);
            var pluginsRoot = Path.GetFullPath(Path.Combine(fullActualPath, "BepInEx", "plugins"));
            var targetDirectory = Path.GetFullPath(Path.Combine(fullActualPath, relativePath));

            if (!IsSameOrChildPath(targetDirectory, pluginsRoot))
                return false;

            safeDirectory = targetDirectory;
            return true;
        }

        private static bool IsSameOrChildPath(string candidate, string root)
        {
            var normalizedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var normalizedCandidate = candidate.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            return string.Equals(normalizedCandidate, normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
                   normalizedCandidate.StartsWith(
                       normalizedRoot + Path.DirectorySeparatorChar,
                       StringComparison.OrdinalIgnoreCase);
        }

        private static void TryDeleteTempFile(string tempPath)
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch
            {
                // best-effort cleanup only
            }
        }

        internal static bool TryResolveSafeDllPath(string pluginsDir, string fileName, out string safePath)
        {
            safePath = string.Empty;

            if (string.IsNullOrWhiteSpace(fileName))
                return false;

            if (Path.IsPathRooted(fileName) ||
                fileName.Contains("..", StringComparison.Ordinal) ||
                fileName.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
                fileName.Contains(Path.AltDirectorySeparatorChar, StringComparison.Ordinal) ||
                fileName.Contains(':', StringComparison.Ordinal))
                return false;

            var safeFileName = Path.GetFileName(fileName);
            if (string.IsNullOrWhiteSpace(safeFileName))
                return false;

            if (safeFileName is "." or "..")
                return false;

            if (!string.Equals(Path.GetExtension(safeFileName), ".dll", StringComparison.OrdinalIgnoreCase))
                return false;

            var dest = Path.Combine(pluginsDir, safeFileName);
            var fullDest = Path.GetFullPath(dest);
            var fullPluginsDir = Path.GetFullPath(pluginsDir);

            if (!fullDest.StartsWith(fullPluginsDir, StringComparison.OrdinalIgnoreCase))
                return false;

            safePath = fullDest;
            return true;
        }

        private sealed class SimpleProgressReporter : IProgressReporter
        {
            private readonly Action<int> _onProgress;
            public SimpleProgressReporter(Action<int> onProgress) => _onProgress = onProgress;
            public void Report(int percent, string? message = null) => _onProgress(percent);
        }

        private sealed class TupleProgressReporter : IProgressReporter
        {
            private readonly IProgress<(int percent, string message)>? _progress;
            private readonly int _min;
            private readonly int _max;

            public TupleProgressReporter(IProgress<(int percent, string message)>? progress, int min, int max)
            {
                _progress = progress;
                _min = min;
                _max = max;
            }

            public void Report(int percent, string? message = null)
            {
                var mapped = _min + (percent * (_max - _min) / 100);
                _progress?.Report((mapped, message ?? string.Empty));
            }
        }

        private sealed class SimpleDiagnostics : IDiagnosticsOutput
        {
            private readonly IDiagnosticsOutput _inner;
            public SimpleDiagnostics(IDiagnosticsOutput inner) => _inner = inner;
            public void Write(string message) => _inner.Write($"[ModPackInstaller] {message}");
        }
    }
}
