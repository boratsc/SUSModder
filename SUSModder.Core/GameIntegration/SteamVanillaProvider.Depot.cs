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

public sealed partial class SteamVanillaProvider
{
    private async Task<VanillaAcquireResult> TryDepotDownloaderAsync(
        string amongVersion,
        string storageVersion,
        string vanillaRoot,
        string extractedPath,
        string targetDirectory,
        SteamManifestInfo manifest,
        IProgressReporter progress,
        IDiagnosticsOutput log,
        ModManagerUserCallbacks userCallbacks,
        CancellationToken ct)
    {
        var useQr = !(HasSavedCredentialsForTests?.Invoke() ?? _depotDownloader.HasSavedCredentials());

        if (useQr)
        {
            if (userCallbacks.RunSteamQrDownloadAsync is null)
            {
                log.Write("[Vanilla] Brak obsługi QR auth w UI — fallback do 7z.");
                return VanillaAcquireResult.Fail("fallback_7z");
            }

            // Producent (proces DepotDownloader w dialogu QR) pisze wyłącznie do własnego stagingu.
            // Przy anulowaniu nie ma gwarancji, że proces przestał pisać — staging zostaje, nigdy nie staje się cache.
            var stagingPath = _cacheService.CreateStaging(vanillaRoot, storageVersion, log.Write);
            var producerFinished = false;

            try
            {
                progress.Report(12, CoreText.Get("ModOperations.Vanilla.Progress.SteamQrLogin"));
                var qrContext = new SteamQrDownloadContext
                {
                    ExtractedCachePath = Path.Combine(stagingPath, "payload"),
                    ManifestId = manifest.ManifestId,
                    AmongVersion = amongVersion,
                    Progress = progress,
                    Log = log,
                    CancellationToken = ct,
                    OnDepotProgress = p =>
                    {
                        if (p.Percent.HasValue)
                        {
                            var mapped = 15 + (int)(p.Percent.Value * 40 / 100);
                            progress.Report(mapped, CoreText.GetFormatted("ModOperations.Vanilla.Progress.SteamPercent", p.Percent.Value, p.LastFileName));
                        }
                    }
                };

                var qrOk = await userCallbacks.RunSteamQrDownloadAsync(qrContext);
                ct.ThrowIfCancellationRequested();
                producerFinished = qrOk;

                if (!qrOk)
                {
                    if (userCallbacks.ConfirmAsync is not null)
                    {
                        var useFallback = await userCallbacks.ConfirmAsync(
                            CoreText.Get("ModOperations.Vanilla.Prompts.QrCancelledFallback"),
                            CoreText.Get("ModOperations.Vanilla.Prompts.FallbackTitle"));
                        if (useFallback)
                            return VanillaAcquireResult.Fail("fallback_7z");
                    }

                    return VanillaAcquireResult.Fail(CoreText.Get("ModOperations.Vanilla.Errors.QrCancelled"));
                }

                // Błąd publikacji (także nieudane odłożenie niepoprawnego celu) loguje serwis; o współbieżności
                // mówimy tylko, gdy cel faktycznie zawiera poprawny cache.
                if (_cacheService.TryPublishStaging(
                        stagingPath, extractedPath, amongVersion, storageVersion,
                        VanillaAcquireSource.DepotDownloader, manifest.ManifestId, manifest.BuildId, log.Write)
                    == VanillaCacheService.PublishResult.ValidTargetExists)
                {
                    log.Write("[Vanilla] Równoległe pobieranie utworzyło już cache — weryfikuję istniejący.");
                }

                if (!_cacheService.IsValidExtractedCache(extractedPath, manifest.ManifestId))
                    return VanillaAcquireResult.Fail(CoreText.Get("ModOperations.Vanilla.Errors.SteamNoCache"));

                progress.Report(55, CoreText.Get("ModOperations.Vanilla.Progress.CopyingGame"));
                _cacheService.CopyExtractedToTarget(extractedPath, targetDirectory);
                return VanillaAcquireResult.Ok(VanillaAcquireSource.DepotDownloader);
            }
            finally
            {
                // Dialog QR zwraca true dopiero po zakończeniu procesu DD; przy anulowaniu/błędzie producent
                // może jeszcze pisać — wtedy staging zostaje i nigdy nie staje się cache.
                if (producerFinished)
                    _cacheService.DeleteOwnStaging(stagingPath, log.Write);
                else
                    log.Write($"[Vanilla] Staging zostawiony (możliwy proces producenta): {stagingPath}");
            }
        }

        try
        {
            var stagingPath = _cacheService.CreateStaging(vanillaRoot, storageVersion, log.Write);
            var producerFinished = false;

            try
            {
                progress.Report(12, CoreText.Get("ModOperations.Vanilla.Progress.DownloadingSteam"));
                _depotDownloader.OnProgress = p =>
                {
                    if (p.Percent.HasValue)
                    {
                        var mapped = 12 + (int)(p.Percent.Value * 43 / 100);
                        progress.Report(mapped, CoreText.GetFormatted("ModOperations.Vanilla.Progress.SteamPercent", p.Percent.Value, p.LastFileName));
                    }
                };

                try
                {
                    if (RunDownloadForTests is { } downloadForTests)
                        await downloadForTests(Path.Combine(stagingPath, "payload"), manifest.ManifestId, false, log, ct);
                    else
                        await _depotDownloader.RunDownloadAsync(
                            Path.Combine(stagingPath, "payload"),
                            manifest.ManifestId,
                            useQrAuth: false,
                            log,
                            ct);
                }
                catch (DepotDownloaderExitedException)
                {
                    // Niezerowy kod: runner zaczekał na wyjście procesu, więc nikt już nie pisze do stagingu.
                    producerFinished = true;
                    throw;
                }

                // Normalny zwrot RunDownloadAsync oznacza zakończony proces DD (czeka na exit), więc staging jest nasz,
                // także gdy użytkownik anulował już po zakończeniu pobierania.
                producerFinished = true;
                // Proces DD może zwrócić powodzenie już po anulowaniu użytkownika — nie publikujmy wtedy cache.
                ct.ThrowIfCancellationRequested();

                // Błąd publikacji (także nieudane odłożenie niepoprawnego celu) loguje serwis; o współbieżności
                // mówimy tylko, gdy cel faktycznie zawiera poprawny cache.
                if (_cacheService.TryPublishStaging(
                        stagingPath, extractedPath, amongVersion, storageVersion,
                        VanillaAcquireSource.DepotDownloader, manifest.ManifestId, manifest.BuildId, log.Write)
                    == VanillaCacheService.PublishResult.ValidTargetExists)
                {
                    log.Write("[Vanilla] Równoległe pobieranie utworzyło już cache — weryfikuję istniejący.");
                }
            }
            finally
            {
                // Anulowanie w trakcie albo limit czasu: DD dostaje Kill bez potwierdzenia wyjścia — staging zostaje.
                if (producerFinished)
                    _cacheService.DeleteOwnStaging(stagingPath, log.Write);
                else
                    log.Write($"[Vanilla] Staging zostawiony (możliwy proces producenta): {stagingPath}");
            }

            if (!_cacheService.IsValidExtractedCache(extractedPath, manifest.ManifestId))
                return VanillaAcquireResult.Fail(CoreText.Get("ModOperations.Vanilla.Errors.SteamNoFiles"));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Write($"[Vanilla] DepotDownloader failed: {ex.Message}");

            // Komunikat runnera DepotDownloadera jest już z lokalizacji i podpowiada użytkownikowi, co zrobić;
            // treść innych wyjątków (IO, HTTP) trafia tylko do logu.
            var reason = ex is DepotDownloaderExitedException ? ex.Message : CoreText.Get("ModOperations.Vanilla.Errors.SteamFailed");

            if (userCallbacks.ConfirmAsync is null)
                return VanillaAcquireResult.Fail(reason);

            var useFallback = await userCallbacks.ConfirmAsync(
                CoreText.GetFormatted("ModOperations.Vanilla.Prompts.SteamFailedFallback", reason),
                CoreText.Get("ModOperations.Vanilla.Prompts.FallbackTitle"));

            return useFallback
                ? VanillaAcquireResult.Fail("fallback_7z")
                : VanillaAcquireResult.Fail(reason);
        }

        progress.Report(55, CoreText.Get("ModOperations.Vanilla.Progress.CopyingGame"));
        _cacheService.CopyExtractedToTarget(extractedPath, targetDirectory);
        return VanillaAcquireResult.Ok(VanillaAcquireSource.DepotDownloader);
    }

    /// <summary>
    /// Zapisuje hash wspólnego archiwum, którego rozpakowanie zawiodło, żeby kolejna instalacja pobrała świeżą
    /// kopię zamiast ponownie użyć tych bajtów. Archiwum nie jest usuwane (może należeć do innej operacji).
    /// Pusty zapis = hasha nie dało się policzyć. Błąd prywatnej kopii nie dotyczy wspólnego pliku.
    /// </summary>
    private static void RecordFailedSharedArchive(
        string vanillaRoot, string storageVersion, string? failedHash, bool failedPrivateCopy, IDiagnosticsOutput log)
    {
        if (failedPrivateCopy)
            return;

        try
        {
            File.WriteAllText(VanillaCacheService.GetFailedArchiveRecordPath(vanillaRoot, storageVersion), failedHash ?? string.Empty);
        }
        catch (Exception ex)
        {
            log.Write($"[Vanilla] Nie udało się zapisać informacji o uszkodzonym archiwum: {ex.Message}");
        }
    }

    private static string? ReadFailedArchiveRecord(string vanillaRoot, string storageVersion, IDiagnosticsOutput log)
    {
        var path = VanillaCacheService.GetFailedArchiveRecordPath(vanillaRoot, storageVersion);
        if (!File.Exists(path))
            return null;

        try
        {
            return File.ReadAllText(path).Trim();
        }
        catch (Exception ex)
        {
            // Rekord istnieje, ale jest nieczytelny: stan archiwum nieustalony, jak przy pustym rekordzie.
            log.Write($"[Vanilla] Nie udało się odczytać informacji o uszkodzonym archiwum: {ex.Message}");
            return string.Empty;
        }
    }
}
