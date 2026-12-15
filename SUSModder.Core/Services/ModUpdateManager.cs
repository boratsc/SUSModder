using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Services;
using SUSModder.Core.Repositories;
using System.IO;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Services
{
    public class ModUpdateManager
    {
        private readonly ConfigService _configService;
        private readonly ConfigRepository _configRepository;
        private bool _catalogUnavailable;

        public ModUpdateManager()
        {
            _configService = new ConfigService();
            _configRepository = new ConfigRepository();
        }

        /// <summary>Wyłącznie dla testów: wstrzyknięcie źródła katalogu (bez sięgania do API).</summary>
        internal ModUpdateManager(ConfigService configService, ConfigRepository configRepository)
        {
            _configService = configService;
            _configRepository = configRepository;
        }

        public async Task<ModUpdateResult> CheckForUpdatesAsync()
        {
            try
            {
                AppDiagnostics.Write("Checking for mod updates...");
                _catalogUnavailable = false;

                var currentConfigs = _configService.LoadConfig();
                var installedConfigs = currentConfigs.Where(c => !string.IsNullOrEmpty(c.InstallPath)).ToList();
                var uninstalledConfigs = currentConfigs.Where(c => string.IsNullOrEmpty(c.InstallPath)).ToList();

                // 1. Sprawdź aktualizacje dla zainstalowanych modów
                var availableUpdates = await CheckInstalledModUpdatesAsync(currentConfigs);
                // 2. Aktualizuj konfigurację dla niezainstalowanych modów (cicho)
                bool configUpdated = await UpdateUninstalledModsConfigAsync(uninstalledConfigs);

                return new ModUpdateResult
                {
                    InstalledModUpdates = availableUpdates,
                    ConfigWasUpdated = configUpdated,
                    CatalogUnavailable = _catalogUnavailable,
                    Success = true
                };
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"Error during update check: {ex.Message}");
                return new ModUpdateResult
                {
                    Success = false,
                    ErrorMessage = ex.Message
                };
            }
        }

        private async Task<List<ModUpdateInfo>> CheckInstalledModUpdatesAsync(List<ModConfiguration> currentConfigs)
        {
            var availableUpdates = new List<ModUpdateInfo>();
            bool configChanged = false;
            var filled = new Dictionary<int, (string? PngFileName, string? DllInstallPath)>();

            List<ModConfiguration>? remoteConfigs;
            // ZAWSZE pobieramy świeże dane z API do porównania wersji.
            // Dane z bazy zawierają lokalną wersję, co zafałszowuje porównanie.
            // LoadConfigFromApiAsync daje czyste dane katalogowe.
            remoteConfigs = await _configRepository.LoadConfigFromApiAsync();

            if (remoteConfigs == null || remoteConfigs.Count == 0)
            {
                AppDiagnostics.Write("❌ remoteConfigs is NULL or empty!");
                _catalogUnavailable = true;
                return availableUpdates;
            }

            foreach (var config in currentConfigs.Where(c =>
                         string.Equals(c.ModType, "full", StringComparison.OrdinalIgnoreCase) &&
                         !string.IsNullOrEmpty(c.InstallPath)))
            {
                ModConfiguration? updatedConfig = StableUpdateTarget.Resolve(remoteConfigs.FirstOrDefault(r => r.Id == config.Id));
                if (updatedConfig != null)
                {
                    bool updated = false;

                    AppDiagnostics.Write($"[DEBUG] {config.ModName} (ID: {config.Id}) - Local PngFileName: '{config.PngFileName}', Remote PngFileName: '{updatedConfig.PngFileName}'");

                    if (string.IsNullOrEmpty(config.PngFileName) && !string.IsNullOrEmpty(updatedConfig.PngFileName))
                    {
                        AppDiagnostics.Write($"[DEBUG] UZUPEŁNIAM PngFileName dla {config.ModName} (ID: {config.Id}) z '{config.PngFileName}' na '{updatedConfig.PngFileName}'");
                        config.PngFileName = updatedConfig.PngFileName;
                        updated = true;
                    }
                    if (string.IsNullOrEmpty(config.DllInstallPath) && !string.IsNullOrEmpty(updatedConfig.DllInstallPath))
                    {
                        AppDiagnostics.Write($"[DEBUG] UZUPEŁNIAM DllInstallPath dla {config.ModName} (ID: {config.Id}) z '{config.DllInstallPath}' na '{updatedConfig.DllInstallPath}'");
                        config.DllInstallPath = updatedConfig.DllInstallPath;
                        updated = true;
                    }

                    if (updated)
                    {
                        configChanged = true;
                        filled[config.Id] = (config.PngFileName, config.DllInstallPath);
                    }

                    // Pobierz RZECZYWISTĄ wersję i flagi z Installation Map (a nie z config.json cache!)
                    string installedVersion = config.ModVersion ?? "Nieznana";
                    bool disableAutoUpdatePrompt = false;
                    string? pinnedInstallVersion = null;

                    try
                    {
                        // POPRAWKA: Użyj await zamiast GetAwaiter().GetResult() aby uniknąć deadlocka
                        var installMap = await InstallationMapManager.LoadInstallationMapAsync(config.InstallPath);
                        if (IsPackOriginInstallation(installMap))
                        {
                            AppDiagnostics.Write($"[ModUpdateManager] Pomijam zwykłe sprawdzanie aktualizacji dla moda z paczki: {config.ModName}");
                            continue;
                        }
                        if (installMap?.FullMod != null && !string.IsNullOrEmpty(installMap.FullMod.ModVersion))
                        {
                            if (!InstallationMapMatchesMod(installMap.FullMod, config))
                            {
                                AppDiagnostics.Write($"[ModUpdateManager] Pomijam niespójny wpis instalacji dla {config.ModName}: mapa wskazuje {installMap.FullMod.ModName} (ID: {installMap.FullMod.ModId})");
                                continue;
                            }

                            installedVersion = installMap.FullMod.ModVersion;
                            disableAutoUpdatePrompt = installMap.FullMod.DisableAutoUpdatePrompt;
                            pinnedInstallVersion = installMap.FullMod.PinnedInstallVersion;
                            AppDiagnostics.Write($"[ModUpdateManager] {config.ModName} - rzeczywista wersja z InstallationMap: {installedVersion}");
                        }
                    }
                    catch (Exception ex)
                    {
                        AppDiagnostics.Write($"[ModUpdateManager] Nie udało się odczytać InstallationMap dla {config.ModName}: {ex.Message}");
                        // Fallback do config.json
                    }

                    // Porównaj RZECZYWISTĄ wersję z wersją z API
                    bool pinnedToCurrentVersion =
                        disableAutoUpdatePrompt &&
                        !string.IsNullOrWhiteSpace(pinnedInstallVersion) &&
                        string.Equals(installedVersion, pinnedInstallVersion, StringComparison.OrdinalIgnoreCase);

                    if (pinnedToCurrentVersion)
                    {
                        AppDiagnostics.Write($"[ModUpdateManager] Pomijam auto-update check dla przypiętej wersji moda {config.ModName}: {installedVersion}");
                        continue;
                    }

                    if (IsUpdateCandidate(installedVersion, updatedConfig))
                    {
                        AppDiagnostics.Write($"[ModUpdateManager] ✓ Znaleziono aktualizację dla {config.ModName}: {installedVersion} → {updatedConfig.ModVersion}");

                        availableUpdates.Add(new ModUpdateInfo
                        {
                            ModName = config.ModName,
                            CurrentVersion = installedVersion,  // ← RZECZYWISTA wersja!
                            NewVersion = updatedConfig.ModVersion ?? "Nieznana",
                            Description = updatedConfig.Description ?? "",
                            IsSelected = true,
                            LocalMod = config,
                            RemoteMod = updatedConfig
                        });
                    }
                }
                else
                {
                    AppDiagnostics.Write($"[DEBUG] Brak remoteConfig dla {config.ModName} (ID: {config.Id})");
                }
            }

            if (configChanged)
            {
                AppDiagnostics.Write("[DEBUG] Zapisuję config po uzupełnieniu PngFileName/DllInstallPath dla zainstalowanych modów");
                // Tylko uzupełnione pola na aktualnych wierszach: zapis całej migawki z początku sprawdzenia
                // nadpisałby wiersz cofnięty w tym czasie po nieudanej aktualizacji innego moda (SUS-49, review #107).
                ConfigManager.UpdateMods(rows => FillMissingCatalogFields(rows, filled));

                AppDiagnostics.Write("[DEBUG] Zapisano config. Sprawdzam zawartość:");
                var checkConfigs = _configService.LoadConfig();
                var syzyf = checkConfigs.FirstOrDefault(c => c.Id == 14);
                if (syzyf != null)
                    AppDiagnostics.Write($"[DEBUG] Po zapisie: Syzyfowa Beta PngFileName = '{syzyf.PngFileName}'");
            }

            AppDiagnostics.Write($"Found {availableUpdates.Count} updates for installed mods");
            return availableUpdates;
        }

        /// <summary>Uzupełnia puste PngFileName/DllInstallPath z <paramref name="filled"/>; zwraca tylko zmienione wiersze.</summary>
        internal static List<ModConfiguration> FillMissingCatalogFields(
            List<ModConfiguration> rows,
            IReadOnlyDictionary<int, (string? PngFileName, string? DllInstallPath)> filled)
        {
            var changed = new List<ModConfiguration>();
            foreach (var row in rows)
            {
                if (!filled.TryGetValue(row.Id, out var source))
                    continue;
                bool touched = false;
                if (string.IsNullOrEmpty(row.PngFileName) && !string.IsNullOrEmpty(source.PngFileName))
                {
                    row.PngFileName = source.PngFileName;
                    touched = true;
                }
                if (string.IsNullOrEmpty(row.DllInstallPath) && !string.IsNullOrEmpty(source.DllInstallPath))
                {
                    row.DllInstallPath = source.DllInstallPath;
                    touched = true;
                }
                if (touched)
                    changed.Add(row);
            }
            return changed;
        }

        internal static bool IsUpdateCandidate(string installedVersion, ModConfiguration remoteMod) =>
            !remoteMod.IsBeta &&
            ModInstanceUpdateChecker.HasNewerCatalogVersion(installedVersion, remoteMod.ModVersion);

        internal static bool IsPackOriginInstallation(InstallationMap? map) =>
            !string.IsNullOrWhiteSpace(map?.SourcePackCode);

        private static bool InstallationMapMatchesMod(FullModInstallation fullMod, ModConfiguration config)
        {
            if (fullMod.ModId > 0 && config.Id > 0 && fullMod.ModId != config.Id)
                return false;

            if (!string.IsNullOrWhiteSpace(fullMod.ModName) &&
                !string.IsNullOrWhiteSpace(config.ModName) &&
                !string.Equals(fullMod.ModName.Trim(), config.ModName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }

        private async Task<bool> UpdateUninstalledModsConfigAsync(List<ModConfiguration> uninstalledConfigs)
        {
            try
            {
                AppDiagnostics.Write($"Updating config for {uninstalledConfigs.Count} uninstalled mods...");

                // Użyj ConfigRepository zamiast ConfigService
                var remoteConfigs = await _configRepository.LoadConfigFromApiAsync();

                // DODAJ WIĘCEJ DEBUGOWANIA
                if (remoteConfigs == null)
                {
                    AppDiagnostics.Write("❌ LoadConfigFromApiAsync returned NULL");
                    return false;
                }

                if (!remoteConfigs.Any())
                {
                    AppDiagnostics.Write("❌ LoadConfigFromApiAsync returned empty list");
                    return false;
                }

                AppDiagnostics.Write($"✅ Loaded {remoteConfigs.Count} remote configs from API");

                // DEBUGUJ KONKRETNY MOD
                foreach (var remoteMod in remoteConfigs.Take(3)) // Pokaż pierwsze 3
                {
                    AppDiagnostics.Write($"  Remote mod: {remoteMod.ModName} v{remoteMod.ModVersion} (ID: {remoteMod.Id})");
                }

                var currentConfigs = _configService.LoadConfig();

                // DEBUGUJ LOKALNE MODY
                AppDiagnostics.Write($"Local configs count: {currentConfigs.Count}");
                foreach (var localMod in currentConfigs.Where(c => string.IsNullOrEmpty(c.InstallPath)).Take(3))
                {
                    AppDiagnostics.Write($"  Local uninstalled mod: {localMod.ModName} v{localMod.ModVersion} (ID: {localMod.Id})");
                }

                bool configChanged = false;

                // 1. Aktualizuj istniejące niezainstalowane mody
                var updatedCount = await UpdateExistingUninstalledMods(uninstalledConfigs, remoteConfigs, currentConfigs);
                if (updatedCount > 0) configChanged = true;

                // 2. Usuń mody które nie istnieją już na serwerze
                var removedCount = RemoveObsoleteMods(uninstalledConfigs, remoteConfigs, currentConfigs);
                if (removedCount > 0) configChanged = true;

                // 3. Dodaj nowe mody z serwera
                var addedCount = AddNewMods(remoteConfigs, currentConfigs);
                if (addedCount > 0) configChanged = true;

                // 4. Zapisz zmiany jeśli były jakieś aktualizacje
                if (configChanged)
                {
                    AppDiagnostics.Write($"💾 Saving config changes...");
                    ConfigManager.SaveConfig(DeduplicateConfigsById(currentConfigs));
                    AppDiagnostics.Write($"✅ Config saved: {updatedCount} updated, {removedCount} removed, {addedCount} added");

                    AppDiagnostics.Write($"Config updated: {updatedCount} updated, {removedCount} removed, {addedCount} added");
                }
                else
                {
                    AppDiagnostics.Write("No changes needed for uninstalled mods config");
                }

                return configChanged;
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"❌ Error updating uninstalled mods config: {ex.Message}");
                AppDiagnostics.Write($"❌ Stack trace: {ex.StackTrace}");
                return false;
            }
        }

        private async Task<int> UpdateExistingUninstalledMods(List<ModConfiguration> uninstalledConfigs,
            List<ModConfiguration> remoteConfigs, List<ModConfiguration> currentConfigs)
        {
            return await Task.Run(() =>
            {
                int updatedCount = 0;

                foreach (var localMod in uninstalledConfigs)
                {
                    var remoteMod = remoteConfigs.FirstOrDefault(r => r.Id == localMod.Id);
                    if (remoteMod != null && HasModChanged(localMod, remoteMod))
                    {
                        var configToUpdate = currentConfigs.FirstOrDefault(c => c.Id == localMod.Id);
                        if (configToUpdate != null)
                        {
                            UpdateModConfiguration(configToUpdate, remoteMod);
                            updatedCount++;

                            AppDiagnostics.Write($"Updated uninstalled mod: {configToUpdate.ModName} " +
                                $"({localMod.ModVersion} → {remoteMod.ModVersion})");
                        }
                    }
                }

                return updatedCount;
            });
        }

        private bool HasModChanged(ModConfiguration local, ModConfiguration remote)
        {
            bool nameChanged = !string.Equals(local.ModName, remote.ModName, StringComparison.OrdinalIgnoreCase);
            bool versionChanged = !string.Equals(local.ModVersion, remote.ModVersion, StringComparison.OrdinalIgnoreCase);
            bool descChanged = !string.Equals(local.Description, remote.Description, StringComparison.OrdinalIgnoreCase);
            // Uzupełniaj linki tylko gdy lokalnie puste — API v2 zwraca URL-e pobierania zamiast linków GitHub.
            bool githubChanged = string.IsNullOrEmpty(local.GitHubRepoOrLink) &&
                !string.IsNullOrEmpty(remote.GitHubRepoOrLink);
            bool epicChanged = string.IsNullOrEmpty(local.EpicGitHubRepoOrLink) &&
                !string.IsNullOrEmpty(remote.EpicGitHubRepoOrLink);

            // Nowe: sprawdź czy są puste pola do uzupełnienia
            bool pngChanged = string.IsNullOrEmpty(local.PngFileName) && !string.IsNullOrEmpty(remote.PngFileName);
            bool dllPathChanged = string.IsNullOrEmpty(local.DllInstallPath) && !string.IsNullOrEmpty(remote.DllInstallPath);

            bool hasChanged = nameChanged || versionChanged || descChanged || githubChanged || epicChanged || pngChanged || dllPathChanged
                || local.IsBeta != remote.IsBeta
                || !string.Equals(local.LatestStableVersion, remote.LatestStableVersion, StringComparison.Ordinal)
                || !string.Equals(local.LatestBetaVersion, remote.LatestBetaVersion, StringComparison.Ordinal);

            // DEBUGUJ KONKRETNE ZMIANY
            if (hasChanged)
            {
                AppDiagnostics.Write($"🔄 Mod {local.ModName} (ID: {local.Id}) has changes:");
                if (nameChanged) AppDiagnostics.Write($"  Name: '{local.ModName}' → '{remote.ModName}'");
                if (versionChanged) AppDiagnostics.Write($"  Version: '{local.ModVersion}' → '{remote.ModVersion}'");
                if (descChanged) AppDiagnostics.Write($"  Description changed");
                if (githubChanged) AppDiagnostics.Write($"  GitHub link changed");
                if (epicChanged) AppDiagnostics.Write($"  Epic link changed");
                if (pngChanged) AppDiagnostics.Write($"  PngFileName uzupełnione z API");
                if (dllPathChanged) AppDiagnostics.Write($"  DllInstallPath uzupełnione z API");
            }

            return hasChanged;
        }

        private void UpdateModConfiguration(ModConfiguration target, ModConfiguration source)
        {
            var originalInstallPath = target.InstallPath;

            AppDiagnostics.Write($"🔄 Updating mod config for {target.ModName}:");
            AppDiagnostics.Write($"  Name: '{target.ModName}' → '{source.ModName}'");
            AppDiagnostics.Write($"  Version: '{target.ModVersion}' → '{source.ModVersion}'");

            target.ModName = source.ModName;
            target.ModVersion = source.ModVersion;
            target.Description = source.Description;
            if (string.IsNullOrEmpty(target.GitHubRepoOrLink))
                target.GitHubRepoOrLink = source.GitHubRepoOrLink;
            if (string.IsNullOrEmpty(target.EpicGitHubRepoOrLink))
                target.EpicGitHubRepoOrLink = source.EpicGitHubRepoOrLink;
            target.AmongVersion = source.AmongVersion;
            target.ModType = source.ModType;

            // 3.1-11: metadane wersji beta pochodzą wyłącznie z katalogu.
            target.IsBeta = source.IsBeta;
            target.LatestStableVersion = source.LatestStableVersion;
            target.LatestBetaVersion = source.LatestBetaVersion;
            target.AvailableReleases = source.AvailableReleases;

            // UZUPEŁNIJ BRAKUJĄCE POLA
            if (string.IsNullOrEmpty(target.PngFileName) && !string.IsNullOrEmpty(source.PngFileName))
                target.PngFileName = source.PngFileName;
            if (string.IsNullOrEmpty(target.DllInstallPath) && !string.IsNullOrEmpty(source.DllInstallPath))
                target.DllInstallPath = source.DllInstallPath;

            // Zachowaj oryginalną ścieżkę instalacji
            target.InstallPath = originalInstallPath;

            var versionLabel = target.ModVersion?.StartsWith("v", StringComparison.OrdinalIgnoreCase) == true
                ? target.ModVersion
                : $"v{target.ModVersion}";
            AppDiagnostics.Write($"✅ Updated mod config: {target.ModName} {versionLabel}");
        }

        private int RemoveObsoleteMods(List<ModConfiguration> uninstalledConfigs,
            List<ModConfiguration> remoteConfigs, List<ModConfiguration> currentConfigs)
        {
            // API v2 zwraca mniejszy katalog niż legacy — nie usuwaj lokalnych wpisów katalogowych.
            _ = uninstalledConfigs;
            _ = remoteConfigs;
            _ = currentConfigs;
            return 0;
        }

        private static List<ModConfiguration> DeduplicateConfigsById(List<ModConfiguration> configs)
        {
            var result = new List<ModConfiguration>(configs.Count);
            var seen = new HashSet<int>();

            foreach (var config in configs)
            {
                if (seen.Add(config.Id))
                    result.Add(config);
            }

            return result;
        }

        private int AddNewMods(List<ModConfiguration> remoteConfigs, List<ModConfiguration> currentConfigs)
        {
            int addedCount = 0;

            foreach (var remoteMod in remoteConfigs)
            {
                var existingMod = currentConfigs.FirstOrDefault(c => c.Id == remoteMod.Id);
                if (existingMod == null)
                {
                    var newMod = new ModConfiguration
                    {
                        Id = remoteMod.Id,
                        ModName = remoteMod.ModName,
                        ModVersion = remoteMod.ModVersion,
                        Description = remoteMod.Description,
                        GitHubRepoOrLink = remoteMod.GitHubRepoOrLink,
                        EpicGitHubRepoOrLink = remoteMod.EpicGitHubRepoOrLink,
                        AmongVersion = remoteMod.AmongVersion,
                        ModType = remoteMod.ModType,
                        InstallPath = string.Empty,
                        PngFileName = remoteMod.PngFileName,           // <-- dodano
                        DllInstallPath = remoteMod.DllInstallPath      // <-- dodano
                    };

                    currentConfigs.Add(newMod);
                    addedCount++;

                    AppDiagnostics.Write($"Added new mod: {newMod.ModName} (ID: {newMod.Id})");
                }
            }

            return addedCount;
        }
    }

    public class ModUpdateResult
    {
        public List<ModUpdateInfo> InstalledModUpdates { get; set; } = new();
        public bool ConfigWasUpdated { get; set; }
        public bool Success { get; set; }
        public string? ErrorMessage { get; set; }

        /// <summary>
        /// Katalog z API nie wczytał się (null albo pusta lista). Success zostaje true dla zgodności z wołającymi,
        /// którzy traktują to jak „brak aktualizacji"; ścieżki pokazujące wynik użytkownikowi muszą to rozróżnić.
        /// </summary>
        public bool CatalogUnavailable { get; set; }
    }
}
