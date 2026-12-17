using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Services
{
    /// <summary>
    /// Zarządza mapami instalacji modów (.susmodder-install.json)
    /// Zapewnia trwałość informacji o instalacjach niezależnie od config.json
    /// </summary>
    public static class InstallationMapManager
    {
        private const string MapFileName = ".susmodder-install.json";
        private static readonly ConcurrentDictionary<string, SemaphoreSlim> MapLocks = new(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        private static readonly AsyncLocal<bool> InMutation = new();

        public enum UpdateStatus { Updated, Unchanged, Missing }

        private static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path))
                throw new ArgumentNullException(nameof(path));
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }

        private static SemaphoreSlim GetMapLock(string path) => MapLocks.GetOrAdd(path, _ => new SemaphoreSlim(1, 1));

        private static void ThrowIfReentrant()
        {
            if (InMutation.Value)
                throw new InvalidOperationException("Installation map mutation callbacks must not re-enter map writes.");
        }

        internal static async Task<InstallationMap?> ReadStrictAsync(string path)
        {
            string json;
            try { json = await File.ReadAllTextAsync(Path.Combine(path, MapFileName)); }
            catch (FileNotFoundException) { return null; }
            return JsonSerializer.Deserialize<InstallationMap>(json, JsonPresets.CaseInsensitive)
                ?? throw new JsonException("Installation map must not be null.");
        }

        /// <summary>Updates an existing map under its process-local lock. The synchronous callback must not re-enter map writes.</summary>
        public static async Task<UpdateStatus> UpdateInstallationMapAsync(string modInstallPath, Func<InstallationMap, bool> mutation)
        {
            ThrowIfReentrant();
            ArgumentNullException.ThrowIfNull(mutation);
            var path = NormalizePath(modInstallPath);
            var gate = GetMapLock(path);
            await gate.WaitAsync();
            try
            {
                var map = await ReadStrictAsync(path);
                if (map == null) return UpdateStatus.Missing;
                bool changed;
                InMutation.Value = true;
                try { changed = mutation(map); }
                finally { InMutation.Value = false; }
                if (!changed) return UpdateStatus.Unchanged;
                await WriteCoreAsync(path, map, WriteJsonAsync);
                return UpdateStatus.Updated;
            }
            finally { gate.Release(); }
        }

        /// <summary>Creates a map only when no map exists; malformed maps and I/O errors are propagated.</summary>
        public static async Task<bool> CreateInstallationMapIfMissingAsync(string modInstallPath, InstallationMap map)
        {
            ThrowIfReentrant();
            ArgumentNullException.ThrowIfNull(map);
            var path = NormalizePath(modInstallPath);
            var gate = GetMapLock(path);
            await gate.WaitAsync();
            try
            {
                if (await ReadStrictAsync(path) != null) return false;
                await WriteCoreAsync(path, map, WriteJsonAsync);
                return true;
            }
            finally { gate.Release(); }
        }

        private static async Task WriteJsonAsync(Stream stream, string json)
        {
            using var writer = new StreamWriter(stream);
            await writer.WriteAsync(json);
        }

        /// <summary>
        /// Zapisz Installation Map w katalogu moda
        /// </summary>
        /// <param name="modInstallPath">Ścieżka do katalogu moda</param>
        /// <param name="map">Mapa instalacji do zapisania</param>
        public static Task SaveInstallationMapAsync(string modInstallPath, InstallationMap map) =>
            SaveInstallationMapAsync(modInstallPath, map, WriteJsonAsync);

        internal static async Task SaveInstallationMapAsync(
            string modInstallPath,
            InstallationMap map,
            Func<Stream, string, Task> writeAsync)
        {
            ThrowIfReentrant();
            var path = NormalizePath(modInstallPath);
            var gate = GetMapLock(path);
            await gate.WaitAsync();
            try { await WriteCoreAsync(path, map, writeAsync); }
            finally { gate.Release(); }
        }

        private static async Task WriteCoreAsync(string modInstallPath, InstallationMap map, Func<Stream, string, Task> writeAsync)
        {
            if (!Directory.Exists(modInstallPath))
                throw new DirectoryNotFoundException($"Katalog nie istnieje: {modInstallPath}");

            string mapFilePath = Path.Combine(modInstallPath, MapFileName);

            var options = new JsonSerializerOptions
            {
                WriteIndented = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase
            };

            var json = JsonSerializer.Serialize(map, options);
            var tempPath = Path.Combine(modInstallPath, $"{MapFileName}.{Guid.NewGuid():N}.tmp");
            bool created = false;
            try
            {
                using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    created = true;
                    await writeAsync(stream, json);
                }
                File.Move(tempPath, mapFilePath, overwrite: true);
            }
            catch
            {
                if (created)
                {
                    try { File.Delete(tempPath); } catch { /* Best effort; preserve the original exception. */ }
                }
                throw;
            }
        }

        /// <summary>
        /// Wczytaj Installation Map z katalogu moda
        /// </summary>
        /// <param name="modInstallPath">Ścieżka do katalogu moda</param>
        /// <returns>Mapa instalacji lub null jeśli nie istnieje</returns>
        public static async Task<InstallationMap?> LoadInstallationMapAsync(
            string? modInstallPath)
        {
            if (string.IsNullOrEmpty(modInstallPath))
                return null;

            if (!Directory.Exists(modInstallPath))
                return null;

            string mapFilePath = Path.Combine(modInstallPath, MapFileName);

            if (!File.Exists(mapFilePath))
                return null;

            try
            {
                var json = await File.ReadAllTextAsync(mapFilePath);

                var map = JsonSerializer.Deserialize<InstallationMap>(json, JsonPresets.CaseInsensitive);
                return map;
            }
            catch (Exception)
            {
                // Jeśli plik jest uszkodzony, zwróć null
                return null;
            }
        }

        /// <summary>
        /// Sprawdź czy Installation Map istnieje w katalogu
        /// </summary>
        /// <param name="modInstallPath">Ścieżka do katalogu moda</param>
        /// <returns>True jeśli mapa istnieje</returns>
        public static bool InstallationMapExists(string? modInstallPath)
        {
            if (string.IsNullOrEmpty(modInstallPath))
                return false;

            string mapFilePath = Path.Combine(modInstallPath, MapFileName);
            return File.Exists(mapFilePath);
        }

        /// <summary>
        /// Odkryj wszystkie zainstalowane mody skanując katalogi
        /// </summary>
        /// <param name="modsBasePath">Bazowa ścieżka do katalogu z modami</param>
        /// <param name="log">Logger</param>
        /// <returns>Lista odkrytych map instalacji</returns>
        public static async Task<List<InstallationMap>> DiscoverInstalledModsAsync(
            string modsBasePath,
            IDiagnosticsOutput log)
        {
            var discoveredMods = new List<InstallationMap>();

            if (!Directory.Exists(modsBasePath))
            {
                log.Write($"[InstallationMapManager] Katalog nie istnieje: {modsBasePath}");
                return discoveredMods;
            }

            log.Write($"[InstallationMapManager] Skanowanie katalogu: {modsBasePath}");

            try
            {
                // Przeszukaj wszystkie podkatalogi (STEAM: poziom 1)
                var directories = Directory.GetDirectories(modsBasePath);

                foreach (var dir in directories)
                {
                    // Kopie zapasowe i katalogi odzyskiwania po przerwanej transakcji zawierają
                    // pełną mapę instalacji, więc bez tego pominięcia byłyby liczone jako mody.
                    if (ModInstallTransaction.IsTransactionLeftover(dir))
                    {
                        log.Write($"[Pominięto] Pozostałość transakcji: {dir}");
                        continue;
                    }

                    // Sprawdź bezpośrednio w katalogu (STEAM)
                    var map = await LoadInstallationMapAsync(dir);

                    if (map != null)
                    {
                        log.Write($"[Odkryto] {map.FullMod.ModName} v{map.FullMod.ModVersion} w {dir}");
                        discoveredMods.Add(map);
                    }
                    else
                    {
                        // Sprawdź podkatalogi (EPIC: poziom 2, np. "ModName\AmongUs\")
                        try
                        {
                            var subDirectories = Directory.GetDirectories(dir);
                            foreach (var subDir in subDirectories)
                            {
                                if (ModInstallTransaction.IsTransactionLeftover(subDir))
                                    continue;

                                var subMap = await LoadInstallationMapAsync(subDir);
                                if (subMap != null)
                                {
                                    log.Write($"[Odkryto] {subMap.FullMod.ModName} v{subMap.FullMod.ModVersion} w {subDir}");
                                    discoveredMods.Add(subMap);
                                }
                            }
                        }
                        catch (Exception subEx)
                        {
                            log.Write($"[WARN] Błąd podczas skanowania podkatalogu {dir}: {subEx.Message}");
                        }
                    }
                }

                log.Write($"[InstallationMapManager] Znaleziono {discoveredMods.Count} modów z Installation Map");
            }
            catch (Exception ex)
            {
                log.Write($"[ERROR] Błąd podczas skanowania: {ex.Message}");
            }

            return discoveredMods;
        }

        /// <summary>
        /// Zaimportuj odkryte mody do config.json
        /// </summary>
        /// <param name="discoveredMaps">Lista odkrytych map instalacji</param>
        /// <param name="existingConfigs">Istniejące konfiguracje</param>
        /// <param name="log">Logger</param>
        /// <returns>Lista zaimportowanych/zaktualizowanych konfiguracji</returns>
        public static List<ModConfiguration> ImportDiscoveredMods(
            List<InstallationMap> discoveredMaps,
            List<ModConfiguration> existingConfigs,
            IDiagnosticsOutput log)
        {
            var imported = new List<ModConfiguration>();

            foreach (var map in discoveredMaps)
            {
                try
                {
                    if (!IsImportableFullModMap(map))
                    {
                        log.Write($"[Import] Pomijam niepełną mapę instalacji: {map.DisplayName ?? map.FullMod?.InstallPath ?? "unknown"}");
                        continue;
                    }

                    var fullMod = map.FullMod!;

                    // Sprawdź czy mod już istnieje w config
                    var existing = existingConfigs.FirstOrDefault(c => c.Id == fullMod.ModId);

                    if (existing != null)
                    {
                        if (!MatchesDiscoveredFullMod(existing, map))
                        {
                            log.Write($"[Import] Pomijam niespójną mapę instalacji dla ID {fullMod.ModId}: katalog='{existing.ModName}' ({existing.ModType}), mapa='{fullMod.ModName}'.");
                            continue;
                        }

                        // Aktualizuj InstallPath jeśli jest inny
                        if (existing.InstallPath != fullMod.InstallPath)
                        {
                            log.Write($"[Import] Aktualizuję InstallPath dla {existing.ModName}");
                            existing.InstallPath = fullMod.InstallPath;
                            existing.ModVersion = fullMod.ModVersion;
                            existing.AmongVersion = fullMod.AmongVersion;
                            existing.LastUpdated = fullMod.LastUpdated;
                            imported.Add(existing);
                        }
                    }
                    else
                    {
                        // Dodaj nowy mod do config
                        var newConfig = new ModConfiguration
                        {
                            Id = fullMod.ModId,
                            ModName = fullMod.ModName,
                            ModType = "full",
                            ModVersion = fullMod.ModVersion,
                            AmongVersion = fullMod.AmongVersion,
                            InstallPath = fullMod.InstallPath,
                            LastUpdated = fullMod.LastUpdated,
                            GitHubRepoOrLink = fullMod.InstalledFrom
                        };

                        log.Write($"[Import] Dodaję nowy mod: {newConfig.ModName}");
                        existingConfigs.Add(newConfig);
                        imported.Add(newConfig);
                    }
                }
                catch (Exception ex)
                {
                    log.Write($"[ERROR] Błąd importu moda {map.FullMod?.ModName ?? map.DisplayName ?? "unknown"}: {ex.Message}");
                }
            }

            return imported;
        }

        /// <summary>
        /// Wiersze do zapisu po imporcie map / walidacji: na aktualnych wierszach zmienia tylko stan
        /// instalacji i tylko tam, gdzie InstallPath nie zmienił się od odczytu na starcie migracji.
        /// </summary>
        public static List<ModConfiguration> MigratedInstallStateRows(
            List<ModConfiguration> rows,
            IReadOnlyList<ModConfiguration> changed,
            IReadOnlyDictionary<int, string?> installPathsBefore,
            bool clearInstall)
        {
            var result = new List<ModConfiguration>();
            foreach (var change in changed)
            {
                var row = rows.FirstOrDefault(r => r.Id == change.Id);
                if (row == null)
                {
                    // Nowy wpis z mapy (mod spoza katalogu); walidacja nie tworzy wierszy.
                    if (!clearInstall && change.Id > 0)
                        result.Add(change);
                    continue;
                }

                installPathsBefore.TryGetValue(change.Id, out var pathBefore);
                if (!string.Equals(row.InstallPath ?? "", pathBefore ?? "", StringComparison.Ordinal))
                    continue; // ktoś zmienił instalację w trakcie migracji - jego zapis wygrywa

                row.InstallPath = change.InstallPath;
                row.LastUpdated = change.LastUpdated;
                if (!clearInstall)
                {
                    row.ModVersion = change.ModVersion;
                    row.AmongVersion = change.AmongVersion;
                }
                result.Add(row);
            }
            return result;
        }

        private static bool IsImportableFullModMap(InstallationMap map)
        {
            return map.FullMod != null &&
                   map.FullMod.ModId > 0 &&
                   !string.IsNullOrWhiteSpace(map.FullMod.ModName) &&
                   !string.IsNullOrWhiteSpace(map.FullMod.InstallPath);
        }

        private static bool MatchesDiscoveredFullMod(ModConfiguration existing, InstallationMap map)
        {
            if (!string.Equals(existing.ModType, "full", StringComparison.OrdinalIgnoreCase))
                return false;

            return string.Equals(
                existing.ModName?.Trim(),
                map.FullMod.ModName?.Trim(),
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Migruj istniejące instalacje (stwórz Installation Map dla modów bez niego)
        /// </summary>
        /// <param name="modConfigs">Lista konfiguracji modów</param>
        /// <param name="platform">Platforma (steam/epic)</param>
        /// <param name="log">Logger</param>
        /// <returns>Liczba zmigrowanych modów</returns>
        public static async Task<int> MigrateExistingInstallationsAsync(
            List<ModConfiguration> modConfigs,
            string platform,
            IDiagnosticsOutput log)
        {
            log.Write("[InstallationMapManager] Rozpoczynam migrację istniejących instalacji...");

            int migrated = 0;

            foreach (var modConfig in modConfigs)
            {
                try
                {
                    // Tylko dla FULL modów z InstallPath
                    if (modConfig.ModType != "full" || string.IsNullOrEmpty(modConfig.InstallPath))
                        continue;

                    // Sprawdź czy katalog istnieje
                    if (!Directory.Exists(modConfig.InstallPath))
                        continue;

                    // Sprawdź czy Installation Map już istnieje
                    if (InstallationMapExists(modConfig.InstallPath))
                    {
                        log.Write($"[Migracja] {modConfig.ModName} - już ma Installation Map");
                        continue;
                    }

                    // Stwórz Installation Map
                    var installationMap = new InstallationMap
                    {
                        InstalledAt = modConfig.LastUpdated ?? DateTime.Now,
                        InstalledBy = "SUSModder (migrated)",
                        Platform = platform,
                        FullMod = new FullModInstallation
                        {
                            ModId = modConfig.Id,
                            ModName = modConfig.ModName,
                            ModVersion = modConfig.ModVersion ?? "unknown",
                            AmongVersion = modConfig.AmongVersion ?? "unknown",
                            InstallPath = modConfig.InstallPath,
                            InstalledFrom = modConfig.GitHubRepoOrLink ?? "unknown",
                            LastUpdated = modConfig.LastUpdated ?? DateTime.Now
                        },
                        InstalledDlls = new List<DllModInstallation>(),
                        Metadata = new InstallationMetadata
                        {
                            Notes = "Migrated from existing installation"
                        }
                    };

                    if (await CreateInstallationMapIfMissingAsync(modConfig.InstallPath, installationMap))
                    {
                        log.Write($"[Migracja] ✓ {modConfig.ModName}");
                        migrated++;
                    }
                    else
                    {
                        log.Write($"[Migracja] {modConfig.ModName} - już ma Installation Map");
                    }
                }
                catch (Exception ex)
                {
                    log.Write($"[Migracja] ✗ {modConfig.ModName}: {ex.Message}");
                }
            }

            log.Write($"[InstallationMapManager] Migracja zakończona: {migrated} modów");
            return migrated;
        }

        /// <summary>
        /// Waliduje i czyści config.json z modów które nie istnieją na dysku
        /// Jeśli mod ma InstallPath ale brak Installation Map lub katalogu - usuwa InstallPath
        /// </summary>
        /// <param name="modConfigs">Lista konfiguracji modów</param>
        /// <param name="log">Logger</param>
        /// <returns>Liczba wyczyszczonych modów</returns>
        public static int ValidateAndCleanInstalledMods(
            List<ModConfiguration> modConfigs,
            IDiagnosticsOutput log)
        {
            log.Write("[InstallationMapManager] Rozpoczynam walidację zainstalowanych modów...");

            int cleanedCount = 0;

            foreach (var modConfig in modConfigs)
            {
                try
                {
                    // Tylko dla modów FULL z InstallPath
                    if (modConfig.ModType != "full" || string.IsNullOrEmpty(modConfig.InstallPath))
                        continue;

                    // Sprawdź czy katalog istnieje
                    bool directoryExists = Directory.Exists(modConfig.InstallPath);

                    // Sprawdź czy Installation Map istnieje
                    bool mapExists = InstallationMapExists(modConfig.InstallPath);

                    // Sprawdź czy katalog ma pliki (jeśli istnieje)
                    bool hasFiles = false;
                    if (directoryExists)
                    {
                        hasFiles = Directory.GetFiles(modConfig.InstallPath, "*", SearchOption.AllDirectories).Length > 0;
                    }

                    // Jeśli brak Installation Map I (katalog nie istnieje LUB jest pusty)
                    if (!mapExists && (!directoryExists || !hasFiles))
                    {
                        log.Write($"[Walidacja] Mod '{modConfig.ModName}' (ID: {modConfig.Id}) - katalog nie istnieje lub jest pusty, brak Installation Map");
                        log.Write($"[Walidacja] Czyszczę InstallPath: {modConfig.InstallPath}");

                        modConfig.InstallPath = null;
                        modConfig.LastUpdated = null;
                        cleanedCount++;
                    }
                    else if (!mapExists && directoryExists && hasFiles)
                    {
                        // Katalog istnieje i ma pliki, ale brak Installation Map
                        // To może być stara instalacja - powinna być objęta migracją
                        log.Write($"[Walidacja] Mod '{modConfig.ModName}' - katalog istnieje ale brak Installation Map (zostanie objęty migracją)");
                    }
                }
                catch (Exception ex)
                {
                    log.Write($"[Walidacja] Błąd podczas walidacji moda {modConfig.ModName}: {ex.Message}");
                }
            }

            log.Write($"[InstallationMapManager] Walidacja zakończona: {cleanedCount} modów wyczyszczono");
            return cleanedCount;
        }

        // ─────────────────────────────────────────────
        // DLL Auto-Update helpers (v2.x)
        // ─────────────────────────────────────────────

        /// <summary>
        /// Stan auto-update dla danego moda DLL we wszystkich lokalizacjach.
        /// </summary>
        public enum DllAutoUpdateState
        {
            /// <summary>DLL nie jest nigdzie zainstalowany</summary>
            NotInstalled,
            /// <summary>Wszystkie lokalizacje mają auto-update OFF</summary>
            Disabled,
            /// <summary>Wszystkie lokalizacje mają auto-update ON</summary>
            Enabled,
            /// <summary>Różne lokalizacje mają różne ustawienie (mixed)</summary>
            Mixed
        }

        /// <summary>
        /// Odczytuje stan auto-update dla danego moda DLL (ID) we wszystkich lokalizacjach.
        /// Skanuje wszystkie znane mody FULL (przekazane przez installedFullMods) i sprawdza
        /// InstallationMap każdego z nich.
        /// </summary>
        /// <param name="dllModId">ID moda DLL</param>
        /// <param name="installedFullMods">Lista wszystkich zainstalowanych modów FULL</param>
        /// <returns>Stan auto-update (NotInstalled/Disabled/Enabled/Mixed)</returns>
        public static async Task<DllAutoUpdateState> GetDllAutoUpdateStateAsync(
            int dllModId,
            List<ModConfiguration> installedFullMods)
        {
            bool foundAny = false;
            bool? firstFlag = null;

            foreach (var fullMod in installedFullMods)
            {
                if (string.IsNullOrEmpty(fullMod.InstallPath))
                    continue;

                var map = await LoadInstallationMapAsync(fullMod.InstallPath);
                if (map?.InstalledDlls == null)
                    continue;

                var dllEntry = map.InstalledDlls.FirstOrDefault(d => d.ModId == dllModId);
                if (dllEntry == null)
                    continue;

                foundAny = true;
                if (firstFlag == null)
                {
                    firstFlag = dllEntry.AutoUpdateEnabled;
                }
                else if (firstFlag.Value != dllEntry.AutoUpdateEnabled)
                {
                    return DllAutoUpdateState.Mixed;
                }
            }

            if (!foundAny)
                return DllAutoUpdateState.NotInstalled;

            return firstFlag == true ? DllAutoUpdateState.Enabled : DllAutoUpdateState.Disabled;
        }

        /// <summary>
        /// Ustawia flagę auto-update dla danego moda DLL (ID) we wszystkich lokalizacjach
        /// (wszystkie mody FULL gdzie DLL jest zainstalowany).
        /// </summary>
        /// <param name="dllModId">ID moda DLL</param>
        /// <param name="installedFullMods">Lista wszystkich zainstalowanych modów FULL</param>
        /// <param name="enabled">Wartość flagi do ustawienia</param>
        /// <returns>Liczba zaktualizowanych lokalizacji</returns>
        public static async Task<int> SetDllAutoUpdateAsync(
            int dllModId,
            List<ModConfiguration> installedFullMods,
            bool enabled)
        {
            int updatedCount = 0;

            foreach (var fullMod in installedFullMods)
            {
                if (string.IsNullOrEmpty(fullMod.InstallPath))
                    continue;

                var status = await UpdateInstallationMapAsync(fullMod.InstallPath, map =>
                {
                    var dllEntry = map.InstalledDlls?.FirstOrDefault(d => d.ModId == dllModId);
                    if (dllEntry == null || dllEntry.AutoUpdateEnabled == enabled)
                        return false;
                    dllEntry.AutoUpdateEnabled = enabled;
                    return true;
                });
                if (status == UpdateStatus.Updated)
                    updatedCount++;
            }

            return updatedCount;
        }

    }
}
