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
using SUSModder.Core.Utilities;

namespace SUSModder.Core.GameIntegration;

public sealed class SteamVanillaProvider
{
    private readonly IConfiguration _configuration;
    private readonly AmongUsManifestService _manifestService;
    private readonly VanillaCacheService _cacheService;
    private readonly DepotDownloaderRunner _depotDownloader;
    internal Func<string, string, string?, IProgress<ExtractionProgress>?, CancellationToken, Task>? ExtractForTests { get; set; }
    internal Func<string, string, bool, IDiagnosticsOutput, CancellationToken, Task>? RunDownloadForTests { get; set; }
    internal Action<string>? BeforeArchivePublishForTests { get; set; }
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
                "Brak wersji Among Us dla tego moda. Wybierz wersję gry (np. przy własnym modzie z GitHuba) i spróbuj ponownie.");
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
            progress.Report(55, "Kopiowanie gry vanilla z cache...");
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
            failedArchiveHash: null);
    }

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
        var useQr = !_depotDownloader.HasSavedCredentials();

        if (useQr)
        {
            if (userCallbacks.RunSteamQrDownloadAsync is null)
            {
                log.Write("[Vanilla] Brak obsługi QR auth w UI — fallback do 7z.");
                return VanillaAcquireResult.Fail("fallback_7z");
            }

            // Producent (proces DepotDownloader w dialogu QR) pisze wyłącznie do własnego stagingu.
            // Przy anulowaniu nie ma gwarancji, że proces przestał pisać — staging zostaje, nigdy nie staje się cache.
            var stagingPath = _cacheService.CreateStaging(vanillaRoot, storageVersion);
            var producerFinished = false;

            try
            {
                progress.Report(12, "Logowanie Steam (QR)...");
                var qrContext = new SteamQrDownloadContext
                {
                    ExtractedCachePath = Path.Combine(stagingPath, "payload"),
                    ManifestId = manifest.ManifestId,
                    AmongVersion = amongVersion,
                    Progress = progress,
                    Log = log,
                    OnDepotProgress = p =>
                    {
                        if (p.Percent.HasValue)
                        {
                            var mapped = 15 + (int)(p.Percent.Value * 40 / 100);
                            progress.Report(mapped, $"Steam: {p.Percent.Value:0.#}% {p.LastFileName}");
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
                            "Logowanie Steam zostało anulowane.\n\nCzy użyć kopii zapasowej SUSModder (paczka 7z)?",
                            "Fallback vanilla");
                        if (useFallback)
                            return VanillaAcquireResult.Fail("fallback_7z");
                    }

                    return VanillaAcquireResult.Fail("Anulowano logowanie Steam.");
                }

                if (!_cacheService.TryPublishStaging(
                        stagingPath, extractedPath, amongVersion, storageVersion,
                        VanillaAcquireSource.DepotDownloader, manifest.ManifestId, manifest.BuildId))
                {
                    // Ktoś inny opublikował cel; wynik zależy od walidacji istniejącego celu.
                    producerFinished = false;
                    log.Write("[Vanilla] Równoległe pobieranie utworzyło już cache — weryfikuję istniejący.");
                }

                if (!_cacheService.IsValidExtractedCache(extractedPath, manifest.ManifestId))
                {
                    producerFinished = false;
                    return VanillaAcquireResult.Fail("Pobieranie ze Steam nie utworzyło cache vanilli.");
                }

                progress.Report(55, "Kopiowanie gry vanilla...");
                _cacheService.CopyExtractedToTarget(extractedPath, targetDirectory);
                return VanillaAcquireResult.Ok(VanillaAcquireSource.DepotDownloader);
            }
            finally
            {
                // Przy anulowaniu/błędzie producent może jeszcze pisać — przegrany staging nigdy nie staje się cache.
                if (producerFinished)
                    _cacheService.TryDeleteOwnStaging(stagingPath, log.Write);
                else
                    log.Write($"[Vanilla] Staging zostawiony (możliwy proces producenta): {stagingPath}");
            }
        }

        try
        {
            // Producent z zapisanymi danymi kończy się przed zwrotem, więc staging nie jest już w użyciu.
            var stagingPath = _cacheService.CreateStaging(vanillaRoot, storageVersion);

            try
            {
                progress.Report(12, "Pobieranie gry vanilla ze Steam...");
                _depotDownloader.OnProgress = p =>
                {
                    if (p.Percent.HasValue)
                    {
                        var mapped = 12 + (int)(p.Percent.Value * 43 / 100);
                        progress.Report(mapped, $"Steam: {p.Percent.Value:0.#}% {p.LastFileName}");
                    }
                };

                if (RunDownloadForTests is { } downloadForTests)
                    await downloadForTests(Path.Combine(stagingPath, "payload"), manifest.ManifestId, false, log, ct);
                else
                    await _depotDownloader.RunDownloadAsync(
                        Path.Combine(stagingPath, "payload"),
                        manifest.ManifestId,
                        useQrAuth: false,
                        log,
                        ct);

                // Proces DD może zwrócić powodzenie już po anulowaniu użytkownika — nie publikujmy wtedy cache.
                ct.ThrowIfCancellationRequested();

                if (!_cacheService.TryPublishStaging(
                        stagingPath, extractedPath, amongVersion, storageVersion,
                        VanillaAcquireSource.DepotDownloader, manifest.ManifestId, manifest.BuildId))
                {
                    log.Write("[Vanilla] Równoległe pobieranie utworzyło już cache — weryfikuję istniejący.");
                }
            }
            finally
            {
                // Usunięcie katalogu wymaga dowodu własności, którego nazwa nie daje — staging zostaje.
                _cacheService.TryDeleteOwnStaging(stagingPath, log.Write);
            }

            if (!_cacheService.IsValidExtractedCache(extractedPath, manifest.ManifestId))
                return VanillaAcquireResult.Fail("DepotDownloader zakończył się bez plików gry.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            log.Write($"[Vanilla] DepotDownloader failed: {ex.Message}");

            if (userCallbacks.ConfirmAsync is null)
                return VanillaAcquireResult.Fail(ex.Message);

            var useFallback = await userCallbacks.ConfirmAsync(
                $"Nie udało się pobrać gry ze Steam:\n{ex.Message}\n\n" +
                "Czy użyć kopii zapasowej SUSModder (paczka 7z)?",
                "Fallback vanilla");

            return useFallback
                ? VanillaAcquireResult.Fail("fallback_7z")
                : VanillaAcquireResult.Fail(ex.Message);
        }

        progress.Report(55, "Kopiowanie gry vanilla...");
        _cacheService.CopyExtractedToTarget(extractedPath, targetDirectory);
        return VanillaAcquireResult.Ok(VanillaAcquireSource.DepotDownloader);
    }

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
        string? failedArchiveHash)
    {
        // Własność wspólnego pliku: pusty hash = plik istnieje, ale nie jest nasz (nie usuwamy go);
        // niepusty = hash treści uszkodzonego pliku, który właśnie zawiódł (ponawiamy świeżym pobraniem).
        // Deklaracja zachowuje oryginalną nazwę parametru i jego użycie w tej samej metodzie.
        var failedHash = failedArchiveHash;
        var archivePath = VanillaCacheService.GetArchivePath(vanillaRoot, storageVersion);
        var apiBaseUrl = (_configuration.GetSection("Configuration")["ApiV2BaseUrl"] ?? ApiV2Defaults.BaseUrl).TrimEnd('/');
        var downloadUrl = $"{apiBaseUrl}/downloads/vanilla/{storageVersion}";

        // Prywatny plik pobrania: wspólne archiwum nigdy nie przechodzi przez stan częściowy,
        // a przegrana operacja nie dotyka pliku zwycięzcy ani cudzego archiwum.
        string? tempPath = null;
        // Ścieżka użyta do rozpakowania: wspólne archiwum albo zweryfikowane tegoroczne pobranie.
        string extractionSourcePath = archivePath;

        try
        {
            var sharedExists = File.Exists(archivePath);
            if (sharedExists && failedHash is not null
                && string.Equals(await TryGetFileHashAsync(archivePath), failedHash, StringComparison.Ordinal))
            {
                // Ten sam uszkodzony plik, który właśnie zawiódł — pobieramy świeżą kopię.
                log.Write("[Vanilla] Wspólne archiwum nadal uszkodzone — pobieram świeżą kopię.");
                sharedExists = false;
            }

            if (!sharedExists)
            {
                progress.Report(10, "Pobieranie gry vanilla (fallback 7z)...");
                log.Write($"[Vanilla] Pobieram 7z: {downloadUrl}");

                Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);
                tempPath = CreateDownloadTempPath(archivePath);
                var downloaded = await DownloadArchiveAsync(downloadUrl, tempPath, archivePath, progress, log, userCallbacks, ct);
                if (!downloaded)
                {
                    if (!File.Exists(tempPath) || !File.Exists(archivePath)
                        || !await IsPublishedDownloadDifferentBytesAsync(tempPath, archivePath))
                    {
                        return VanillaAcquireResult.Fail("Nie udało się pobrać paczki vanilla 7z.");
                    }

                    // Publikacja przegrała z istniejącym plikiem, ale własne, ukończone i zweryfikowane
                    // pobranie ma inne bajty: rozpakowujemy je bez dotykania wspólnego archiwum.
                    extractionSourcePath = tempPath;
                    log.Write("[Vanilla] Wspólne archiwum zajęte przez inną treść — rozpakowuję własne zweryfikowane pobranie.");
                }
            }
            else
            {
                log.Write($"[Vanilla] Używam cache archiwum: {archivePath}");
            }

            if (!File.Exists(extractionSourcePath) || new FileInfo(extractionSourcePath).Length < 1000)
                return VanillaAcquireResult.Fail("Paczka vanilla 7z jest nieprawidłowa lub pusta.");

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
            progress.Report(55, "Kopiowanie gry vanilla z cache...");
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
            var stagingPath = _cacheService.CreateStaging(vanillaRoot, storageVersion);
            try
            {
                progress.Report(50, "Rozpakowywanie gry vanilla (7z)...");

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

                    progress.Report(50 + pct * 5 / 100, $"Rozpakowywanie vanilla: {pct}%");
                });

                if (ExtractForTests is { } extract)
                    await extract(archivePath, payloadPath, password, extractionProgress, ct);
                else
                {
                    ct.ThrowIfCancellationRequested();
                    await extractor.ExtractAsync(archivePath, payloadPath, password, extractionProgress, ct);
                }

                ct.ThrowIfCancellationRequested();

                if (!_cacheService.TryPublishStaging(
                        stagingPath, extractedPath, amongVersion, storageVersion,
                        VanillaAcquireSource.Fallback7z, manifest?.ManifestId, manifest?.BuildId))
                {
                    log.Write("[Vanilla] Równoległe rozpakowywanie utworzyło już cache — weryfikuję istniejący.");
                }
            }
            finally
            {
                // Usunięcie katalogu wymaga dowodu własności, którego nazwa nie daje — staging zostaje.
                _cacheService.TryDeleteOwnStaging(stagingPath, log.Write);
            }

            if (!_cacheService.IsValidExtractedCache(extractedPath, manifest?.ManifestId))
                return VanillaAcquireResult.Fail("Rozpakowana paczka vanilla jest niekompletna.");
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
            // nigdy nie usuwamy go w tej ścieżce. Usuwamy tylko etapowo własny plik z tej samej treści.
            failedHash = await TryGetFileHashAsync(archivePath);

            if (userCallbacks.ConfirmAsync is null)
                return VanillaAcquireResult.Fail(ex.Message);

            var retry = await userCallbacks.ConfirmAsync(
                $"Błąd rozpakowywania vanilla 7z:\n{ex.Message}\n\nSpróbować ponownie?",
                "Błąd rozpakowywania");

            if (!retry)
                return VanillaAcquireResult.Fail(ex.Message);

            // Ponowienie nie może ponownie rozpakować tego samego uszkodzonego pliku — pobierze
            // świeżą kopię do prywatnego pliku i użyje jej jako źródła rozpakowania, bez nadpisywania
            // wspólnej kopii. Hash uszkodzenia jest parametrem tej operacji: równoległe operacje nie
            // mieszają stanu; przy kolizji wspólny plik nie był źródłem, więc świeże pobranie wystarczy.
            return await AcquireViaFallback7zAsync(
                amongVersion, storageVersion, vanillaRoot, extractedPath, targetDirectory,
                manifest, progress, log, userCallbacks, ct,
                // Pusty hash oznacza, że wspólny plik nie był źródłem (kolizja) — ponowienie nie
                // może go usunąć ani uznać za świeżą treść.
                failedArchiveHash: string.Equals(archivePath, ownedArchivePath, StringComparison.Ordinal)
                    ? null
                    : failedHash);
        }

        progress.Report(55, "Kopiowanie gry vanilla...");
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

    /// <summary>
    /// Publikuje ukończone, zweryfikowane pobranie pod wspólną ścieżkę bez nadpisywania. Nazwa pliku nie
    /// dowodzi własności, więc podmiana pliku w trakcie może sprawić, że zwycięzcą jest inna treść — wynik
    /// jest wtedy niepewny i zgłaszany jako błąd, a istniejący plik zawsze zostaje nietknięty.
    /// </summary>
    private static bool TryPublishDownload(string tempPath, string archivePath, IDiagnosticsOutput log)
    {
        try
        {
            File.Move(tempPath, archivePath, overwrite: false);
            return true;
        }
        catch (Exception) when (File.Exists(archivePath))
        {
            // Kolizja: równoległa operacja opublikowała pierwsza. Nie usuwamy ani nie zmieniamy zwycięzcy.
            log.Write($"[Vanilla] Równoległe pobranie opublikowało archiwum — zostawiam istniejący plik: {archivePath}");
            return false;
        }
        catch (Exception ex)
        {
            log.Write($"[Vanilla] Nie udało się opublikować archiwum 7z: {ex.Message}");
            return false;
        }
    }

    private static async Task<string?> TryGetFileHashAsync(string path)
    {
        try
        {
            return File.Exists(path) ? await Sha256Verifier.ComputeFileHexAsync(path) : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Potwierdza, że przeegrane pobranie to inna, kompletna treść niż istniejący plik (rozmiar i SHA-256).
    /// Niezmienialny wynik → nie można udowodnić świeżości, więc nie jest używane jako źródło ekstrakcji.
    /// </summary>
    private static async Task<bool> IsPublishedDownloadDifferentBytesAsync(string tempPath, string archivePath)
    {
        try
        {
            if (new FileInfo(tempPath).Length != new FileInfo(archivePath).Length)
                return true;

            var tempHash = await Sha256Verifier.ComputeFileHexAsync(tempPath);
            var sharedHash = await Sha256Verifier.ComputeFileHexAsync(archivePath);
            return !string.Equals(tempHash, sharedHash, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Pobiera archiwum do prywatnego pliku (<paramref name="tempPath"/>, zawsze świeżo tworzonego przez
    /// <c>CreateNew</c>) i publikuje go pod <paramref name="archivePath"/> dopiero po ukończeniu i weryfikacji SHA-256.
    /// Wspólne archiwum nie jest nadpisywane: przy kolizji wygrywa istniejący plik, a świeża kopia jest usuwana.
    /// </summary>
    private async Task<bool> DownloadArchiveAsync(
        string url,
        string tempPath,
        string archivePath,
        IProgressReporter progress,
        IDiagnosticsOutput log,
        ModManagerUserCallbacks userCallbacks,
        CancellationToken ct)
    {
        if (DownloadArchiveForTests is { } downloadForTests)
        {
            // Szew testowy: ten sam kontrakt publikacji bez sieci.
            ct.ThrowIfCancellationRequested();
            var expected = await downloadForTests(tempPath, ct);
            if (expected is not null
                && !string.Equals(await Sha256Verifier.ComputeFileHexAsync(tempPath, ct), expected, StringComparison.OrdinalIgnoreCase))
            {
                try { File.Delete(tempPath); } catch { }
                return false;
            }

            BeforeArchivePublishForTests?.Invoke(archivePath);
            ct.ThrowIfCancellationRequested();
            return TryPublishDownload(tempPath, archivePath, log);
        }

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
                client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", SecretProvider.GetDownloadToken());

                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();

                var headerSha256 = response.Headers.TryGetValues("X-SUSModder-SHA256", out var shaValues)
                    ? shaValues.FirstOrDefault()?.Trim().ToLowerInvariant()
                    : null;
                var expectedHash = Sha256Verifier.IsWellFormedHash(headerSha256) ? headerSha256 : null;

                var totalBytes = response.Content.Headers.ContentLength ?? 0;
                var downloadedBytes = 0L;

                // CreateNew: próba ponowna nigdy nie dopisze do istniejącego pliku (także świeżego z poprzedniej próby).
                await using (var contentStream = await response.Content.ReadAsStreamAsync(ct))
                await using (var fileStream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    var buffer = new byte[8192];
                    int bytesRead;
                    while ((bytesRead = await contentStream.ReadAsync(buffer, ct)) > 0)
                    {
                        await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct);
                        downloadedBytes += bytesRead;

                        if (totalBytes > 0)
                        {
                            var pct = (int)(downloadedBytes * 100 / totalBytes);
                            progress.Report(10 + pct * 35 / 100, "Pobieranie vanilla (7z)...");
                        }
                    }
                }

                if (expectedHash is not null)
                {
                    var actualHash = await Sha256Verifier.ComputeFileHexAsync(tempPath, ct);
                    if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
                    {
                        // Niezgodny hash = uszkodzony/usunięty po stronie serwera plik; ponowne pobranie nic nie da.
                        log.Write($"[Vanilla] Niezgodny SHA256 archiwum 7z: oczekiwano {expectedHash}, otrzymano {actualHash} — usuwam plik.");
                        try { File.Delete(tempPath); } catch { }
                        return false;
                    }

                    log.Write($"[Vanilla] SHA256 archiwum 7z OK: {actualHash}");
                }

                BeforeArchivePublishForTests?.Invoke(archivePath);
                ct.ThrowIfCancellationRequested();
                return TryPublishDownload(tempPath, archivePath, log);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // Anulowanie w trakcie pobierania nie zostawia częściowego pliku (jak przy błędzie):
                // krótki plik przeszedłby kontrolę istnienia i zablokował kolejne próby na stałe.
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }
            catch (Exception ex)
            {
                log.Write($"[Vanilla] Błąd pobierania 7z: {ex.Message}");

                // Usuń częściowo pobrany plik — niepełny plik nie może trafić do cache jako poprawny.
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch { }

                if (userCallbacks.ConfirmAsync is null)
                    return false;

                var retry = await userCallbacks.ConfirmAsync(
                    "Wystąpił błąd podczas pobierania pliku vanilla. Czy chcesz spróbować ponownie?",
                    "Błąd pobierania");

                if (!retry)
                    return false;
            }
        }
    }
}
