using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Repositories;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Services
{
    public class ConfigService
    {
        private readonly IDiagnosticsOutput? _diagnostics;

        public ConfigService()
        {
        }

        public ConfigService(IDiagnosticsOutput? diagnostics)
        {
            _diagnostics = diagnostics;
        }

        /// <summary>
        /// Ładuje konfigurację modów z pliku config.json lub z API.
        /// </summary>
        public List<ModConfiguration> LoadConfig()
        {
            return ConfigManager.LoadConfig();
        }

        /// <summary>
        /// W pełni asynchroniczna wersja LoadConfig - unika blokującego .GetAwaiter().GetResult()
        /// przy pobieraniu konfiguracji z API (15s timeout).
        /// Cache'owanie odbywa się w ConfigManager (30s TTL, unieważniany przy SaveConfig).
        /// </summary>
        public Task<List<ModConfiguration>> LoadConfigAsync()
        {
            return ConfigManager.LoadConfigAsync();
        }

        /// <summary>
        /// Czyści cache konfiguracji w ConfigManager.
        /// Wywołaj po ręcznej zmianie configu, aby następne LoadConfigAsync pobrało świeże dane.
        /// </summary>
        public void InvalidateConfigCache()
        {
            ConfigManager.InvalidateConfigCache();
        }

        /// <summary>
        /// Zapisuje konfigurację modów do pliku config.json (ConfigManager automatycznie unieważnia cache).
        /// </summary>
        public void SaveConfig(List<ModConfiguration> configs)
        {
            ConfigManager.SaveConfig(configs);
        }

        public string GetAppVersion() => AppVersionInfo.GetAppVersion();

        public async Task<ModConfiguration?> CheckInstanceUpdateAsync(ModInstance instance)
        {
            if (instance == null)
                throw new ArgumentNullException(nameof(instance));

            try
            {
                var latestConfigs = await LoadConfigFromApiAsync();
                if (latestConfigs == null || latestConfigs.Count == 0)
                    latestConfigs = LoadConfig();

                var latestMod = StableUpdateTarget.Resolve(latestConfigs.FirstOrDefault(c => c.Id == instance.BaseModId));
                if (latestMod == null || latestMod.IsBeta)
                    return null;

                var installedVersion = instance.FullModVersion ?? "unknown";
                if (!string.IsNullOrEmpty(instance.InstallPath) && Directory.Exists(instance.InstallPath))
                {
                    try
                    {
                        var installMap = await InstallationMapManager.LoadInstallationMapAsync(instance.InstallPath);
                        if (installMap?.FullMod != null && !string.IsNullOrEmpty(installMap.FullMod.ModVersion))
                            installedVersion = installMap.FullMod.ModVersion;
                    }
                    catch (Exception ex)
                    {
                        AppDiagnostics.Write(
                            $"[ConfigService] Nie udało się odczytać InstallationMap dla instancji {instance.InstanceId}: {ex.Message}");
                    }
                }

                if (!IsNewerVersion(latestMod.ModVersion, installedVersion))
                    return null;

                AppDiagnostics.Write(
                    $"[ConfigService] ✓ Aktualizacja instancji {instance.DisplayName}: {installedVersion} → {latestMod.ModVersion}");
                return latestMod;
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write(
                    $"[ConfigService] Błąd sprawdzania aktualizacji instancji {instance.InstanceId}: {ex.Message}");
                return null;
            }
        }

        /// <summary>Ustawiane przez CheckSingleModUpdateAsync, gdy katalog API nie odpowiedział (null z metody to wtedy nie "brak aktualizacji").</summary>
        public bool CatalogUnavailable { get; private set; }

        public async Task<ModConfiguration?> CheckSingleModUpdateAsync(string modName)
        {
            CatalogUnavailable = false;
            try
            {
                var currentConfigs = LoadConfig();
                var currentMod = currentConfigs.FirstOrDefault(c => c.ModName == modName);

                if (currentMod == null)
                    return null;

                // Pobierz najnowszą konfigurację z API
                var latestConfigs = await LoadConfigFromApiAsync();
                if (latestConfigs == null || latestConfigs.Count == 0)
                {
                    CatalogUnavailable = true;
                    return null;
                }
                var latestMod = StableUpdateTarget.Resolve(latestConfigs.FirstOrDefault(c => c.ModName == modName));

                if (latestMod == null || latestMod.IsBeta)
                    return null;

                // Pobierz RZECZYWISTĄ wersję z Installation Map (a nie z config.json cache!)
                string installedVersion = currentMod.ModVersion ?? "unknown";

                if (!string.IsNullOrEmpty(currentMod.InstallPath))
                {
                    try
                    {
                        var installMap = await InstallationMapManager.LoadInstallationMapAsync(currentMod.InstallPath);
                        if (installMap?.FullMod != null && !string.IsNullOrEmpty(installMap.FullMod.ModVersion))
                        {
                            installedVersion = installMap.FullMod.ModVersion;
                            AppDiagnostics.Write($"[ConfigService] {modName} - rzeczywista wersja z InstallationMap: {installedVersion}");
                        }
                    }
                    catch (Exception ex)
                    {
                        _diagnostics.TryWrite($"[ConfigService] Nie udało się odczytać InstallationMap dla {modName}: {ex.Message}");
                        // Fallback do config.json
                    }
                }

                // Sprawdź czy jest nowsza wersja (porównaj z RZECZYWISTĄ wersją!)
                if (IsNewerVersion(latestMod.ModVersion, installedVersion))
                {
                    // Zachowaj ścieżkę instalacji z obecnej konfiguracji
                    latestMod.InstallPath = currentMod.InstallPath;
                    latestMod.LastUpdated = currentMod.LastUpdated;

                    AppDiagnostics.Write($"[ConfigService] ✓ Wykryto aktualizację: {modName} ({installedVersion} → {latestMod.ModVersion})");
                    return latestMod;
                }

                AppDiagnostics.Write($"[ConfigService] Brak aktualizacji dla {modName} (zainstalowana: {installedVersion}, najnowsza: {latestMod.ModVersion})");
                return null; // Brak aktualizacji
            }
            catch (Exception ex)
            {
                _diagnostics.TryWrite($"Error checking update for {modName}: {ex.Message}");
                return null;
            }
        }

        public async Task<bool> UpdateSingleModConfigAsync(ModConfiguration updatedMod)
        {
            return await Task.Run(() =>
            {
                try
                {
                    var existingMod = LoadConfig().FirstOrDefault(c => c.ModName == updatedMod.ModName);
                    if (existingMod != null)
                        updatedMod.Popularity30d = existingMod.Popularity30d;

                    // Tylko ten wiersz (upsert): zapis całej listy z pamięci mógłby cofnąć inne mody.
                    SaveConfig(new List<ModConfiguration> { updatedMod });
                    return true;
                }
                catch (Exception ex)
                {
                    _diagnostics.TryWrite($"Error updating config for {updatedMod.ModName}: {ex.Message}");
                    return false;
                }
            });
        }

        internal static bool IsNewerVersion(string newVersion, string currentVersion)
        {
            return VersionComparison.IsNewer(newVersion, currentVersion);
        }
        public virtual async Task<List<ModConfiguration>?> LoadConfigFromApiAsync(IDiagnosticsOutput? log = null)
        {
            try
            {
                // Użyj ConfigRepository do pobrania z API
                var configRepo = new ConfigRepository();

                return await configRepo.LoadConfigFromApiAsync(log);
            }
            catch (Exception ex)
            {
                log.TryWrite($"Error loading config from API: {ex.Message}");
                return null;
            }
        }

        public async Task<bool> RefreshConfigFromApiAsync()
        {
            var result = await ConfigManager.RefreshConfigFromApiAsync();
            if (result)
                InvalidateConfigCache();
            return result;
        }


    }
}
