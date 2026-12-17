using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.GameIntegration
{
    /// <summary>
    /// Wspólne kroki trzech potoków instalacji pełnego moda (SUS-52): Steam (<see cref="ModManager"/>),
    /// Epic z listy modów (<see cref="EpicVersionManager.ModifyEpicAsync"/>) i Epic dla instancji
    /// (<see cref="EpicModInstaller"/>): weryfikacja SHA pobranego archiwum, rozpakowanie z wyborem
    /// katalogu nakładki (BepInEx) i zapis mapy instalacji v1. Pobieranie, przygotowanie celu i sposób
    /// zgłaszania błędów zostają w wywołujących, bo różnią się celowo (token, ponowienie, katalog roboczy).
    /// </summary>
    internal static class FullModArchive
    {
        internal enum ShaCheck { NotProvided, Malformed, Match, Mismatch }

        internal enum ExtractFailure { None, AccessDenied, Failed, NoFiles }

        /// <param name="SourcePath">Katalog, którego zawartość trafia obok pliku wykonywalnego gry.</param>
        /// <param name="Message">Komunikat dla użytkownika (AccessDenied) albo treść wyjątku (Failed).</param>
        internal sealed record ExtractResult(string? SourcePath, ExtractFailure Failure, string? Message);

        /// <summary>
        /// Porównanie bez rozróżniania wielkości liter i białych znaków na brzegach. Zniekształcony hash
        /// zwraca osobny wynik, bo potoki traktują go różnie (Steam i instancje: błąd, ModifyEpicAsync: brak).
        /// </summary>
        internal static async Task<(ShaCheck Result, string? ActualHash)> VerifySha256Async(
            string filePath, string? expectedSha256, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(expectedSha256))
                return (ShaCheck.NotProvided, null);
            if (!Sha256Verifier.IsWellFormedHash(expectedSha256))
                return (ShaCheck.Malformed, null);

            var actual = await Sha256Verifier.ComputeFileHexAsync(filePath, ct);
            return string.Equals(actual, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase)
                ? (ShaCheck.Match, actual)
                : (ShaCheck.Mismatch, actual);
        }

        /// <summary>
        /// Rozpakowuje archiwum do <c>&lt;tempDirectory&gt;/extractMod</c> i wskazuje katalog nakładki.
        /// <paramref name="strictLayout"/> wybiera regułę <see cref="ModOverlayLayout"/> (patrz jej uwagi).
        /// Błąd przygotowania katalogu inny niż brak dostępu i anulowanie lecą dalej jak dotąd.
        /// </summary>
        internal static async Task<ExtractResult> ExtractOverlayAsync(
            string archivePath,
            string tempDirectory,
            string modsInstallPath,
            bool strictLayout,
            IDiagnosticsOutput log,
            IProgress<ExtractionProgress>? progress = null,
            CancellationToken ct = default)
        {
            string extractPath = Path.Combine(tempDirectory, "extractMod");

            try
            {
                await InstallPathWriteHelper.PrepareExtractionDirectoryAsync(extractPath, log, ct);
            }
            catch (Exception ex) when (InstallPathWriteHelper.IsAccessDeniedException(ex))
            {
                log.Write($"ERROR podczas przygotowania katalogu rozpakowania: {ex.Message}");
                return new(null, ExtractFailure.AccessDenied,
                    InstallPathWriteHelper.FormatExtractionAccessDeniedMessage(extractPath, modsInstallPath));
            }

            try
            {
                log.Write($"Rozpakowuję archiwum moda: {archivePath} do {extractPath}");
                await new SharpCompressExtractor().ExtractAsync(archivePath, extractPath, progress: progress, ct: ct);
                log.Write("Pomyślnie rozpakowano archiwum moda");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                log.Write($"ERROR podczas rozpakowywania moda: {ex.Message}");
                if (InstallPathWriteHelper.IsAccessDeniedException(ex))
                {
                    return new(null, ExtractFailure.AccessDenied, InstallPathWriteHelper.FormatExtractionAccessDeniedMessage(
                        InstallPathWriteHelper.TryGetBlockedPathFromException(ex), modsInstallPath));
                }

                return new(null, ExtractFailure.Failed, ex.Message);
            }

            string? sourcePath = strictLayout
                ? ModOverlayLayout.ResolveSourcePathStrict(extractPath)
                : ModOverlayLayout.ResolveSourcePath(extractPath);
            if (string.IsNullOrEmpty(sourcePath))
            {
                log.Write("ERROR: Nie znaleziono plików do skopiowania");
                return new(null, ExtractFailure.NoFiles, null);
            }

            return new(sourcePath, ExtractFailure.None, null);
        }

        /// <summary>
        /// Mapa instalacji v1 po instalacji z listy modów (Steam i Epic). Błąd zapisu nie przerywa instalacji.
        /// Instancje zapisują własną mapę v2 (<c>ModInstanceInstaller.SaveInstallationMapV2Async</c>).
        /// </summary>
        internal static async Task SaveInstallationMapV1Async(
            ModConfiguration modConfig, string platform, string installPath, string installedFrom, Action<string> log)
        {
            try
            {
                var installationMap = new InstallationMap
                {
                    InstalledAt = DateTime.Now,
                    InstalledBy = $"SUSModder v{AppVersionInfo.GetAppVersion()}",
                    Platform = platform,
                    FullMod = new FullModInstallation
                    {
                        ModId = modConfig.Id,
                        ModName = modConfig.ModName,
                        ModVersion = modConfig.ModVersion ?? "unknown",
                        AmongVersion = modConfig.AmongVersion ?? "unknown",
                        InstallPath = installPath,
                        InstalledFrom = installedFrom,
                        LastUpdated = DateTime.Now
                    },
                    InstalledDlls = new List<DllModInstallation>()
                };

                await InstallationMapManager.SaveInstallationMapAsync(installPath, installationMap);
                log($"[InstallationMap] Zapisano mapę instalacji w: {installPath}");
            }
            catch (Exception ex)
            {
                log($"[WARNING] Nie udało się zapisać Installation Map: {ex.Message}");
            }
        }
    }
}
