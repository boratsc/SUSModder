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
    private async Task<VanillaAcquireResult> AcquireViaFallback7zAsync(
        string amongVersion,
        string storageVersion,
        string vanillaRoot,
        string extractedPath,
        string targetDirectory,
        SteamManifestInfo? manifest,
        IProgressReporter progress,
        IDiagnosticsOutput log,
        ModManagerUserCallbacks userCallbacks,
        CancellationToken ct,
        string? failedArchiveHash,
        bool forceFreshDownload)
    {
        // Ponowienie po błędzie rozpakowania: failedArchiveHash = SHA-256 bajtów wspólnego archiwum, które
        // zawiodły (także gdy ta operacja je opublikowała); forceFreshDownload = zawiodła prywatna kopia
        // po kolizji albo hasha nie dało się policzyć, więc wspólny plik nie jest dowodem świeżej treści.
        var archivePath = VanillaCacheService.GetArchivePath(vanillaRoot, storageVersion);
        // Nowa instalacja po odmowie ponowienia: hash archiwum, które wtedy zawiodło, jest zapisany na dysku.
        if (failedArchiveHash is null && !forceFreshDownload)
        {
            var record = ReadFailedArchiveRecord(vanillaRoot, storageVersion, log);
            // Pusty rekord = hasha nie dało się wtedy policzyć: stan archiwum nieustalony, więc pobieramy świeżą kopię.
            if (record is { Length: 0 })
                forceFreshDownload = true;
            else
                failedArchiveHash = record;
        }
        var apiBaseUrl = (_configuration.GetSection("Configuration")["ApiV2BaseUrl"] ?? ApiV2Defaults.BaseUrl).TrimEnd('/');
        var downloadUrl = $"{apiBaseUrl}/downloads/vanilla/{storageVersion}";

        // Prywatny plik pobrania: wspólne archiwum nigdy nie przechodzi przez stan częściowy,
        // a przegrana operacja nie dotyka pliku zwycięzcy ani cudzego archiwum.
        string? tempPath = null;
        // Ścieżka użyta do rozpakowania: wspólne archiwum albo zweryfikowane pobranie tej operacji.
        string extractionSourcePath = archivePath;

        try
        {
            var sharedExists = File.Exists(archivePath);
            if (sharedExists && forceFreshDownload)
            {
                log.Write("[Vanilla] Ponowienie po błędzie rozpakowania — pobieram świeżą kopię.");
                sharedExists = false;
            }
            else if (sharedExists && failedArchiveHash is not null)
            {
                var sharedHash = await TryGetFileHashAsync(archivePath, ct);
                if (sharedHash is null || string.Equals(sharedHash, failedArchiveHash, StringComparison.OrdinalIgnoreCase))
                {
                    // Ten sam uszkodzony (albo nieczytelny) plik, który właśnie zawiódł — pobieramy świeżą kopię.
                    log.Write("[Vanilla] Wspólne archiwum nadal uszkodzone — pobieram świeżą kopię.");
                    sharedExists = false;
                }
            }

            if (!sharedExists)
            {
                progress.Report(10, CoreText.Get("ModOperations.Vanilla.Progress.DownloadingFallback"));
                log.Write($"[Vanilla] Pobieram 7z: {downloadUrl}");

                Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);
                tempPath = CreateDownloadTempPath(archivePath);
                var outcome = await DownloadArchiveAsync(downloadUrl, apiBaseUrl, tempPath, archivePath, progress, log, userCallbacks, ct);
                if (outcome == DownloadOutcome.Failed)
                {
                    return VanillaAcquireResult.Fail(CoreText.Get("ModOperations.Vanilla.Errors.Download7zFailed"));
                }

                // Niezgodny SHA-256: plik nigdy nie trafia do rozpakowania, nawet gdy nie dało się go usunąć.
                if (outcome == DownloadOutcome.HashMismatch)
                    return VanillaAcquireResult.Fail(CoreText.Get("ModOperations.Vanilla.Errors.Hash7zMismatch"), DownloadVerificationCodes.HashMismatch);

                if (outcome == DownloadOutcome.LostPublication)
                {
                    // Ukończone i zweryfikowane pobranie przegrało publikację z istniejącym plikiem:
                    // rozpakowujemy własne bajty bez dotykania wspólnego archiwum.
                    extractionSourcePath = tempPath;
                    log.Write("[Vanilla] Wspólne archiwum już istnieje — rozpakowuję własne zweryfikowane pobranie.");
                }
            }
            else
            {
                log.Write($"[Vanilla] Używam cache archiwum: {archivePath}");
            }

            if (!File.Exists(extractionSourcePath) || new FileInfo(extractionSourcePath).Length < 1000)
            {
                // Wspólne archiwum zostaje na dysku, ale kolejna próba ma pobrać plik od nowa.
                if (File.Exists(extractionSourcePath)
                    && string.Equals(extractionSourcePath, archivePath, StringComparison.Ordinal))
                {
                    var tinyHash = await TryGetFileHashAsync(archivePath, ct);
                    RecordFailedSharedArchive(vanillaRoot, storageVersion, tinyHash, false, log);
                }
                return VanillaAcquireResult.Fail(CoreText.Get("ModOperations.Vanilla.Errors.Archive7zInvalid"));
            }

            // Sprzątanie wspólnego pliku dozwolone tylko, gdy ta operacja sama go opublikowała.
            // sourceOwned = plik nie istniał przy starcie i nie wypadliśmy na ścieżkę kolizji.
            var sourceOwned = !sharedExists
                && string.Equals(extractionSourcePath, archivePath, StringComparison.Ordinal);

            return await ExtractAndPublishFallbackAsync(
                amongVersion, storageVersion, vanillaRoot, extractedPath, targetDirectory,
                extractionSourcePath, manifest, progress, log, userCallbacks, ct,
                ownedArchivePath: sourceOwned ? archivePath : null);
        }
        finally
        {
            DeleteOwnDownloadTemp(tempPath, log);
        }
    }

    private Task<VanillaAcquireResult> ExtractAndPublishFallbackAsync(
        string amongVersion,
        string storageVersion,
        string vanillaRoot,
        string extractedPath,
        string targetDirectory,
        string archivePath,
        SteamManifestInfo? manifest,
        IProgressReporter progress,
        IDiagnosticsOutput log,
        ModManagerUserCallbacks userCallbacks,
        CancellationToken ct,
        string? ownedArchivePath = null)
    {
        if (_cacheService.IsValidExtractedCache(extractedPath, manifest?.ManifestId))
        {
            log.Write($"[Vanilla] Używam rozpakowanego cache: {extractedPath}");
            progress.Report(55, CoreText.Get("ModOperations.Vanilla.Progress.CopyingFromCache"));
            _cacheService.CopyExtractedToTarget(extractedPath, targetDirectory);
            _cacheService.TryDeleteArchiveWhenExtractedCacheValid(vanillaRoot, storageVersion, log.Write);
            return Task.FromResult(VanillaAcquireResult.Ok(VanillaAcquireSource.Fallback7zCache));
        }

        return ExtractAndPublishFallbackCoreAsync(
            amongVersion, storageVersion, vanillaRoot, extractedPath, targetDirectory,
            archivePath, null, manifest, progress, log, userCallbacks, ct,
            ownedArchivePath: ownedArchivePath);
    }

    private async Task<VanillaAcquireResult> ExtractAndPublishFallbackCoreAsync(
        string amongVersion,
        string storageVersion,
        string vanillaRoot,
        string extractedPath,
        string targetDirectory,
        string archivePath,
        string? failedHash,
        SteamManifestInfo? manifest,
        IProgressReporter progress,
        IDiagnosticsOutput log,
        ModManagerUserCallbacks userCallbacks,
        CancellationToken ct,
        string? ownedArchivePath = null)
    {
        try
        {
            // Producent 7z pracuje tylko we własnym stagingu; cel publikacji nigdy nie jest usuwany.
            var stagingPath = _cacheService.CreateStaging(vanillaRoot, storageVersion, log.Write);
            try
            {
                progress.Report(50, CoreText.Get("ModOperations.Vanilla.Progress.Extracting7z"));

                var payloadPath = Path.Combine(stagingPath, "payload");
                var password = SecretProvider.Get7zPassword();
                var extractor = new SharpCompressExtractor();

                var extractionProgress = new Progress<ExtractionProgress>(p =>
                {
                    int pct = p.PercentComplete.HasValue
                        ? (int)p.PercentComplete.Value
                        : p.TotalBytes > 0
                            ? (int)(p.BytesExtracted * 100 / p.TotalBytes)
                            : 0;

                    progress.Report(50 + pct * 5 / 100, CoreText.GetFormatted("ModOperations.Vanilla.Progress.Extracting7zPercent", pct));
                });

                if (ExtractForTests is { } extract)
                    await extract(archivePath, payloadPath, password, extractionProgress, ct);
                else
                {
                    ct.ThrowIfCancellationRequested();
                    await extractor.ExtractAsync(archivePath, payloadPath, password, extractionProgress, ct);
                }

                ct.ThrowIfCancellationRequested();

                // Archiwum rozpakowane bez struktury gry to błąd źródła, nie publikacji: ta sama obsługa co
                // wyjątek ekstraktora (hash, pytanie o ponowienie, rekord .failed), bez usuwania wspólnego archiwum.
                if (!File.Exists(Path.Combine(payloadPath, "Among Us.exe"))
                    || !Directory.Exists(Path.Combine(payloadPath, "Among Us_Data")))
                    throw new InvalidDataException("Rozpakowana paczka vanilla nie zawiera plików gry.");

                // Błąd publikacji (także nieudane odłożenie niepoprawnego celu) loguje serwis; o współbieżności
                // mówimy tylko, gdy cel faktycznie zawiera poprawny cache.
                if (_cacheService.TryPublishStaging(
                        stagingPath, extractedPath, amongVersion, storageVersion,
                        VanillaAcquireSource.Fallback7z, manifest?.ManifestId, manifest?.BuildId, log.Write)
                    == VanillaCacheService.PublishResult.ValidTargetExists)
                {
                    log.Write("[Vanilla] Równoległe rozpakowywanie utworzyło już cache — weryfikuję istniejący.");
                }
            }
            finally
            {
                // Staging utworzyła ta operacja, a ekstraktor działa w procesie i został już zaczekany
                // (sukces, błąd albo anulowanie) — nikt do niego nie pisze, więc sprzątamy własną kopię.
                _cacheService.DeleteOwnStaging(stagingPath, log.Write);
            }

            if (!_cacheService.IsValidExtractedCache(extractedPath, manifest?.ManifestId))
                return VanillaAcquireResult.Fail(CoreText.Get("ModOperations.Vanilla.Errors.Extracted7zIncomplete"));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Anulowanie nie jest błędem rozpakowywania — źródło ponownego użycia zostaje nietknięte.
            throw;
        }
        catch (Exception ex)
        {
            log.Write($"[Vanilla] Błąd rozpakowywania 7z: {ex.Message}");

            // Wspólne archiwum może być cudze (lub świeżo pobrane przez równoległą operację) —
            // nigdy nie usuwamy go w tej ścieżce. Zapamiętujemy tylko, które bajty zawiodły.
            failedHash = await TryGetFileHashAsync(archivePath, ct);
            var failedPrivateCopy = !string.Equals(
                archivePath, VanillaCacheService.GetArchivePath(vanillaRoot, storageVersion), StringComparison.Ordinal);
            // Prywatna kopia to zawsze własny plik .download tej operacji; ekstraktor skończył, hash odczytany,
            // więc usuwamy ją przed ponowieniem, żeby kolejne próby nie trzymały pełnych archiwów. Wspólnego nie ruszamy.
            if (failedPrivateCopy)
                DeleteOwnDownloadTemp(archivePath, log);

            if (userCallbacks.ConfirmAsync is null)
            {
                RecordFailedSharedArchive(vanillaRoot, storageVersion, failedHash, failedPrivateCopy, log);
                return VanillaAcquireResult.Fail(CoreText.Get("ModOperations.Vanilla.Errors.Extract7zFailed"));
            }

            // Anulowanie w trakcie błędu nie może zamienić się w pytanie o ponowienie.
            ct.ThrowIfCancellationRequested();
            var retry = await userCallbacks.ConfirmAsync(
                CoreText.Get("ModOperations.Vanilla.Prompts.Extract7zRetry"),
                CoreText.Get("ModOperations.Vanilla.Prompts.Extract7zTitle"));

            if (!retry)
            {
                RecordFailedSharedArchive(vanillaRoot, storageVersion, failedHash, failedPrivateCopy, log);
                return VanillaAcquireResult.Fail(CoreText.Get("ModOperations.Vanilla.Errors.Extract7zFailed"));
            }

            // Ponowienie nie rozpakowuje ponownie tych samych bajtów: hash wspólnego archiwum (także
            // opublikowanego przez tę operację) wymusza świeże pobranie, gdy plik się nie zmienił;
            // błąd prywatnej kopii po kolizji albo brak hasha wymusza pobranie zawsze.
            return await AcquireViaFallback7zAsync(
                amongVersion, storageVersion, vanillaRoot, extractedPath, targetDirectory,
                manifest, progress, log, userCallbacks, ct,
                failedArchiveHash: failedHash,
                forceFreshDownload: failedPrivateCopy || failedHash is null);
        }

        progress.Report(55, CoreText.Get("ModOperations.Vanilla.Progress.CopyingGame"));
        _cacheService.CopyExtractedToTarget(extractedPath, targetDirectory);
        // Sprzątanie wspólnego pliku tylko, gdy ta operacja sama go opublikowała; plik, który
        // istniał przed tą operacją (także cudzy), zawsze zostaje na dysku.
        if (!string.IsNullOrEmpty(ownedArchivePath)
            && string.Equals(archivePath, ownedArchivePath, StringComparison.Ordinal))
        {
            _cacheService.TryDeleteArchiveWhenExtractedCacheValid(vanillaRoot, storageVersion, log.Write);
        }
        return VanillaAcquireResult.Ok(VanillaAcquireSource.Fallback7z);
    }
}
