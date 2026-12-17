using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using SUSModder.Core.Utilities;
using SUSModder.Core.Services;
using SUSModder.Core.Services.Localization;
using SUSModder.Core.Repositories;
using System.Text.Json;
using System.Linq;
using Microsoft.Extensions.Configuration;

namespace SUSModder.Core.Configuration
{
    /// <summary>
    /// Archiwum konfiguracji zawierało wpis, który próbowałby zapisać poza dozwolony katalog
    /// lub przez dowiązanie. Osobny typ, aby UI odróżniło to od uszkodzonego/niekompletnego zip-a.
    /// </summary>
    public sealed class UnsafeConfigArchiveException : Exception
    {
        public UnsafeConfigArchiveException()
            : base("Configuration archive rejected: an entry path or link is unsafe.") { }
    }

    public static class ModConfigHandler
    {
        private static ConfigRepository? _configRepository;
        private static IUserInteraction? _userInteraction;

        public static void Initialize(ConfigRepository configRepository, IUserInteraction userInteraction)
        {
            _configRepository = configRepository ?? throw new ArgumentNullException(nameof(configRepository));
            _userInteraction = userInteraction ?? throw new ArgumentNullException(nameof(userInteraction));
        }

        public static void SaveLocalConfig(string? configName = null)
        {
            string sourceDir = AppPaths.AmongUsData();
            string configDir = Path.Combine(PathSettings.ModsInstallPath, "Konfiguracje");

            if (!Directory.Exists(configDir))
            {
                Directory.CreateDirectory(configDir);
            }

            var filesToZip = Directory.GetFiles(sourceDir, "*.txt");
            string miraPresetsPath = Path.Combine(sourceDir, "mira_presets");
            bool hasMiraPresets = Directory.Exists(miraPresetsPath) && Directory.GetFiles(miraPresetsPath, "*", SearchOption.AllDirectories).Length > 0;
            
            if (filesToZip.Length == 0 && !hasMiraPresets)
            {
                throw new FileNotFoundException("Brak plików konfiguracyjnych do zapisania. Nie znaleziono plików .txt ani folderu mira_presets z plikami.");
            }

            string zipFileName = string.IsNullOrWhiteSpace(configName)
                ? $"Konfiguracja z dnia - {DateTime.Now:yyyyMMddHHmmss}.zip"
                : $"{configName}.zip";
            string destinationPath = Path.Combine(configDir, zipFileName);

            using (var zipStream = new FileStream(destinationPath, FileMode.Create))
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create))
            {
                // Dodaj wszystkie pliki .txt
                foreach (var filePath in filesToZip)
                {
                    archive.CreateEntryFromFile(filePath, Path.GetFileName(filePath));
                }

                // Dodaj folder mira_presets jeśli istnieje i zawiera pliki
                if (hasMiraPresets)
                {
                    AddDirectoryToZip(archive, miraPresetsPath, "mira_presets");
                }
            }
        }

        public static void LoadLocalConfig(string? selectedFilePath = null)
        {
            string configDir = Path.Combine(PathSettings.ModsInstallPath, "Konfiguracje");
            if (!Directory.Exists(configDir))
            {
                throw new DirectoryNotFoundException("Nie znaleziono katalogu konfiguracji.");
            }

            string[] files = Directory.GetFiles(configDir, "*.zip");
            if (files.Length == 0)
            {
                throw new FileNotFoundException("Nie znaleziono zapisanych konfiguracji.");
            }

            // Jeśli nie podano ścieżki i jest tylko jeden plik, użyj go
            string? fileToLoad = selectedFilePath ?? (files.Length == 1 ? files[0] : null);

            if (string.IsNullOrWhiteSpace(fileToLoad))
            {
                throw new ArgumentException("Nie wybrano pliku do wczytania.");
            }

            LoadConfigFromFile(fileToLoad);
        }

        public static async Task<string> SaveServerConfigAsync()
        {
            if (_configRepository == null)
                throw new InvalidOperationException("Configuration has not been initialized. Call Initialize() method first.");
            if (_userInteraction == null)
                throw new InvalidOperationException("UserInteraction has not been initialized. Call Initialize() method first.");

            string sourceDir = AppPaths.AmongUsData();
            string tempDir = Path.Combine(Path.GetTempPath(), "AmongUsMods");

            return await SaveServerConfigAsync(
                sourceDir,
                tempDir,
                _configRepository,
                _userInteraction,
                handler => new HttpClient(handler),
                () => Path.Combine(UserSettingsService.GetAppDataFolder(), "error.log"),
                SecretProvider.GetDownloadToken);
        }

        // SUS-38: jedna produkcyjna ścieżka; atrapy podają własne katalogi, transport i log.
        internal static async Task<string> SaveServerConfigAsync(
            string sourceDir,
            string tempDir,
            ConfigRepository configRepository,
            IUserInteraction userInteraction,
            Func<HttpClientHandler, HttpClient> httpClientFactory,
            Func<string> errorLogPathProvider,
            Func<string> downloadTokenProvider)
        {
            if (!Directory.Exists(tempDir))
            {
                Directory.CreateDirectory(tempDir);
            }
            string hash = Guid.NewGuid().ToString("N");
            string hashFileName = $"{hash}.zip";
            string tempFilePath = Path.Combine(tempDir, hashFileName);

            try
            {
                var filesToZip = Directory.GetFiles(sourceDir, "*.txt");
                string miraPresetsPath = Path.Combine(sourceDir, "mira_presets");
                bool hasMiraPresets = Directory.Exists(miraPresetsPath) && Directory.GetFiles(miraPresetsPath, "*", SearchOption.AllDirectories).Length > 0;
                
                if (filesToZip.Length == 0 && !hasMiraPresets)
                {
                    throw new FileNotFoundException("Brak plików konfiguracyjnych do wysłania. Nie znaleziono plików .txt ani folderu mira_presets z plikami.");
                }

                using (var zipStream = new FileStream(tempFilePath, FileMode.Create))
                using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create))
                {
                    // Dodaj wszystkie pliki .txt
                    foreach (var filePath in filesToZip)
                    {
                        archive.CreateEntryFromFile(filePath, Path.GetFileName(filePath));
                    }

                    // Dodaj folder mira_presets jeśli istnieje i zawiera pliki
                    if (hasMiraPresets)
                    {
                        AddDirectoryToZip(archive, miraPresetsPath, "mira_presets");
                    }
                }

                // Pobierz konfigurację z ConfigRepository
                var appSettings = configRepository.LoadAppSettings();

                string? baseUrl = null;
                string? apiPort = null;
                string? uploadEndpoint = null;

                if (appSettings != null && appSettings.TryGetValue("Configuration", out var configObj))
                {
                    if (configObj is JsonElement configElement)
                    {
                        if (configElement.TryGetProperty("BaseUrl", out var baseUrlElement))
                            baseUrl = baseUrlElement.GetString();
                        if (configElement.TryGetProperty("ApiPort", out var apiPortElement))
                            apiPort = apiPortElement.GetString();
                        if (configElement.TryGetProperty("UploadEndpoint", out var uploadElement))
                            uploadEndpoint = uploadElement.GetString();
                    }
                }

                if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiPort) || string.IsNullOrWhiteSpace(uploadEndpoint))
                {
                    throw new InvalidOperationException("Konfiguracja serwera jest niepełna. Sprawdź BaseUrl, ApiPort i UploadEndpoint w appsettings.json.");
                }

                string serverUrl = $"{baseUrl.TrimEnd('/')}/{uploadEndpoint.TrimStart('/')}";

                SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[SaveServerConfig] Próba połączenia z: {serverUrl}");
                SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[SaveServerConfig] BaseUrl: {baseUrl}");
                SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[SaveServerConfig] ApiPort: {apiPort}");
                SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[SaveServerConfig] UploadEndpoint: {uploadEndpoint}");

                var handler = new HttpClientHandler();

                using var client = httpClientFactory(handler);
                client.Timeout = TimeSpan.FromSeconds(30);

                string downloadToken = downloadTokenProvider();
                client.DefaultRequestHeaders.Add("Authorization", downloadToken);

                // Dodaj User-Agent
                client.DefaultRequestHeaders.Add("User-Agent", "SUSModder/1.0");

                using var content = new MultipartFormDataContent();
                using var fs = File.OpenRead(tempFilePath);
                content.Add(new StreamContent(fs), "file", Path.GetFileName(tempFilePath));

                SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[SaveServerConfig] Wysyłanie pliku: {tempFilePath}");
                SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[SaveServerConfig] Rozmiar pliku: {new FileInfo(tempFilePath).Length} bytes");
                SUSModder.Core.Diagnostics.AppDiagnostics.Write("[SaveServerConfig] Authorization header configured.");

                try
                {
                    SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[SaveServerConfig] Rozpoczynam POST request...");
                    var response = await client.PostAsync(serverUrl, content);

                    SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[SaveServerConfig] Otrzymano odpowiedź: {response.StatusCode}");

                    if (response.IsSuccessStatusCode)
                    {
                        AddConfigToJSON(hash);
                        SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[SaveServerConfig] Sukces! Hash: {hash}");
                        return hash;
                    }
                    else
                    {
                        var responseContent = await response.Content.ReadAsStringAsync();
                        SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[SaveServerConfig] Błąd serwera - Response content: {responseContent}");
                        throw new HttpRequestException($"Błąd serwera: {response.StatusCode}. Szczegóły: {responseContent}");
                    }
                }
                catch (HttpRequestException ex)
                {
                    string errorMessage = $"Błąd HTTP podczas zapisywania konfiguracji: {ex.Message}";
                    TryLogErrorToFile(errorMessage, errorLogPathProvider);
                    SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[SaveServerConfig] HttpRequestException: {ex}");
                    throw new HttpRequestException(errorMessage, ex);
                }
                catch (TaskCanceledException ex)
                {
                    string errorMessage = $"Przekroczono limit czasu podczas zapisywania konfiguracji: {ex.Message}";
                    TryLogErrorToFile(errorMessage, errorLogPathProvider);
                    SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[SaveServerConfig] TaskCanceledException: {ex}");
                    throw new TimeoutException(errorMessage, ex);
                }
                catch (Exception ex)
                {
                    string errorMessage = $"Nieoczekiwany błąd podczas zapisywania konfiguracji: {ex.Message}";
                    TryLogErrorToFile(errorMessage, errorLogPathProvider);
                    SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[SaveServerConfig] Exception: {ex}");
                    throw;
                }
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    try
                    {
                        Directory.Delete(tempDir, true);
                    }
                    catch (Exception ex)
                    {
                        SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[SaveServerConfig] Nie udało się usunąć temp dir: {ex.Message}");
                    }
                }
            }
        }



        public static async Task LoadServerConfigAsync(string hash)
        {
            if (!IsValidConfigHash(hash))
                throw new ArgumentException("Nieprawidłowy kod konfiguracji.", nameof(hash));

            if (_configRepository == null)
                throw new InvalidOperationException("ConfigRepository has not been initialized. Call Initialize() method first.");

            await LoadServerConfigAsync(
                hash,
                Path.GetTempPath(),
                _configRepository,
                handler => new HttpClient(handler),
                () => Path.Combine(UserSettingsService.GetAppDataFolder(), "error.log"),
                SecretProvider.GetDownloadToken);
        }

        // Jak wyżej: produkcja używa %TEMP%, atrapy — własnego katalogu pobierania.
        internal static async Task LoadServerConfigAsync(
            string hash,
            string tempDir,
            ConfigRepository configRepository,
            Func<HttpClientHandler, HttpClient> httpClientFactory,
            Func<string> errorLogPathProvider,
            Func<string> downloadTokenProvider)
        {
            // Pobierz konfigurację z ConfigRepository
            var appSettings = configRepository.LoadAppSettings();

            string? baseUrl = null;
            string? apiPort = null;
            string? downloadEndpoint = null;

            if (appSettings != null && appSettings.TryGetValue("Configuration", out var configObj))
            {
                if (configObj is JsonElement configElement)
                {
                    if (configElement.TryGetProperty("BaseUrl", out var baseUrlElement))
                        baseUrl = baseUrlElement.GetString();
                    if (configElement.TryGetProperty("ApiPort", out var apiPortElement))
                        apiPort = apiPortElement.GetString();
                    if (configElement.TryGetProperty("DownloadEndpoint", out var downloadElement))
                        downloadEndpoint = downloadElement.GetString();
                }
            }

            if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(apiPort) || string.IsNullOrWhiteSpace(downloadEndpoint))
            {
                throw new InvalidOperationException("Konfiguracja serwera jest niepełna. Sprawdź BaseUrl, ApiPort i DownloadEndpoint w appsettings.json.");
            }

            string serverUrl = $"{baseUrl.TrimEnd('/')}/{downloadEndpoint.TrimStart('/')}/{hash}.zip";
            string? tempFilePath = null;

            SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[LoadServerConfig] Próba pobrania z: {serverUrl}");
            SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[LoadServerConfig] Hash: {hash}");
            SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[LoadServerConfig] Temp file: {tempFilePath}");

            // Sprawdź czy URL używa HTTPS
            bool isHttps = serverUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
            SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[LoadServerConfig] Używa HTTPS: {isHttps}");

            var handler = new HttpClientHandler();

            if (isHttps)
            {
                // Konfiguracja SSL tylko dla HTTPS
                handler.SslProtocols = System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13;
                SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[SSL] Ustawiono protokoły: TLS 1.2 i TLS 1.3");
            }

            try
            {
                using var client = httpClientFactory(handler);
                client.Timeout = TimeSpan.FromSeconds(30);

                string downloadToken = downloadTokenProvider();
                client.DefaultRequestHeaders.Add("Authorization", downloadToken);
                client.DefaultRequestHeaders.Add("User-Agent", "SUSModder/1.0");

                SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[LoadServerConfig] Rozpoczynam GET request...");
                SUSModder.Core.Diagnostics.AppDiagnostics.Write("[LoadServerConfig] Authorization header configured.");

                var response = await client.GetAsync(serverUrl);

                SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[LoadServerConfig] Otrzymano odpowiedź: {response.StatusCode}");

                if (response.IsSuccessStatusCode)
                {
                    SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[LoadServerConfig] Pobieranie pliku...");
                    string candidate = Path.Combine(tempDir, Path.GetRandomFileName());
                    using (var fs = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        tempFilePath = candidate;
                        await response.Content.CopyToAsync(fs);
                    }

                    SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[LoadServerConfig] Plik pobrany, rozmiar: {new FileInfo(tempFilePath).Length} bytes");

                    // Wczytaj konfigurację z pobranego pliku
                    LoadConfigFromFile(tempFilePath);

                    SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[LoadServerConfig] Konfiguracja wczytana pomyślnie");
                }
                else
                {
                    var responseContent = await response.Content.ReadAsStringAsync();
                    SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[LoadServerConfig] Błąd serwera - Response content: {responseContent}");
                    throw new HttpRequestException($"Nie udało się pobrać konfiguracji z serwera. Kod statusu: {response.StatusCode}. Szczegóły: {responseContent}");
                }
            }
            catch (HttpRequestException ex)
            {
                string errorMessage = $"Błąd HTTP podczas pobierania konfiguracji: {ex.Message}";
                TryLogErrorToFile(errorMessage, errorLogPathProvider);
                SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[LoadServerConfig] HttpRequestException: {ex}");
                throw new HttpRequestException(errorMessage, ex);
            }
            catch (TaskCanceledException ex)
            {
                string errorMessage = $"Przekroczono limit czasu podczas pobierania konfiguracji: {ex.Message}";
                TryLogErrorToFile(errorMessage, errorLogPathProvider);
                SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[LoadServerConfig] TaskCanceledException: {ex}");
                throw new TimeoutException(errorMessage, ex);
            }
            catch (Exception ex)
            {
                string errorMessage = $"Nieoczekiwany błąd podczas pobierania konfiguracji: {ex.Message}";
                TryLogErrorToFile(errorMessage, errorLogPathProvider);
                SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[LoadServerConfig] Exception: {ex}");
                throw;
            }
            finally
            {
                // Usuń tymczasowy plik
                if (tempFilePath != null && File.Exists(tempFilePath))
                {
                    try
                    {
                        File.Delete(tempFilePath);
                        SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[LoadServerConfig] Usunięto tymczasowy plik: {tempFilePath}");
                    }
                    catch (Exception ex)
                    {
                        SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[LoadServerConfig] Nie udało się usunąć temp file: {ex.Message}");
                    }
                }
            }
        }


        private static void AddDirectoryToZip(ZipArchive archive, string directoryPath, string entryPrefix)
        {
            var directoryInfo = new DirectoryInfo(directoryPath);
            
            foreach (var file in directoryInfo.GetFiles("*", SearchOption.AllDirectories))
            {
                string relativePath = Path.GetRelativePath(directoryPath, file.FullName);
                string entryName = Path.Combine(entryPrefix, relativePath).Replace('\\', '/');
                archive.CreateEntryFromFile(file.FullName, entryName);
            }
        }

        internal static bool IsValidConfigHash(string? hash) =>
            hash != null && hash.Length == 32 && hash.All(c =>
                (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'));

        private static void LoadConfigFromFile(string filePath) =>
            ExtractConfig(filePath, AppPaths.AmongUsData());

        internal static void ExtractConfig(string filePath, string destinationDir)
        {
            string root = Path.GetFullPath(destinationDir);
            string boundary = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
            using var archive = ZipFile.OpenRead(filePath);
            var files = new List<(ZipArchiveEntry Entry, string Path)>();

            foreach (var entry in archive.Entries)
            {
                string name = entry.FullName.Replace('\\', '/');
                bool directory = name.EndsWith('/');
                string[] parts = name.TrimEnd('/').Split('/');
                if (parts.Any(p => p.Length == 0 || p == "." || p == ".." ||
                    p.EndsWith(' ') || p.EndsWith('.') || p.Any(c => c < 32 || "<>:\"|?*".Contains(c))))
                    throw new UnsafeConfigArchiveException();

                bool preset = parts[0] == "mira_presets" && parts.Length > 1;
                if (!preset && (directory || !parts[^1].EndsWith(".txt", StringComparison.Ordinal)))
                    continue;
                string relative = parts[^1].EndsWith(".txt", StringComparison.Ordinal)
                    ? parts[^1]
                    : string.Join(Path.DirectorySeparatorChar, parts);
                string target = Path.GetFullPath(Path.Combine(root, relative));
                if (!target.StartsWith(boundary, StringComparison.Ordinal))
                    throw new UnsafeConfigArchiveException();
                if (!directory)
                {
                    // Walidacja dowiązań PRZED jakimkolwiek zapisem: dzięki temu odrzucenie
                    // archiwum nigdy nie pozostawia częściowo nadpisanych plików.
                    EnsureNoLinks(target, root);
                    files.Add((entry, target));
                }
            }

            if (files.Count == 0)
                return;

            // Atomowość między plikami: najpierw całe archiwum do katalogu roboczego w tym samym katalogu (ta sama
            // partycja), dopiero po pełnym sukcesie podmiana celów. Uszkodzony wpis przerywa przed pierwszą podmianą.
            Directory.CreateDirectory(root);
            RemoveStaleStagingDirectories(root);
            string staging = Path.Combine(root, ".susmodder-extract-" + Path.GetRandomFileName());
            Directory.CreateDirectory(staging);
            try
            {
                var staged = new List<(string Temporary, string Target)>();
                for (int i = 0; i < files.Count; i++)
                {
                    string temporary = Path.Combine(staging, i.ToString());
                    using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var input = files[i].Entry.Open())
                        input.CopyTo(output);
                    staged.Add((temporary, files[i].Path));
                }

                // Podmiana wszystko albo nic: stary plik celu jest kopiowany do katalogu roboczego, a przy błędzie
                // (np. zablokowany drugi plik) już podmienione cele wracają do stanu sprzed importu.
                var replaced = new List<(string Target, string? Backup)>();
                try
                {
                    foreach (var (temporary, target) in staged)
                    {
                        EnsureNoLinks(target, root);
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        EnsureNoLinks(target, root);
                        string? backup = null;
                        if (File.Exists(target))
                        {
                            backup = Path.Combine(staging, "backup-" + replaced.Count);
                            File.Copy(target, backup);
                        }
                        File.Move(temporary, target, true);
                        replaced.Add((target, backup));
                    }
                }
                catch
                {
                    for (int i = replaced.Count - 1; i >= 0; i--)
                    {
                        try
                        {
                            if (replaced[i].Backup != null)
                                File.Move(replaced[i].Backup!, replaced[i].Target, true);
                            else
                                File.Delete(replaced[i].Target);
                        }
                        catch (Exception ex) { SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[ModConfigHandler] Nie przywrócono {replaced[i].Target}: {ex.Message}"); }
                    }
                    throw;
                }
            }
            finally
            {
                // Sprzątanie best-effort: błąd usuwania nie może przesłonić błędu ekstrakcji.
                try { Directory.Delete(staging, recursive: true); }
                catch (Exception ex) { SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[ModConfigHandler] Nie usunięto katalogu roboczego {staging}: {ex.Message}"); }
            }
        }

        // Katalog roboczy zostaje po ubiciu procesu w trakcie importu; stare (starsze niż doba) usuwamy przy kolejnym.
        private static void RemoveStaleStagingDirectories(string root)
        {
            try
            {
                foreach (var directory in Directory.EnumerateDirectories(root, ".susmodder-extract-*"))
                {
                    if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(directory) > TimeSpan.FromDays(1))
                        Directory.Delete(directory, recursive: true);
                }
            }
            catch (Exception ex) { SUSModder.Core.Diagnostics.AppDiagnostics.Write($"[ModConfigHandler] Nie usunięto starych katalogów roboczych: {ex.Message}"); }
        }

        // Sprawdza dowiązania/reparse points tylko w łańcuchu od `path` w górę do `root` (włącznie).
        // Powyżej `root` nie sprawdzamy: użytkownik mógł świadomie przenieść katalog gry/AppData
        // junctionem, a nie jest to wektor zip-slip (zapis i tak jest ograniczony do `root`).
        private static void EnsureNoLinks(string path, string root)
        {
            string rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            for (string? current = Path.GetFullPath(path); current != null; current = Path.GetDirectoryName(current))
            {
                try
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new UnsafeConfigArchiveException();
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }

                if (string.Equals(Path.TrimEndingDirectorySeparator(current), rootFull, StringComparison.OrdinalIgnoreCase))
                    break;
            }
        }

        // Logowanie jest best-effort: awaria ścieżki lub zapisu nie może zastąpić pierwotnego wyjątku.
        private static void TryLogErrorToFile(string message, Func<string> errorLogPathProvider)
        {
            try
            {
                LogErrorToFile(message, errorLogPathProvider());
            }
            catch
            {
            }
        }

        private static void LogErrorToFile(string message, string logFilePath)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(logFilePath)!);
            using (var writer = new StreamWriter(logFilePath, append: true))
            {
                writer.WriteLine($"{DateTime.Now}: {message}");
            }
        }

        public static void ShowHashDialog(string hash)
        {
            _userInteraction?.ShowInfo(CoreText.GetFormatted("Tools.HashDisplay.YourCodeInfo", hash), CoreText.Get("Tools.HashDisplay.WindowTitle"));
        }

        private static void AddConfigToJSON(string hash)
        {
            // Deleguj do ConfigManager (SQLite lub JSON fallback)
            ConfigManager.AddTouConfig(hash);
        }


        public static void LoadLocalTxtConfig(string selectedFilePath)
        {
            if (string.IsNullOrWhiteSpace(selectedFilePath))
            {
                throw new ArgumentException("Nie wybrano pliku do wczytania.");
            }

            string targetDir = AppPaths.AmongUsData();
            string destinationFilePath = Path.Combine(targetDir, Path.GetFileName(selectedFilePath));
            File.Copy(selectedFilePath, destinationFilePath, overwrite: true);
        }

        public static string[] GetAvailableConfigFiles()
        {
            string configDir = Path.Combine(PathSettings.ModsInstallPath, "Konfiguracje");
            if (!Directory.Exists(configDir))
            {
                return Array.Empty<string>();
            }

            return Directory.GetFiles(configDir, "*.zip");
        }

        public static void ChangePresetNames()
        {
            // Ta metoda jest teraz obsługiwana przez UI w AdditionalActionsPanel
            // Logika została przeniesiona do ChangePresetNamesDialog
            SUSModder.Core.Diagnostics.AppDiagnostics.Write("[ModConfigHandler] ChangePresetNames wywołane - obsługa w UI");
        }
    }
}
