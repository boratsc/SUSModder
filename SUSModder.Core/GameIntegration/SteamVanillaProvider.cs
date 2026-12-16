using System.Diagnostics;
using System.Linq;
using System.Net.Http.Headers;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Api;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration.Steam;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Services.Localization;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.GameIntegration;

// Wejście pobrania vanilli (cache, wybór DepotDownloader/7z) i pomocnicy plików tymczasowych. Logika:
// Depot (Steam/DepotDownloader), Fallback7z (paczka i rozpakowanie), Download (pobranie i publikacja archiwum).
public sealed partial class SteamVanillaProvider
{
    private readonly IConfiguration _configuration;
    private readonly AmongUsManifestService _manifestService;
    private readonly VanillaCacheService _cacheService;
    private readonly DepotDownloaderRunner _depotDownloader;
    internal Func<string, string, string?, IProgress<ExtractionProgress>?, CancellationToken, Task>? ExtractForTests { get; set; }
    internal Func<string, string, bool, IDiagnosticsOutput, CancellationToken, Task>? RunDownloadForTests { get; set; }
    internal Action<string>? BeforeArchivePublishForTests { get; set; }
    /// <summary>Testowy szew: zastępuje odczyt zapisanej sesji Steam z konfiguracji użytkownika.</summary>
    internal Func<bool>? HasSavedCredentialsForTests { get; set; }
    /// <summary>
    /// Testowy szew pobrania: zapisuje własny plik tymczasowy i zwraca oczekiwany hash nagłówka
    /// (lub <c>null</c>). Produkcyjna ścieżka nie jest przez to zmieniona.
    /// </summary>
    internal Func<string, CancellationToken, Task<string?>>? DownloadArchiveForTests { get; set; }

    public SteamVanillaProvider(IConfiguration configuration)
    {
        _configuration = configuration;
        _manifestService = new AmongUsManifestService(configuration);
        _cacheService = new VanillaCacheService();
        _depotDownloader = new DepotDownloaderRunner();
    }

    public async Task<VanillaAcquireResult> AcquireAsync(
        string amongVersion,
        string targetDirectory,
        IProgressReporter progress,
        IDiagnosticsOutput log,
        ModManagerUserCallbacks userCallbacks,
        CancellationToken ct = default)
    {
        var normalizedVersion = AmongUsVersionHelper.NormalizeAmongVersion(amongVersion);
        if (string.IsNullOrWhiteSpace(normalizedVersion))
        {
            log.Write("[Vanilla] Brak AmongVersion — nie można pobrać vanilli.");
            return VanillaAcquireResult.Fail(
                CoreText.Get("ModOperations.Vanilla.Errors.MissingAmongVersion"));
        }

        var storageVersion = AmongUsVersionHelper.ToStorageVersion(normalizedVersion);
        var vanillaRoot = VanillaCacheService.GetVanillaRoot(PathSettings.ModsInstallPath);
        var extractedPath = VanillaCacheService.GetExtractedPath(vanillaRoot, storageVersion);

        Directory.CreateDirectory(vanillaRoot);
        Directory.CreateDirectory(Path.GetDirectoryName(extractedPath)!);

        var manifest = await _manifestService.GetManifestForVersionAsync(normalizedVersion, ct);
        var preferDepotDownloader = new UserSettingsService().LoadUserSettings().PreferDepotDownloader;

        if (_cacheService.IsValidExtractedCache(extractedPath, manifest?.ManifestId))
        {
            log.Write($"[Vanilla] Cache hit: {extractedPath}");
            progress.Report(55, CoreText.Get("ModOperations.Vanilla.Progress.CopyingFromCache"));
            _cacheService.CopyExtractedToTarget(extractedPath, targetDirectory);
            _cacheService.TryDeleteArchiveWhenExtractedCacheValid(vanillaRoot, storageVersion, log.Write);
            return VanillaAcquireResult.Ok(VanillaAcquireSource.CacheHit);
        }

        if (preferDepotDownloader
            && manifest is not null
            && !string.IsNullOrWhiteSpace(manifest.ManifestId))
        {
            var ddResult = await TryDepotDownloaderAsync(
                normalizedVersion,
                storageVersion,
                vanillaRoot,
                extractedPath,
                targetDirectory,
                manifest!,
                progress,
                log,
                userCallbacks,
                ct);

            if (ddResult.Success)
                return ddResult;

            if (!string.Equals(ddResult.ErrorMessage, "fallback_7z", StringComparison.Ordinal))
                return ddResult;
        }
        else if (preferDepotDownloader && manifest is null)
        {
            log.Write("[Vanilla] Brak manifestId w API — fallback do paczki 7z.");
        }
        else if (!preferDepotDownloader)
        {
            log.Write("[Vanilla] DepotDownloader wyłączony w ustawieniach — używam paczki 7z.");
        }

        return await AcquireViaFallback7zAsync(
            normalizedVersion,
            storageVersion,
            vanillaRoot,
            extractedPath,
            targetDirectory,
            manifest,
            progress,
            log,
            userCallbacks,
            ct,
            failedArchiveHash: null,
            forceFreshDownload: false);
    }

    /// <summary>Prywatna ścieżka pobrania obok wspólnego archiwum (na tym samym woluminie dla atomowego publikowania).</summary>
    private static string CreateDownloadTempPath(string archivePath) =>
        Path.Combine(
            Path.GetDirectoryName(archivePath)!,
            $".{Path.GetFileName(archivePath)}.{Guid.NewGuid():N}.download");

    /// <summary>
    /// Usuwa wyłącznie świeżo utworzony plik pobrania o losowej nazwie. Nigdy nie dotyka wspólnego archiwum.
    /// </summary>
    private static void DeleteOwnDownloadTemp(string? tempPath, IDiagnosticsOutput log)
    {
        if (string.IsNullOrEmpty(tempPath) || !File.Exists(tempPath))
            return;

        try
        {
            File.Delete(tempPath);
        }
        catch (Exception ex)
        {
            log.Write($"[Vanilla] Nie udało się usunąć pliku pobrania {tempPath}: {ex.Message}");
        }
    }
}
