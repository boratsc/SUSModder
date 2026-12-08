using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading.Tasks;
using SUSModder.Core.Configuration;
using SUSModder.Core.Utilities;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using Microsoft.Extensions.Configuration;

namespace SUSModder.Core.GameIntegration
{
    public class ModManagerUserCallbacks
    {
        public Func<string, string, Task<bool>>? ConfirmAsync { get; set; }
        public Func<string, string, Task>? ShowErrorAsync { get; set; }
        public Func<string, string, Task>? ShowInfoAsync { get; set; }
        public Func<SteamQrDownloadContext, Task<bool>>? RunSteamQrDownloadAsync { get; set; }
    }

    public class ModManager
    {
        private readonly SteamVanillaProvider _steamVanillaProvider;
        private IDiagnosticsOutput? log;

        /// <summary>
        /// Katalog zwalidowany, zbackupowany i opróżniony przez <see cref="ModInstallTransaction"/>.
        /// Gdy ustawiony, instalator wolno czyścić wyłącznie ten katalog — inna liczona ścieżka to odmowa
        /// (<c>mod_target_mismatch</c>) przed jakimkolwiek usunięciem. Domyślnie null = zachowanie bez
        /// wiązania (instalacja pierwsza, modpack, ścieżka wywołania bez transakcji).
        /// </summary>
        public string? PreparedInstallTarget { get; set; }

        public ModManager(IConfiguration configuration)
        {
            _steamVanillaProvider = new SteamVanillaProvider(configuration);
        }

        public static string ResolveDefaultInstallDirectory(string modName)
        {
            var validation = ModsInstallPathGuard.Validate(PathSettings.ModsInstallPath);
            if (!validation.IsValid)
                throw new InvalidOperationException(validation.Message);

            return Path.Combine(validation.Message, modName);
        }

        public async Task<ModInstallResult> ModifyAsync(
            ModConfiguration modConfig,
            List<ModConfiguration> modConfigs,
            IProgressReporter progress,
            IDiagnosticsOutput log,
            ModManagerUserCallbacks userCallbacks,
            string mode,
            Action<string>? onSpeedUpdate = null,
            CancellationToken ct = default)
        {
            this.log = log;

            if (modConfig.ModType != "full")
                return ModInstallResult.Succeeded();

            if (mode == "steam")
            {
                return await InstallSteamAsync(
                    modConfig,
                    modConfigs,
                    progress,
                    log,
                    userCallbacks,
                    onSpeedUpdate,
                    targetInstallPath: null,
                    updateCatalogInstallPath: true,
                    allowReplaceExistingTarget: true,
                    ct: ct);
            }

            const string epicMessage = "Instalacja modów Epic obsługiwana jest przez EpicVersionManager.";
            if (userCallbacks.ShowInfoAsync != null)
                await userCallbacks.ShowInfoAsync(epicMessage, "Informacja");

            return ModInstallResult.Failed(epicMessage);
        }

        /// <summary>
        /// Instaluje moda FULL do konkretnego folderu bez aktualizowania katalogowego InstallPath.
        /// Używane przez lokalne instancje modpacków, gdzie jedna pozycja katalogowa może mieć wiele instalacji.
        /// </summary>
        public Task<ModInstallResult> InstallFullModToPathAsync(
            ModConfiguration modConfig,
            string targetInstallPath,
            IProgressReporter progress,
            IDiagnosticsOutput log,
            ModManagerUserCallbacks userCallbacks,
            string mode,
            Action<string>? onSpeedUpdate = null,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(targetInstallPath))
                throw new ArgumentException("Target install path cannot be empty.", nameof(targetInstallPath));

            this.log = log;

            if (modConfig.ModType != "full")
                throw new InvalidOperationException("Only full mods can be installed as local instances.");

            if (mode == "steam")
            {
                return InstallSteamAsync(
                    modConfig,
                    new List<ModConfiguration> { modConfig },
                    progress,
                    log,
                    userCallbacks,
                    onSpeedUpdate,
                    targetInstallPath,
                    updateCatalogInstallPath: false,
                    allowReplaceExistingTarget: false,
                    ct: ct);
            }

            throw new NotSupportedException("Local instance installation currently supports Steam full mods only.");
        }

        private async Task<ModInstallResult> InstallSteamAsync(
            ModConfiguration modConfig,
            List<ModConfiguration> modConfigs,
            IProgressReporter progress,
            IDiagnosticsOutput log,
            ModManagerUserCallbacks userCallbacks,
            Action<string>? onSpeedUpdate = null,
            string? targetInstallPath = null,
            bool updateCatalogInstallPath = true,
            bool allowReplaceExistingTarget = true,
            CancellationToken ct = default)
        {
            var modsPathValidation = ModsInstallPathGuard.Validate(PathSettings.ModsInstallPath);
            if (!modsPathValidation.IsValid)
            {
                log.Write($"[ModsInstallPath] Odrzucono katalog instalacji modów: {modsPathValidation.Message}");
                return ModInstallResult.Failed(modsPathValidation.Message);
            }

            string modsInstallPath = modsPathValidation.Message;
            Directory.CreateDirectory(modsInstallPath);

            string uniqueTempId = Guid.NewGuid().ToString("N");
            string tempDir = Path.Combine(modsInstallPath, "temp", uniqueTempId);
            string modFolderPath = string.IsNullOrWhiteSpace(targetInstallPath)
                ? ResolveDefaultInstallDirectory(modConfig.ModName)
                : targetInstallPath;
            string modFile = Path.Combine(tempDir, "mod.zip");

            // Pobierz moda
            progress.Report(30, "Pobieranie moda...");
            Directory.CreateDirectory(tempDir);

            try
            {
            var downloadResolution = await ModDownloadUrlBuilder.ResolveWithHashAsync(modConfig, "steam");
            log.Write($"[CDN] URL pobierania moda (Steam): {downloadResolution.Url}");

            bool retryMod;
            do
            {
                retryMod = false;
                progress.Report(30, "Pobieranie moda...");

                bool modDownloaded = await DownloadFileWithMemoryManagementAsync(
                    downloadResolution,
                    modFile,
                    progress,
                    $"mod {modConfig.ModName}",
                    onSpeedUpdate,
                    downloadResolution.ExpectedSha256);

                if (!modDownloaded)
                {
                    if (userCallbacks.ConfirmAsync == null)
                        throw new InvalidOperationException("Brak obsługi potwierdzenia (ConfirmAsync) w ModManagerUserCallbacks!");

                    bool retry = await userCallbacks.ConfirmAsync(
                        $"Błąd pobierania moda: {modConfig.ModName}\nCzy chcesz spróbować ponownie?",
                        "Błąd pobierania");

                    if (!retry)
                        return ModInstallResult.Failed("Przerwano instalację moda.");

                    retryMod = retry;
                }
            } while (retryMod);

            // Przygotuj katalog moda
            progress.Report(50, "Przygotowywanie katalogu...");

            // modFolderPath jest liczony z globalnego PathSettings.ModsInstallPath (albo z targetInstallPath
            // przekazanego przez wołającego) w chwili instalacji, a transakcja zwalidowała swój katalog
            // wcześniej — rozjazd oznaczałby skasowanie danych, których transakcja nie widziała.
            var targetAction = InstallTargetBinding.Decide(PreparedInstallTarget, modFolderPath);
            if (targetAction == InstallTargetBinding.TargetAction.Refuse)
            {
                // Szczegóły (obie ścieżki) idą tylko do loga; komunikat dla użytkownika mapuje UI z ErrorCode.
                // shortcut: w ścieżce aktualizacji sink loga to Debug.WriteLine, więc ten ślad nie jest trwały
                // (Epic pisze do epic.log.txt); podłączyć log plikowy UI, gdy taki powstanie.
                log.Write($"[{DownloadVerificationCodes.TargetMismatch}] Odrzucono instalację: katalog liczony przez instalator to '{modFolderPath}', " +
                          $"a transakcja przygotowała '{PreparedInstallTarget}' — nic nie usunięto.");
                return ModInstallResult.Failed(
                    "Katalog instalacji zmienił się w trakcie instalacji. Żaden katalog nie został usunięty.",
                    errorCode: DownloadVerificationCodes.TargetMismatch);
            }

            if (targetAction == InstallTargetBinding.TargetAction.Unbound && File.Exists(modFolderPath))
            {
                // Plik w miejscu celu: nie tworzymy katalogu na nim, tylko odmawiamy z kodem dla UI.
                log.Write($"[{DownloadVerificationCodes.TargetUndeclared}] Odmowa instalacji: w miejscu katalogu '{modFolderPath}' jest plik — nic nie usunięto.");
                return ModInstallResult.Failed(
                    "W miejscu folderu moda jest plik. Żaden katalog nie został usunięty.",
                    errorCode: DownloadVerificationCodes.TargetUndeclared);
            }
            if (Directory.Exists(modFolderPath))
            {
                if (!allowReplaceExistingTarget)
                {
                    if (Directory.EnumerateFileSystemEntries(modFolderPath).Any())
                    {
                        throw new IOException($"Target instance directory already exists and is not empty: {modFolderPath}");
                    }
                }
                else if (targetAction == InstallTargetBinding.TargetAction.Unbound)
                {
                    // Bez transakcji nie wolno zastąpić istniejących danych użytkownika.
                    // shortcut: kontrola-jest-przed-działaniem, więc podmiana katalogu między nimi omija straż; pełny staging z uchwytami poza zakresem.
                    bool empty;
                    try
                    {
                        empty = !Directory.EnumerateFileSystemEntries(modFolderPath).Any();
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    {
                        log.Write($"[{DownloadVerificationCodes.TargetUndeclared}] Odmowa instalacji w nieczytelnym katalogu '{modFolderPath}': {ex.Message} — nic nie usunięto.");
                        return ModInstallResult.Failed(
                            "Nie można sprawdzić folderu moda. Żaden katalog nie został usunięty.",
                            errorCode: DownloadVerificationCodes.TargetUndeclared);
                    }

                    if (!empty)
                    {
                        // Szczegóły (ścieżka) idą tylko do loga; komunikat dla użytkownika mapuje UI z ErrorCode.
                        log.Write($"[{DownloadVerificationCodes.TargetUndeclared}] Odmowa czyszczenia: w katalogu '{modFolderPath}' " +
                                  "są już pliki, a żadna transakcja nie przygotowała tego celu — nic nie usunięto.");
                        return ModInstallResult.Failed(
                            "W folderze, do którego chcieliśmy zainstalować moda, są już pliki. Żaden katalog nie został usunięty.",
                            errorCode: DownloadVerificationCodes.TargetUndeclared);
                    }

                }
            }
            Directory.CreateDirectory(modFolderPath);

            // Vanilla: domyślnie paczka 7z; DepotDownloader opcjonalnie (user_settings.prefer_depot_downloader)
            if (string.IsNullOrWhiteSpace(modConfig.AmongVersion))
            {
                log.Write("[Vanilla] AmongVersion jest puste — przerywam instalację.");
                return ModInstallResult.Failed(
                    "Brak wersji Among Us dla tego moda. Każdy full mod musi być sparowany z wersją gry.");
            }

            log.Write($"[Vanilla] Wersja Among Us: {modConfig.AmongVersion}");
            var vanillaResult = await _steamVanillaProvider.AcquireAsync(
                modConfig.AmongVersion,
                modFolderPath,
                progress,
                log,
                userCallbacks,
                ct);

            if (!vanillaResult.Success)
            {
                var vanillaError = vanillaResult.ErrorMessage ?? "Nie udało się pobrać gry vanilla.";
                log.Write($"[Vanilla] Nie udało się przygotować vanilli: {vanillaError}");
                return ModInstallResult.Failed(vanillaError);
            }

            log.Write($"[Vanilla] Źródło: {vanillaResult.Source}");

            // Rozpakuj moda do temp
            progress.Report(80, "Rozpakowywanie moda...");
            string tempExtractPath = Path.Combine(tempDir, "extractMod");

            try
            {
                await InstallPathWriteHelper.PrepareExtractionDirectoryAsync(tempExtractPath, log);
            }
            catch (Exception ex) when (InstallPathWriteHelper.IsAccessDeniedException(ex))
            {
                log.Write($"ERROR podczas przygotowania katalogu rozpakowania: {ex.Message}");
                return ModInstallResult.Failed(
                    InstallPathWriteHelper.FormatExtractionAccessDeniedMessage(tempExtractPath, modsInstallPath));
            }

            try
            {
                log.Write($"Rozpakowuję archiwum moda: {modFile} do {tempExtractPath}");

                var extractionProgress = new Progress<ExtractionProgress>(p =>
                {
                    int pct;
                    if (p.PercentComplete.HasValue)
                    {
                        pct = (int)p.PercentComplete.Value;
                    }
                    else if (p.TotalBytes > 0)
                    {
                        pct = (int)(p.BytesExtracted * 100 / p.TotalBytes);
                    }
                    else
                    {
                        progress.Report(85, $"Rozpakowywanie moda... ({FormatSize(p.BytesExtracted)})");
                        return;
                    }

                    int mappedProgress = 80 + (pct * 10 / 100); // 80-90% overall
                    progress.Report(mappedProgress,
                        $"Rozpakowywanie moda: {pct}% ({FormatSize(p.BytesExtracted)}/{FormatSize(p.TotalBytes)})");
                });

                var extractor = new SharpCompressExtractor();
                await extractor.ExtractAsync(modFile, tempExtractPath, progress: extractionProgress);

                log.Write("Pomyślnie rozpakowano archiwum moda");
            }
            catch (Exception ex)
            {
                log.Write($"ERROR podczas rozpakowywania moda: {ex.Message}");
                if (InstallPathWriteHelper.IsAccessDeniedException(ex))
                {
                    var blockedPath = InstallPathWriteHelper.TryGetBlockedPathFromException(ex);
                    return ModInstallResult.Failed(
                        InstallPathWriteHelper.FormatExtractionAccessDeniedMessage(blockedPath, modsInstallPath));
                }

                return ModInstallResult.Failed($"Błąd podczas rozpakowywania archiwum moda: {ex.Message}");
            }

            // Skopiuj pliki moda do katalogu moda
            progress.Report(90, "Kopiowanie plików moda...");
            string? sourcePath = ModOverlayLayout.ResolveSourcePath(tempExtractPath);

            if (string.IsNullOrEmpty(sourcePath))
            {
                log.Write("ERROR: Nie znaleziono plików do skopiowania");
                return ModInstallResult.Failed("Nie znaleziono plików do skopiowania.");
            }

            log.Write($"Kopiuję pliki z {sourcePath} do {modFolderPath}");
            CopyContent(sourcePath, modFolderPath);

            // Zapisz konfigurację i posprzątaj temp
            if (updateCatalogInstallPath)
            {
                var existingConfig = modConfigs.FirstOrDefault(c => c.Id == modConfig.Id);
                if (existingConfig != null)
                {
                    existingConfig.InstallPath = modFolderPath;
                    existingConfig.LastUpdated = DateTime.Now;
                    log.Write($"Zaktualizowano konfigurację dla istniejącego moda: {modConfig.ModName}");
                }
                else
                {
                    modConfig.InstallPath = modFolderPath;
                    modConfigs.Add(modConfig);
                    log.Write($"Dodano nową konfigurację dla moda: {modConfig.ModName}");
                }

                ConfigManager.SaveConfig(modConfigs);
            }

            // === NOWY KOD: Stwórz Installation Map ===
            try
            {
                var installationMap = new InstallationMap
                {
                    InstalledAt = DateTime.Now,
                    InstalledBy = $"SUSModder v{SUSModder.Core.Services.AppVersionInfo.GetAppVersion()}",
                    Platform = "steam",
                    FullMod = new FullModInstallation
                    {
                        ModId = modConfig.Id,
                        ModName = modConfig.ModName,
                        ModVersion = modConfig.ModVersion ?? "unknown",
                        AmongVersion = modConfig.AmongVersion ?? "unknown",
                        InstallPath = modFolderPath,
                        InstalledFrom = modConfig.GitHubRepoOrLink ?? "unknown",
                        LastUpdated = DateTime.Now
                    },
                    InstalledDlls = new List<DllModInstallation>()
                };

                await InstallationMapManager.SaveInstallationMapAsync(modFolderPath, installationMap);
                log.Write($"[InstallationMap] Zapisano mapę instalacji w: {modFolderPath}");
            }
            catch (Exception ex)
            {
                log.Write($"[WARNING] Nie udało się zapisać Installation Map: {ex.Message}");
                // Nie przerywamy instalacji jeśli zapis mapy się nie powiódł
            }
            // === KONIEC NOWEGO KODU ===

            ForceMemoryCleanup();

            progress.Report(100, "Zakończono instalację moda.");
            log.Write($"SUCCESS: Instalacja moda '{modConfig.ModName}' zakończona pomyślnie");

            GC.Collect();
            GC.WaitForPendingFinalizers();
            return ModInstallResult.Succeeded();
            }
            finally
            {
                ModsStorageCleanupService.TryDeleteInstallTempDirectory(tempDir, log.Write);
            }
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";
            if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
            if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):F1} MB";
            return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
        }

        private void CopyContent(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (var file in Directory.GetFiles(sourceDir))
            {
                string destinationFile = Path.Combine(destDir, Path.GetFileName(file));
                File.Copy(file, destinationFile, true);
            }
            foreach (var dir in Directory.GetDirectories(sourceDir))
            {
                string destinationDir = Path.Combine(destDir, Path.GetFileName(dir));
                DirectoryCopy(dir, destinationDir);
            }
        }

        private void DirectoryCopy(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (var file in Directory.GetFiles(sourceDir))
            {
                string destinationFile = Path.Combine(destDir, Path.GetFileName(file));
                File.Copy(file, destinationFile, true);
            }
            foreach (var dir in Directory.GetDirectories(sourceDir))
            {
                string destinationDir = Path.Combine(destDir, Path.GetFileName(dir));
                DirectoryCopy(dir, destinationDir);
            }
        }

        private async Task<bool> DownloadFileWithMemoryManagementAsync(
            ModDownloadResolution resolution,
            string filePath,
            IProgressReporter progress,
            string fileDescription,
            Action<string>? onSpeedUpdate = null,
            string? expectedSha256 = null)
        {
            // Jeden odczyt URL-a na całe pobieranie (nagłówek i żądanie korzystają z tej samej wartości).
            string url = resolution.Url;
            const int bufferSize = 8192; // 8KB buffer
            const long maxMemoryThreshold = 50 * 1024 * 1024; // 50MB threshold dla GC
            const long speedUpdateInterval = 512 * 1024; // Aktualizuj prędkość co ~512KB

            try
            {
                using var client = new HttpClient();
                client.Timeout = TimeSpan.FromMinutes(30); // Timeout dla dużych plików

                // Token tylko do originu skonfigurowanego backendu przez HTTPS.
                // HttpClient czyści Authorization przy automatycznym przekierowaniu.
                if (resolution.AllowsDownloadToken())
                {
                    string downloadToken = SecretProvider.GetDownloadToken();
                    client.DefaultRequestHeaders.Add("Authorization", downloadToken);
                }

                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                response.EnsureSuccessStatusCode();

                var headerSha256 = response.Headers.TryGetValues("X-SUSModder-SHA256", out var shaValues)
                    ? shaValues.FirstOrDefault()?.Trim().ToLowerInvariant()
                    : null;
                var expectedHash = !string.IsNullOrWhiteSpace(expectedSha256)
                    ? expectedSha256.Trim().ToLowerInvariant()
                    : headerSha256;

                var totalBytes = response.Content.Headers.ContentLength ?? 0;
                var downloadedBytes = 0L;
                var lastGcBytes = 0L;
                var lastSpeedBytes = 0L;
                var stopwatch = Stopwatch.StartNew();

                using (var contentStream = await response.Content.ReadAsStreamAsync())
                using (var fileStream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize))
                {
                    var buffer = new byte[bufferSize];
                    int bytesRead;

                    while ((bytesRead = await contentStream.ReadAsync(buffer, 0, buffer.Length)) > 0)
                    {
                        await fileStream.WriteAsync(buffer, 0, bytesRead);
                        downloadedBytes += bytesRead;

                        if (totalBytes > 0)
                        {
                            var percentage = (int)((downloadedBytes * 100) / totalBytes);
                            progress?.Report(percentage, $"Pobieranie {fileDescription}...");
                        }

                        if (onSpeedUpdate != null && downloadedBytes - lastSpeedBytes > speedUpdateInterval)
                        {
                            lastSpeedBytes = downloadedBytes;
                            var speed = CalculateDownloadSpeed(downloadedBytes, stopwatch);
                            if (speed != null)
                                onSpeedUpdate(speed);
                        }

                        if (downloadedBytes - lastGcBytes > maxMemoryThreshold)
                        {
                            lastGcBytes = downloadedBytes;
                            GC.Collect(0, GCCollectionMode.Optimized);
                            GC.WaitForPendingFinalizers();
                        }
                    }

                    await fileStream.FlushAsync();
                }

                if (onSpeedUpdate != null)
                {
                    var finalSpeed = CalculateDownloadSpeed(downloadedBytes, stopwatch);
                    if (finalSpeed != null)
                        onSpeedUpdate(finalSpeed);
                }

                stopwatch.Stop();

                if (!string.IsNullOrWhiteSpace(expectedHash))
                {
                    await using var verifyStream = File.OpenRead(filePath);
                    using var sha = SHA256.Create();
                    var hashBytes = await sha.ComputeHashAsync(verifyStream);
                    var actualHash = Convert.ToHexString(hashBytes).ToLowerInvariant();
                    if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                    {
                        log?.Write($"Błąd weryfikacji SHA256 {fileDescription}: oczekiwano {expectedHash}, otrzymano {actualHash}");
                        try { File.Delete(filePath); } catch { }
                        return false;
                    }

                    log?.Write($"SHA256 OK dla {fileDescription}");
                }

                log?.Write($"Pobrano {fileDescription}: {downloadedBytes:N0} bajtów do {filePath}");
                return true;
            }
            catch (Exception ex)
            {
                log?.Write($"Błąd pobierania {fileDescription}: {ex.Message}");

                // Usuń częściowo pobrany plik
                if (File.Exists(filePath))
                {
                    try { File.Delete(filePath); } catch { }
                }

                return false;
            }
            finally
            {
                // Wymuś czyszczenie pamięci po zakończeniu
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
        }

        private void ForceMemoryCleanup()
        {
            // Agresywne czyszczenie pamięci
            GC.Collect(2, GCCollectionMode.Forced);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced);

            // Dodatkowe czyszczenie dla .NET
            if (Environment.Version.Major >= 5)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
            }
        }


        /// <summary>
        /// Oblicza prędkość pobierania na podstawie pobranych bajtów i czasu.
        /// </summary>
        private static string? CalculateDownloadSpeed(long bytesReceived, Stopwatch stopwatch)
        {
            var elapsed = stopwatch.Elapsed;
            if (elapsed.TotalSeconds < 0.5)
                return null;

            double speed = bytesReceived / elapsed.TotalSeconds;

            if (speed > 1_000_000)
                return $"{speed / 1_000_000:F1} MB/s";
            if (speed > 1_000)
                return $"{speed / 1_000:F0} KB/s";
            return $"{speed:F0} B/s";
        }
    }
}
