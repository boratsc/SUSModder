using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Api;
using SUSModder.Core.Models;
using SUSModder.Core.Utilities;
using SUSModder.Core.Repositories;
using SUSModder.Core.Services;

namespace SUSModder.Core.Configuration
{
    public class ModConfiguration : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        private bool _isSelected;
        private bool _isInstalled;
        private string? _compatibilityEmoji;
        private string? _compatibilityDescription;
        private string? _compatibilityWarning;

        /// <summary>
        /// Odłączona kopia wpisu, używana do przywracania stanu po nieudanej operacji.
        /// MemberwiseClone zamiast round-tripu JSON, bo część pól ma [JsonIgnore].
        /// </summary>
        /// <remarks>shortcut: kopia płytka — gdyby doszła właściwość będąca mutowalną kolekcją,
        /// trzeba ją kopiować jawnie; przy obecnych polach (skalary i stringi) to bez znaczenia.</remarks>
        public ModConfiguration Copy() => (ModConfiguration)MemberwiseClone();

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected != value)
                {
                    _isSelected = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                }
            }
        }

        /// <summary>
        /// Pole dynamiczne wskazujące czy mod DLL jest zainstalowany w docelowym modzie FULL
        /// (nie serializowane do JSON)
        /// </summary>
        [JsonIgnore]
        public bool IsInstalled
        {
            get => _isInstalled;
            set
            {
                if (_isInstalled != value)
                {
                    _isInstalled = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsInstalled)));
                }
            }
        }

        /// <summary>
        /// Emoji kompatybilności (dla UI)
        /// </summary>
        [JsonIgnore]
        public string? CompatibilityEmoji
        {
            get => _compatibilityEmoji;
            set
            {
                if (_compatibilityEmoji != value)
                {
                    _compatibilityEmoji = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CompatibilityEmoji)));
                }
            }
        }

        /// <summary>
        /// Opis kompatybilności (dla UI)
        /// </summary>
        [JsonIgnore]
        public string? CompatibilityDescription
        {
            get => _compatibilityDescription;
            set
            {
                if (_compatibilityDescription != value)
                {
                    _compatibilityDescription = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CompatibilityDescription)));
                }
            }
        }

        /// <summary>
        /// Ostrzeżenie o kompatybilności (dla UI)
        /// </summary>
        [JsonIgnore]
        public string? CompatibilityWarning
        {
            get => _compatibilityWarning;
            set
            {
                if (_compatibilityWarning != value)
                {
                    _compatibilityWarning = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CompatibilityWarning)));
                }
            }
        }

        [JsonPropertyName("Id")]
        public int Id { get; set; }

        [JsonPropertyName("ModName")]
        public string ModName { get; set; } = string.Empty;

        [JsonPropertyName("Popularity30d")]
        public int Popularity30d { get; set; }

        [JsonPropertyName("PngFileName")]
        public string PngFileName { get; set; } = string.Empty;

        [JsonPropertyName("InstallPath")]
        public string? InstallPath { get; set; }

        [JsonPropertyName("GitHubRepoOrLink")]
        public string GitHubRepoOrLink { get; set; } = string.Empty;

        [JsonPropertyName("EpicGitHubRepoOrLink")]
        public string? EpicGitHubRepoOrLink { get; set; }

        [JsonPropertyName("ModType")]
        public string ModType { get; set; } = string.Empty;

        [JsonPropertyName("DllInstallPath")]
        public string? DllInstallPath { get; set; }

        [JsonPropertyName("ModVersion")]
        public string ModVersion { get; set; } = string.Empty;

        [JsonPropertyName("LastUpdated")]
        public DateTime? LastUpdated { get; set; }

        [JsonPropertyName("AmongVersion")]
        public string AmongVersion { get; set; } = string.Empty;

        [JsonPropertyName("Description")]
        public string Description { get; set; } = string.Empty;

        [JsonPropertyName("HasRoles")]
        public bool? HasRoles { get; set; }

        /// <summary>
        /// URL serwera modowanego regionu Among Us dla tego moda.
        /// Używane do live lookupu stanu lobby (np. "https://au-eu.duikbo.at").
        /// Opcjonalne — jeśli null, live lookup nie jest dostępny.
        /// Ustawiane przez API backendowy dla modów z DLL Bridge.
        /// </summary>
        [JsonPropertyName("LobbyRegionBaseUrl")]
        public string? LobbyRegionBaseUrl { get; set; } = null;

        /// <summary>
        /// Czy mod wspiera udostępnianie kodów lobby (lobby board).
        /// Ustawiane przez API backendowy. Panel lobby wyświetlany tylko dla modów
        /// z SupportsLobbySharing == true.
        /// </summary>
        [JsonPropertyName("SupportsLobbySharing")]
        public bool SupportsLobbySharing { get; set; } = false;

        // ── Wersje beta (3.1-11) — dane katalogu, nie stan instalacji ──

        /// <summary>
        /// True, gdy katalogowy <see cref="ModVersion"/> jest wydaniem beta.
        /// Stan zainstalowanego kanału żyje w Installation Map (FullMod.IsBeta).
        /// </summary>
        [JsonPropertyName("IsBeta")]
        public bool IsBeta { get; set; }

        /// <summary>Najnowsze stabilne wydanie z katalogu (null = brak danych/legacy).</summary>
        [JsonPropertyName("LatestStableVersion")]
        public string? LatestStableVersion { get; set; }

        /// <summary>Najnowsze wydanie beta z katalogu (null = brak bety lub tryb legacy).</summary>
        [JsonPropertyName("LatestBetaVersion")]
        public string? LatestBetaVersion { get; set; }

        /// <summary>
        /// Addytywna lista wydań katalogowych. Pusta lista = brak danych
        /// (tryb legacy lub serwer nie zwrócił pola) — nie oznacza braku wersji.
        /// </summary>
        [JsonPropertyName("AvailableReleases")]
        public List<ModRelease> AvailableReleases { get; set; } = new();

        // ── VirusTotal cache (DB-only, nie z API) ──

        /// <summary>
        /// Status skanu VT: clean / suspicious / malicious / pending / unknown / null.
        /// </summary>
        [JsonIgnore]
        public string? VtScanStatus { get; set; }

        /// <summary>
        /// Link do pełnego raportu na virustotal.com.
        /// </summary>
        [JsonIgnore]
        public string? VtPermalink { get; set; }

        /// <summary>
        /// Kiedy ostatnio sprawdzono raport (ISO 8601).
        /// </summary>
        [JsonIgnore]
        public string? VtLastCheckedAt { get; set; }

        /// <summary>
        /// Statystyki detekcji jako JSON string (malicious, suspicious, undetected, harmless).
        /// </summary>
        [JsonIgnore]
        public string? VtStats { get; set; }

        /// <summary>
        /// Status AI review.
        /// </summary>
        [JsonIgnore]
        public string? VtAiReviewStatus { get; set; }

        /// <summary>
        /// Podsumowanie AI review (tekst z backendu).
        /// </summary>
        [JsonIgnore]
        public string? VtAiReviewSummary { get; set; }

    }

    public static class ConfigManager
    {
        private static string AppDirectory => ApplicationPaths.GetApplicationDirectory();
        private static string ConfigFilePath => Path.Combine(AppDirectory, "config.json");
        private static string AppSettingsFilePath => ApplicationPaths.AppSettingsPath;

        // Repozytorium SQLite (ustawiane przez DI)
        private static Data.IModRepository? _modRepository;
        private static Data.ITouConfigRepository? _touConfigRepository;

        // Cache dla LoadConfigAsync — unika zbędnych requestów API przy częstych odświeżeniach UI.
        private static readonly MemoryCache _configCache = new(new MemoryCacheOptions());
        private const string ConfigCacheKey = "ModConfigList";
        private static readonly TimeSpan ConfigCacheTtl = TimeSpan.FromSeconds(30);

        /// <summary>
        /// Ustawia repozytorium SQLite. Wywoływane podczas inicjalizacji aplikacji (DI).
        /// Po ustawieniu, ConfigManager deleguje wszystkie operacje do SQLite.
        /// </summary>
        public static void SetRepository(Data.IModRepository repository)
        {
            _modRepository = repository ?? throw new ArgumentNullException(nameof(repository));
            System.Diagnostics.Debug.WriteLine("[ConfigManager] SQLite repository set.");
        }

        /// <summary>
        /// Sprawdza czy repozytorium SQLite jest dostępne.
        /// </summary>
        public static bool IsUsingSqlite => _modRepository != null;

        /// <summary>
        /// Ustawia repozytorium konfiguracji ToU.
        /// </summary>
        public static void SetTouConfigRepository(Data.ITouConfigRepository repository)
        {
            _touConfigRepository = repository ?? throw new ArgumentNullException(nameof(repository));
        }

        /// <summary>
        /// Dodaje konfigurację ToU (hash). Deleguje do SQLite lub JSON.
        /// </summary>
        public static void AddTouConfig(string hash)
        {
            if (_touConfigRepository != null)
            {
                _touConfigRepository.AddConfig(hash);
                return;
            }

            // Fallback JSON
            AddTouConfigToJson(hash);
        }

        /// <summary>
        /// Pobiera wszystkie zapisane konfiguracje ToU. Deleguje do SQLite lub JSON.
        /// </summary>
        public static System.Collections.Generic.List<Models.TouConfig> GetTouConfigs()
        {
            if (_touConfigRepository != null)
                return _touConfigRepository.GetAllConfigs();

            // Fallback JSON
            return GetTouConfigsFromJson();
        }

        public static List<ModConfiguration> LoadConfig()
        {
            // SQLite path
            if (_modRepository != null)
                return _modRepository.GetAllMods();
            var configRepo = new ConfigRepository();

            System.Diagnostics.Debug.WriteLine($"Looking for config in: {AppDirectory}");

            var localConfigs = configRepo.LoadConfig();
            System.Diagnostics.Debug.WriteLine($"Local configs count: {localConfigs.Count}");

            if (localConfigs.Count > 0)
            {
                var vanillaUpdated = EnsureVanillaConfigPresent(localConfigs);
                if (vanillaUpdated)
                {
                    configRepo.SaveConfig(localConfigs);
                    System.Diagnostics.Debug.WriteLine("[ConfigManager] Vanilla config restored/updated in local config.");
                }
                else
                {
                    PersistVanillaPathIfNeeded(localConfigs);
                }

                System.Diagnostics.Debug.WriteLine("Using local config");
                return localConfigs;
            }

            System.Diagnostics.Debug.WriteLine("Local config not found, fetching from API...");

            // Spróbuj wczytać config z poprzedniej wersji (Velopack)
            List<ModConfiguration>? previousConfigs = null;
            var previousConfigPath = PreviousVersionLocator.TryGetPreviousConfigPath();
            if (!string.IsNullOrWhiteSpace(previousConfigPath))
            {
                previousConfigs = LoadConfigFromFile(previousConfigPath);
                if (previousConfigs != null)
                {
                    System.Diagnostics.Debug.WriteLine($"[ConfigManager] Loaded previous config: {previousConfigPath} (count: {previousConfigs.Count})");
                }
            }

            try
            {
                // Użyj Task.Run aby uniknąć deadlocka z kontekstem synchronizacji
                var apiConfigs = Task.Run(async () => await FetchConfigFromApiAsync()).GetAwaiter().GetResult();
                System.Diagnostics.Debug.WriteLine($"API returned {apiConfigs.Count} configs");

                if (apiConfigs.Count > 0)
                {
                    if (previousConfigs != null && previousConfigs.Count > 0)
                    {
                        MergeInstallDataFromPrevious(apiConfigs, previousConfigs);
                        EnsureVanillaConfigPresent(apiConfigs, previousConfigs);
                    }

                    System.Diagnostics.Debug.WriteLine("Saving API config locally...");
                    configRepo.SaveConfig(apiConfigs);
                    System.Diagnostics.Debug.WriteLine("Config saved successfully");

                    PersistVanillaPathIfNeeded(apiConfigs);
                    return apiConfigs;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"API fetch failed: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"Stack trace: {ex.StackTrace}");
            }

            if (previousConfigs != null && previousConfigs.Count > 0)
            {
                EnsureVanillaConfigPresent(previousConfigs);
                configRepo.SaveConfig(previousConfigs);
                PersistVanillaPathIfNeeded(previousConfigs);
                return previousConfigs;
            }

            return new List<ModConfiguration>();
        }

        /// <summary>
        /// W pełni asynchroniczna wersja LoadConfig - unika blokującego .GetAwaiter().GetResult()
        /// na wywołaniu FetchConfigFromApiAsync() (które ma 15s timeout).
        /// Wynik jest cache'owany na 30s. Unieważniany przez SaveConfig().
        /// </summary>
        public static async Task<List<ModConfiguration>> LoadConfigAsync()
        {
            // SQLite path
            if (_modRepository != null)
                return _modRepository.GetAllMods();

            // Sprawdź cache
            if (_configCache.TryGetValue(ConfigCacheKey, out List<ModConfiguration>? cachedConfigs) && cachedConfigs != null)
            {
                System.Diagnostics.Debug.WriteLine("[Async] Returning cached config");
                return cachedConfigs;
            }

            var configRepo = new ConfigRepository();

            System.Diagnostics.Debug.WriteLine($"[Async] Looking for config in: {AppDirectory}");

            var localConfigs = configRepo.LoadConfig();
            System.Diagnostics.Debug.WriteLine($"[Async] Local configs count: {localConfigs.Count}");

            if (localConfigs.Count > 0)
            {
                var vanillaUpdated = EnsureVanillaConfigPresent(localConfigs);
                if (vanillaUpdated)
                {
                    configRepo.SaveConfig(localConfigs);
                    System.Diagnostics.Debug.WriteLine("[Async] Vanilla config restored/updated in local config.");
                }
                else
                {
                    PersistVanillaPathIfNeeded(localConfigs);
                }

                System.Diagnostics.Debug.WriteLine("[Async] Using local config");

                // Cache'uj wynik lokalny na 30s
                _configCache.Set(ConfigCacheKey, localConfigs, ConfigCacheTtl);
                return localConfigs;
            }

            System.Diagnostics.Debug.WriteLine("[Async] Local config not found, fetching from API...");

            // Spróbuj wczytać config z poprzedniej wersji (Velopack)
            List<ModConfiguration>? previousConfigs = null;
            var previousConfigPath = PreviousVersionLocator.TryGetPreviousConfigPath();
            if (!string.IsNullOrWhiteSpace(previousConfigPath))
            {
                previousConfigs = LoadConfigFromFile(previousConfigPath);
                if (previousConfigs != null)
                {
                    System.Diagnostics.Debug.WriteLine($"[ConfigManager] Loaded previous config: {previousConfigPath} (count: {previousConfigs.Count})");
                }
            }

            try
            {
                // W pełni asynchroniczne wywołanie - bez blokowania wątku
                var apiConfigs = await FetchConfigFromApiAsync();
                System.Diagnostics.Debug.WriteLine($"[Async] API returned {apiConfigs.Count} configs");

                if (apiConfigs.Count > 0)
                {
                    if (previousConfigs != null && previousConfigs.Count > 0)
                    {
                        MergeInstallDataFromPrevious(apiConfigs, previousConfigs);
                        EnsureVanillaConfigPresent(apiConfigs, previousConfigs);
                    }

                    System.Diagnostics.Debug.WriteLine("[Async] Saving API config locally...");
                    configRepo.SaveConfig(apiConfigs);
                    System.Diagnostics.Debug.WriteLine("[Async] Config saved successfully");

                    PersistVanillaPathIfNeeded(apiConfigs);
                    _configCache.Set(ConfigCacheKey, apiConfigs, ConfigCacheTtl);
                    return apiConfigs;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Async] API fetch failed: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"[Async] Stack trace: {ex.StackTrace}");
            }

            if (previousConfigs != null && previousConfigs.Count > 0)
            {
                EnsureVanillaConfigPresent(previousConfigs);
                configRepo.SaveConfig(previousConfigs);
                PersistVanillaPathIfNeeded(previousConfigs);
                _configCache.Set(ConfigCacheKey, previousConfigs, ConfigCacheTtl);
                return previousConfigs;
            }

            return new List<ModConfiguration>();
        }

        public static async Task<bool> RefreshConfigFromApiAsync()
        {
            // SQLite path
            if (_modRepository != null)
                return await _modRepository.RefreshFromApiAsync();

            try
            {
                var configRepo = new ConfigRepository();

                var localConfigs = configRepo.LoadConfig();
                var apiConfigs = await FetchConfigFromApiAsync();

                if (apiConfigs.Count == 0)
                    return false;

                if (localConfigs.Count > 0)
                {
                    MergeInstallDataFromPrevious(apiConfigs, localConfigs);
                    EnsureVanillaConfigPresent(apiConfigs, localConfigs);
                }
                else
                {
                    EnsureVanillaConfigPresent(apiConfigs);
                }

                if (AreConfigsEquivalent(localConfigs, apiConfigs))
                    return false;

                configRepo.SaveConfig(apiConfigs);
                PersistVanillaPathIfNeeded(apiConfigs);
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ConfigManager] RefreshConfigFromApiAsync failed: {ex.Message}");
                return false;
            }
        }

        private static async Task<List<ModConfiguration>> FetchConfigFromApiAsync()
        {
            try
            {
                var apiClient = SUSModderApiClientProvider.TryGetDefault();
                if (apiClient is null)
                {
                    System.Diagnostics.Debug.WriteLine("[ConfigManager] ISUSModderApiClient not initialized.");
                    return new List<ModConfiguration>();
                }

                var configs = await apiClient.GetCatalogAsModConfigurationsAsync();
                System.Diagnostics.Debug.WriteLine($"[ConfigManager] API v2 returned {configs.Count} configurations");
                return configs;
            }
            catch (TaskCanceledException ex)
            {
                System.Diagnostics.Debug.WriteLine($"API request timeout: {ex.Message}");
                return new List<ModConfiguration>();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error fetching config from API: {ex.Message}");
                return new List<ModConfiguration>();
            }
        }

        public static void SaveConfig(List<ModConfiguration> configs)
        {
            // SQLite path
            if (_modRepository != null)
            {
                _modRepository.SaveAllMods(configs);
                _configCache.Remove(ConfigCacheKey);
                return;
            }

            var dir = Path.GetDirectoryName(ConfigFilePath) ?? string.Empty;
            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var json = JsonSerializer.Serialize(configs, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(ConfigFilePath, json);

            // Unieważnij cache – następne LoadConfigAsync pobierze świeże dane
            _configCache.Remove(ConfigCacheKey);
        }

        /// <summary>
        /// Ręcznie unieważnia cache konfiguracji.
        /// </summary>
        public static void InvalidateConfigCache()
        {
            _configCache.Remove(ConfigCacheKey);
            _modRepository?.ClearCache();
        }

        private static List<ModConfiguration>? LoadConfigFromFile(string? filePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                    return null;

                var json = File.ReadAllText(filePath);
                return JsonSerializer.Deserialize<List<ModConfiguration>>(json) ?? new List<ModConfiguration>();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ConfigManager] Failed to load config from {filePath}: {ex.Message}");
                return null;
            }
        }

        private static bool IsVanillaConfig(ModConfiguration config)
        {
            if (config == null) return false;
            return config.ModName.Equals("AmongUs", StringComparison.OrdinalIgnoreCase) ||
                   config.ModType.Equals("Vanilla", StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryGetVanillaInstallPath(IEnumerable<ModConfiguration> configs, out string? installPath, out ModConfiguration? vanillaConfig)
        {
            vanillaConfig = configs.FirstOrDefault(IsVanillaConfig);
            if (vanillaConfig != null && !string.IsNullOrWhiteSpace(vanillaConfig.InstallPath))
            {
                installPath = vanillaConfig.InstallPath;
                return true;
            }

            installPath = null;
            return false;
        }

        private static bool EnsureVanillaConfigPresent(List<ModConfiguration> configs, List<ModConfiguration>? previousConfigs = null)
        {
            if (TryGetVanillaInstallPath(configs, out var existingPath, out var existingVanilla))
            {
                var metadataUpdated = existingVanilla != null && RefreshVanillaMetadata(existingVanilla, existingPath!);
                PersistVanillaPathIfNeeded(existingPath);
                return metadataUpdated;
            }

            // 1) Spróbuj z poprzedniego configu (Velopack)
            ModConfiguration? sourceVanilla = null;
            if (previousConfigs != null)
            {
                sourceVanilla = previousConfigs.FirstOrDefault(IsVanillaConfig);
            }
            else
            {
                var prevPath = PreviousVersionLocator.TryGetPreviousConfigPath();
                var prevConfigs = LoadConfigFromFile(prevPath);
                sourceVanilla = prevConfigs?.FirstOrDefault(IsVanillaConfig);
            }

            if (sourceVanilla != null && !string.IsNullOrWhiteSpace(sourceVanilla.InstallPath))
            {
                var normalized = NormalizeAmongUsPath(sourceVanilla.InstallPath);
                if (!string.IsNullOrWhiteSpace(normalized))
                {
                    sourceVanilla.InstallPath = normalized;
                    var updated = EnsureVanillaFromSource(configs, sourceVanilla);
                    System.Diagnostics.Debug.WriteLine($"[ConfigManager] Restored Vanilla path from previous config: {normalized}");
                    PersistVanillaPathIfNeeded(normalized);
                    return updated;
                }
            }

            // 2) Fallback do user-settings
            var userSettingsService = new UserSettingsService();
            var settings = userSettingsService.LoadUserSettings();
            var userPath = NormalizeAmongUsPath(settings.VanillaInstallPath);
            if (!string.IsNullOrWhiteSpace(userPath))
            {
                var vanillaFromUser = CreateVanillaConfig(userPath);
                var updated = EnsureVanillaFromSource(configs, vanillaFromUser);
                System.Diagnostics.Debug.WriteLine($"[ConfigManager] Restored Vanilla path from user-settings: {userPath}");
                return updated;
            }

            return false;
        }

        private static void PersistVanillaPathIfNeeded(List<ModConfiguration> configs)
        {
            if (TryGetVanillaInstallPath(configs, out var installPath, out _))
            {
                PersistVanillaPathIfNeeded(installPath);
            }
        }

        private static void PersistVanillaPathIfNeeded(string? installPath)
        {
            var normalized = NormalizeAmongUsPath(installPath);
            if (string.IsNullOrWhiteSpace(normalized))
                return;

            var userSettingsService = new UserSettingsService();
            userSettingsService.UpdateIfEmpty(
                settings => settings.VanillaInstallPath,
                (settings, value) => settings.VanillaInstallPath = value,
                normalized
            );
        }

        private static string? NormalizeAmongUsPath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            path = path.Trim();

            // Jeśli podano bezpośrednio plik EXE
            if (File.Exists(path))
            {
                var fileName = Path.GetFileName(path);
                if (string.Equals(fileName, "Among Us.exe", StringComparison.OrdinalIgnoreCase))
                    return Path.GetDirectoryName(path);

                return null;
            }

            var exePath = Path.Combine(path, "Among Us.exe");
            if (File.Exists(exePath))
                return path;

            // Epic Vanilla: ścieżka może być "wirtualna" (launch przez legendary),
            // więc nie wymagamy lokalnego Among Us.exe ani istnienia katalogu.
            try
            {
                var userSettingsService = new UserSettingsService();
                var mode = userSettingsService.LoadUserSettings().Mode;
                if (string.Equals(mode, "epic", StringComparison.OrdinalIgnoreCase))
                {
                    var normalizedSlashes = path.Replace('/', '\\');
                    if (normalizedSlashes.Contains("Among Us - Vanilla", StringComparison.OrdinalIgnoreCase) ||
                        normalizedSlashes.EndsWith("\\AmongUs", StringComparison.OrdinalIgnoreCase))
                    {
                        return path;
                    }
                }
            }
            catch
            {
                // Jeśli nie udało się odczytać user settings, zachowaj dotychczasowe zachowanie.
            }

            return null;
        }

        private static ModConfiguration CreateVanillaConfig(string installPath)
        {
            var platform = GetCurrentPlatformSafe();

            return new ModConfiguration
            {
                Id = 0,
                ModName = "AmongUs",
                PngFileName = "Vanilla.png",
                InstallPath = installPath,
                GitHubRepoOrLink = string.Empty,
                EpicGitHubRepoOrLink = string.Empty,
                ModType = "Vanilla",
                DllInstallPath = null,
                ModVersion = "Vanilla",
                LastUpdated = DateTime.Now,
                AmongVersion = GetGameVersionSafe(installPath),
                Description = $"Platform: {platform}"
            };
        }

        private static string GetGameVersionSafe(string installPath)
        {
            try
            {
                // 1) Preferuj runtime version z globalgamemanagers
                var fromData = TryGetVersionFromGlobalGameManagers(installPath);
                if (!string.IsNullOrWhiteSpace(fromData))
                    return fromData;

                // 2) Fallback: FileVersion z EXE
                var exePath = Path.Combine(installPath, "Among Us.exe");
                if (File.Exists(exePath))
                {
                    var versionInfo = FileVersionInfo.GetVersionInfo(exePath);
                    if (!string.IsNullOrWhiteSpace(versionInfo.FileVersion))
                        return versionInfo.FileVersion;
                }

                return "Nieznana";
            }
            catch
            {
                return "Nieznana";
            }
        }

        private static bool RefreshVanillaMetadata(ModConfiguration vanilla, string installPath)
        {
            bool changed = false;

            if (!string.Equals(vanilla.ModType, "Vanilla", StringComparison.OrdinalIgnoreCase))
            {
                vanilla.ModType = "Vanilla";
                changed = true;
            }

            if (!string.Equals(vanilla.ModVersion, "Vanilla", StringComparison.Ordinal))
            {
                vanilla.ModVersion = "Vanilla";
                changed = true;
            }

            var version = GetGameVersionSafe(installPath);
            if (!string.Equals(vanilla.AmongVersion, version, StringComparison.OrdinalIgnoreCase))
            {
                vanilla.AmongVersion = version;
                changed = true;
            }

            var platform = GetCurrentPlatformSafe();
            var expectedDescription = $"Platform: {platform}";
            if (!string.Equals(vanilla.Description, expectedDescription, StringComparison.OrdinalIgnoreCase))
            {
                vanilla.Description = expectedDescription;
                changed = true;
            }

            var expectedIcon = BundledModIconHelper.NormalizeVanillaIconReference(vanilla.PngFileName);
            if (!string.Equals(vanilla.PngFileName, expectedIcon, StringComparison.OrdinalIgnoreCase))
            {
                vanilla.PngFileName = expectedIcon;
                changed = true;
            }

            return changed;
        }

        private static string GetCurrentPlatformSafe()
        {
            try
            {
                var userSettingsService = new UserSettingsService();
                var mode = userSettingsService.LoadUserSettings().Mode;
                return string.IsNullOrWhiteSpace(mode) ? "unknown" : mode;
            }
            catch
            {
                return "unknown";
            }
        }

        private static string? TryGetVersionFromGlobalGameManagers(string installPath)
        {
            try
            {
                var managersPath = Path.Combine(installPath, "Among Us_Data", "globalgamemanagers");
                if (!File.Exists(managersPath))
                    return null;

                var bytes = File.ReadAllBytes(managersPath);
                var asciiChunk = new StringBuilder();
                var regex = new Regex(@"\b(\d{4}\.\d{1,2}\.\d{1,2}f?)\b", RegexOptions.Compiled);

                foreach (var b in bytes)
                {
                    if (b >= 32 && b <= 126)
                    {
                        asciiChunk.Append((char)b);
                        continue;
                    }

                    var version = ExtractVersionFromChunk(asciiChunk.ToString(), regex);
                    if (!string.IsNullOrWhiteSpace(version))
                        return NormalizeUnityStyleVersion(version);

                    asciiChunk.Clear();
                }

                var trailing = ExtractVersionFromChunk(asciiChunk.ToString(), regex);
                return string.IsNullOrWhiteSpace(trailing) ? null : NormalizeUnityStyleVersion(trailing);
            }
            catch
            {
                return null;
            }
        }

        private static string? ExtractVersionFromChunk(string chunk, Regex regex)
        {
            if (string.IsNullOrWhiteSpace(chunk) || chunk.Length < 4)
                return null;

            foreach (Match match in regex.Matches(chunk))
            {
                var version = match.Groups[1].Value;
                if (version.EndsWith("f", StringComparison.OrdinalIgnoreCase))
                    continue;

                return version;
            }

            return null;
        }

        private static string NormalizeUnityStyleVersion(string version)
        {
            return version == "2025.4.20" ? "2025.5.20" : version;
        }

        private static bool EnsureVanillaFromSource(List<ModConfiguration> configs, ModConfiguration source)
        {
            var existing = configs.FirstOrDefault(IsVanillaConfig);
            if (existing != null)
            {
                if (!string.IsNullOrWhiteSpace(existing.InstallPath))
                    return false;

                existing.InstallPath = source.InstallPath;
                if (string.IsNullOrWhiteSpace(existing.AmongVersion))
                    existing.AmongVersion = source.AmongVersion;
                if (string.IsNullOrWhiteSpace(existing.ModVersion))
                    existing.ModVersion = source.ModVersion;
                if (!existing.LastUpdated.HasValue)
                    existing.LastUpdated = source.LastUpdated;

                return true;
            }

            // Brak wpisu Vanilla - dodaj nowy
            configs.Add(new ModConfiguration
            {
                Id = source.Id,
                ModName = source.ModName,
                PngFileName = source.PngFileName,
                InstallPath = source.InstallPath,
                GitHubRepoOrLink = source.GitHubRepoOrLink,
                EpicGitHubRepoOrLink = source.EpicGitHubRepoOrLink,
                ModType = source.ModType,
                DllInstallPath = source.DllInstallPath,
                ModVersion = source.ModVersion,
                LastUpdated = source.LastUpdated,
                AmongVersion = source.AmongVersion,
                Description = source.Description,
                HasRoles = source.HasRoles
            });

            return true;
        }

        private static void MergeInstallDataFromPrevious(List<ModConfiguration> target, List<ModConfiguration> previous)
        {
            foreach (var targetMod in target)
            {
                var prev = previous.FirstOrDefault(p =>
                    p.ModName.Equals(targetMod.ModName, StringComparison.OrdinalIgnoreCase));

                if (prev == null)
                    continue;

                if (string.IsNullOrWhiteSpace(targetMod.InstallPath) && !string.IsNullOrWhiteSpace(prev.InstallPath))
                    targetMod.InstallPath = prev.InstallPath;

                if (targetMod.Popularity30d == 0 && prev.Popularity30d > 0)
                    targetMod.Popularity30d = prev.Popularity30d;

                if (string.IsNullOrWhiteSpace(targetMod.ModVersion) && !string.IsNullOrWhiteSpace(prev.ModVersion))
                    targetMod.ModVersion = prev.ModVersion;

                if (string.IsNullOrWhiteSpace(targetMod.AmongVersion) && !string.IsNullOrWhiteSpace(prev.AmongVersion))
                    targetMod.AmongVersion = prev.AmongVersion;

                if (!targetMod.LastUpdated.HasValue && prev.LastUpdated.HasValue)
                    targetMod.LastUpdated = prev.LastUpdated;

            }
        }

        private static bool AreConfigsEquivalent(List<ModConfiguration> left, List<ModConfiguration> right)
        {
            if (left.Count != right.Count)
                return false;

            var leftSignature = BuildConfigSignature(left);
            var rightSignature = BuildConfigSignature(right);

            return string.Equals(leftSignature, rightSignature, StringComparison.Ordinal);
        }

        private static string BuildConfigSignature(List<ModConfiguration> configs)
        {
            var normalized = configs
                .OrderBy(c => c.Id)
                .Select(c => new
                {
                    c.Id,
                    c.ModName,
                    c.PngFileName,
                    InstallPath = c.InstallPath ?? string.Empty,
                    c.GitHubRepoOrLink,
                    EpicGitHubRepoOrLink = c.EpicGitHubRepoOrLink ?? string.Empty,
                    c.ModType,
                    DllInstallPath = c.DllInstallPath ?? string.Empty,
                    c.ModVersion,
                    c.AmongVersion,
                    c.Description,
                    LastUpdated = c.LastUpdated?.ToString("O") ?? string.Empty,
                    HasRoles = c.HasRoles
                });

            return JsonSerializer.Serialize(normalized);
        }

        /// <summary>
        /// [DEPRECATED - SQLite Migration] Zapis do appsettings.json jest wyłączony.
        /// Ustawienia (Mode, Theme, Language, Telemetry) są teraz w user_settings (SQLite/JSON).
        /// Użyj UserSettingsService.UpdateUserSetting() zamiast tego.
        /// </summary>
        [Obsolete("Zapis do appsettings.json jest wyłączony. Użyj UserSettingsService.", false)]
        public static void SaveConfigurationSetting(string key, string value)
        {
            System.Diagnostics.Debug.WriteLine($"[ConfigManager] SaveConfigurationSetting('{key}') - IGNORED (appsettings.json is now read-only)");
        }
        /// <summary>
        /// [DEPRECATED - SQLite Migration] Motyw jest teraz w user_settings (kolumna theme).
        /// Użyj UserSettingsService: userSettings.Theme = "dark" / "light" / "pink".
        /// </summary>
        [Obsolete("Theme jest teraz w user_settings. Użyj UserSettingsService.", false)]
        public static void SaveThemeSetting(string theme)
        {
            System.Diagnostics.Debug.WriteLine($"[ConfigManager] SaveThemeSetting('{theme}') - IGNORED (theme is now in user_settings)");
        }

        /// <summary>
        /// [DEPRECATED - SQLite Migration] Motyw jest teraz w user_settings.
        /// Użyj UserSettingsService.LoadUserSettings().Theme.
        /// </summary>
        [Obsolete("Theme jest teraz w user_settings. Użyj UserSettingsService.", false)]
        public static string GetThemeSetting()
        {
            System.Diagnostics.Debug.WriteLine("[ConfigManager] GetThemeSetting() - IGNORED (theme is now in user_settings)");
            return "dark"; // domyślny
        }

        /// <summary>
        /// [DEPRECATED - SQLite Migration] Język jest teraz w user_settings (kolumna language).
        /// Użyj UserSettingsService: userSettings.Language = "pl" / "en".
        /// </summary>
        [Obsolete("Language jest teraz w user_settings. Użyj UserSettingsService.", false)]
        public static void SaveLanguageSetting(string language)
        {
            System.Diagnostics.Debug.WriteLine($"[ConfigManager] SaveLanguageSetting('{language}') - IGNORED (language is now in user_settings)");
        }

        /// <summary>
        /// [DEPRECATED - SQLite Migration] Język jest teraz w user_settings.
        /// Użyj UserSettingsService.LoadUserSettings().Language.
        /// </summary>
        [Obsolete("Language jest teraz w user_settings. Użyj UserSettingsService.", false)]
        public static string GetLanguageSetting()
        {
            System.Diagnostics.Debug.WriteLine("[ConfigManager] GetLanguageSetting() - IGNORED (language is now in user_settings)");
            return string.Empty;
        }

        /// <summary>
        /// [DEPRECATED - SQLite Migration] TelemetryEnabled jest teraz w user_settings.
        /// appsettings.json jest read-only.
        /// </summary>
        [Obsolete("TelemetryEnabled jest teraz w user_settings. Użyj UserSettingsService.", false)]
        public static void EnsureTelemetryEnabledExists()
        {
            System.Diagnostics.Debug.WriteLine("[ConfigManager] EnsureTelemetryEnabledExists() - IGNORED (telemetry_enabled is now in user_settings)");
        }

        #region TouConfig JSON Fallback (tymczasowe - do usunięcia po pełnej migracji)

        private static void AddTouConfigToJson(string hash)
        {
            try
            {
                string jsonFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SUSModder", "touConfigsBase.json");
                var newEntry = new { hash, date = DateTime.Now.ToString("yyyy-MM-dd, HH:mm") };

                List<dynamic> configList;
                if (File.Exists(jsonFile))
                {
                    var json = File.ReadAllText(jsonFile);
                    configList = Newtonsoft.Json.JsonConvert.DeserializeObject<List<dynamic>>(json) ?? new List<dynamic>();
                }
                else
                {
                    configList = new List<dynamic>();
                    Directory.CreateDirectory(Path.GetDirectoryName(jsonFile)!);
                }
                configList.Add(newEntry);
                File.WriteAllText(jsonFile, Newtonsoft.Json.JsonConvert.SerializeObject(configList, Newtonsoft.Json.Formatting.Indented));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ConfigManager] AddTouConfigToJson error: {ex.Message}");
            }
        }

        private static System.Collections.Generic.List<Models.TouConfig> GetTouConfigsFromJson()
        {
            try
            {
                string jsonFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SUSModder", "touConfigsBase.json");
                if (!File.Exists(jsonFile))
                    return new System.Collections.Generic.List<Models.TouConfig>();

                var json = File.ReadAllText(jsonFile);
                var configs = Newtonsoft.Json.JsonConvert.DeserializeObject<List<dynamic>>(json);
                if (configs == null)
                    return new System.Collections.Generic.List<Models.TouConfig>();

                var result = new System.Collections.Generic.List<Models.TouConfig>();
                foreach (var config in configs)
                {
                    result.Add(new Models.TouConfig
                    {
                        Hash = config.hash?.ToString() ?? string.Empty,
                        CreatedAt = config.date?.ToString() ?? string.Empty
                    });
                }

                // Sortuj od najnowszych
                result.Sort((a, b) => string.Compare(b.CreatedAt, a.CreatedAt, StringComparison.Ordinal));
                return result;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ConfigManager] GetTouConfigsFromJson error: {ex.Message}");
                return new System.Collections.Generic.List<Models.TouConfig>();
            }
        }

        #endregion

    }
}
