using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Services;
using SUSModder.Core.Utilities;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Core.GameIntegration
{
    /// <summary>
    /// Pobiera i rozpakowuje gotowy wariant moda FULL dla Epic do wskazanego katalogu.
    /// Używany przez lokalne instancje modpacków; nie modyfikuje katalogowego mods.InstallPath.
    /// </summary>
    public sealed class EpicModInstaller
    {
        private readonly HttpClient _httpClient;

        public EpicModInstaller(HttpClient? httpClient = null)
        {
            _httpClient = httpClient ?? new HttpClient
            {
                Timeout = TimeSpan.FromMinutes(10)
            };
        }

        public async Task<ModInstallResult> InstallAsync(
            ModConfiguration modConfig,
            string targetInstallPath,
            IProgressReporter progress,
            IDiagnosticsOutput log,
            CancellationToken ct = default)
        {
            if (modConfig == null)
                throw new ArgumentNullException(nameof(modConfig));
            if (string.IsNullOrWhiteSpace(targetInstallPath))
                throw new ArgumentException("Target install path cannot be empty.", nameof(targetInstallPath));

            string? tempDirectory = null;

            try
            {
                progress.Report(5, CoreText.Get("GameLaunch.Epic.Progress.StartingModInstall"));

                var resolution = await ModDownloadUrlBuilder.ResolveWithHashAsync(modConfig, "epic", ct);
                if (string.IsNullOrWhiteSpace(resolution.Url))
                    return ModInstallResult.Failed("mod_pack_platform_variant_unavailable");

                log.Write($"[EpicModInstaller] URL: {resolution.Url}");

                var modsInstallPath = PathSettings.ModsInstallPath;
                Directory.CreateDirectory(modsInstallPath);

                var uniqueTempId = Guid.NewGuid().ToString("N");
                tempDirectory = Path.Combine(modsInstallPath, "temp", uniqueTempId);
                Directory.CreateDirectory(tempDirectory);

                var modFile = Path.Combine(tempDirectory, "mod.zip");

                progress.Report(10, CoreText.Get("GameLaunch.Epic.Progress.DownloadingMod"));
                var downloaded = await DownloadFileAsync(
                    resolution.Url,
                    modFile,
                    progress,
                    10,
                    50,
                    log,
                    ct);

                if (!downloaded)
                    return ModInstallResult.Failed("mod_pack_full_mod_download_failed");

                if (!File.Exists(modFile))
                    return ModInstallResult.Failed("mod_pack_full_mod_download_failed");

                if (!string.IsNullOrWhiteSpace(resolution.ExpectedSha256))
                    progress.Report(50, CoreText.Get("GameLaunch.Epic.Progress.VerifyingChecksum"));
                var (shaCheck, actualHash) = await FullModArchive.VerifySha256Async(modFile, resolution.ExpectedSha256, ct);
                if (shaCheck is FullModArchive.ShaCheck.Mismatch or FullModArchive.ShaCheck.Malformed)
                {
                    log.Write($"[EpicModInstaller] SHA256 mismatch: expected {resolution.ExpectedSha256}, got {actualHash ?? "(niepoprawny format oczekiwanego hasha)"}");
                    return ModInstallResult.Failed("mod_pack_full_mod_sha256_mismatch");
                }

                progress.Report(55, CoreText.Get("GameLaunch.Epic.Progress.Extracting"));
                // Dawne reguły tej ścieżki: układ wieloznaczny to błąd, nie pierwszy katalog.
                var extracted = await FullModArchive.ExtractOverlayAsync(
                    modFile, tempDirectory, modsInstallPath, strictLayout: true, log, progress: null, ct);
                switch (extracted.Failure)
                {
                    case FullModArchive.ExtractFailure.AccessDenied:
                        return ModInstallResult.Failed(extracted.Message!);
                    case FullModArchive.ExtractFailure.Failed:
                        return ModInstallResult.Failed("mod_pack_epic_install_failed");
                    case FullModArchive.ExtractFailure.NoFiles:
                        return ModInstallResult.Failed("mod_pack_full_mod_no_files");
                }

                var sourcePath = extracted.SourcePath!;

                progress.Report(80, CoreText.Get("GameLaunch.Epic.Progress.CopyingFiles"));
                var targetGamePath = ResolveTargetGamePath(targetInstallPath);
                Directory.CreateDirectory(targetGamePath);
                FileSystemUtilities.CopyDirectoryContents(sourcePath, targetGamePath);

                progress.Report(95, CoreText.Get("GameLaunch.Epic.Progress.Finalizing"));

                log.Write($"[EpicModInstaller] Zainstalowano moda do: {targetGamePath}");
                progress.Report(100, CoreText.Get("GameLaunch.Epic.Progress.Ready"));
                return ModInstallResult.Succeeded();
            }
            catch (HttpRequestException ex)
            {
                log.Write($"[EpicModInstaller] HTTP error: {ex.Message}");
                return ModInstallResult.Failed("mod_pack_full_mod_download_failed");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                log.Write($"[EpicModInstaller] Unexpected error: {ex.Message}");
                return ModInstallResult.Failed("mod_pack_epic_install_failed");
            }
            finally
            {
                if (!string.IsNullOrWhiteSpace(tempDirectory))
                {
                    ModsStorageCleanupService.TryDeleteInstallTempDirectory(tempDirectory, log.Write);
                }
            }
        }

        private async Task<bool> DownloadFileAsync(
            string url,
            string filePath,
            IProgressReporter progress,
            int progressMin,
            int progressMax,
            IDiagnosticsOutput log,
            CancellationToken ct)
        {
            try
            {
                // Instancje: bez tokenu pobierania i bez ponowienia; anulowanie przechodzi przez całe pobieranie.
                using var response = await FullModDownload.GetAsync(_httpClient, url, authorization: null, ct);
                if (response == null)
                {
                    log.Write($"[EpicModInstaller] 404 for {url}");
                    return false;
                }

                var totalBytes = response.Content.Headers.ContentLength ?? -1L;
                var canReportProgress = totalBytes > 0;

                await using var contentStream = await response.Content.ReadAsStreamAsync(ct);
                await FullModDownload.CopyToFileAsync(contentStream, filePath, TimeSpan.FromMilliseconds(500), totalBytesRead =>
                {
                    if (!canReportProgress)
                        return;
                    var rawPercent = (int)((totalBytesRead * 100L) / totalBytes);
                    var mapped = progressMin + (rawPercent * (progressMax - progressMin) / 100);
                    progress.Report(mapped, CoreText.GetFormatted("GameLaunch.Epic.Progress.DownloadSizes", totalBytesRead / (1024.0 * 1024.0), totalBytes / (1024.0 * 1024.0)));
                }, ct);

                return true;
            }
            catch (HttpRequestException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                log.Write($"[EpicModInstaller] Download error: {ex.Message}");
                return false;
            }
        }

        private static string ResolveTargetGamePath(string targetInstallPath)
        {
            var directoryName = Path.GetFileName(
                targetInstallPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

            if (string.Equals(directoryName, "AmongUs", StringComparison.OrdinalIgnoreCase))
                return targetInstallPath;

            return Path.Combine(targetInstallPath, "AmongUs");
        }

    }
}
