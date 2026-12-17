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
    /// <summary>
    /// Publikuje ukończone, zweryfikowane pobranie pod wspólną ścieżkę bez nadpisywania. Nazwa pliku nie
    /// dowodzi własności, więc podmiana pliku w trakcie może sprawić, że zwycięzcą jest inna treść — wynik
    /// jest wtedy niepewny i zgłaszany jako błąd, a istniejący plik zawsze zostaje nietknięty.
    /// </summary>
    private static DownloadOutcome TryPublishDownload(string tempPath, string archivePath, IDiagnosticsOutput log)
    {
        try
        {
            MoveNoReplace(tempPath, archivePath);
            return DownloadOutcome.Published;
        }
        catch (Exception) when (File.Exists(archivePath) && File.Exists(tempPath))
        {
            // Kolizja: równoległa operacja opublikowała pierwsza. Nie usuwamy ani nie zmieniamy zwycięzcy.
            log.Write($"[Vanilla] Równoległe pobranie opublikowało archiwum — zostawiam istniejący plik: {archivePath}");
            return DownloadOutcome.LostPublication;
        }
        catch (Exception ex)
        {
            log.Write($"[Vanilla] Nie udało się opublikować archiwum 7z: {ex.Message}");
            return DownloadOutcome.Failed;
        }
    }

    /// <summary>
    /// Wynik pobrania. Tylko <see cref="LostPublication"/> pozwala rozpakować prywatny plik: pobranie
    /// ukończone i zweryfikowane, ale wspólną ścieżkę zajął już inny plik.
    /// </summary>
    private enum DownloadOutcome
    {
        /// <summary>Błąd pobrania, niezgodny SHA-256 albo odmowa ponowienia — nic nie rozpakowujemy.</summary>
        Failed,
        /// <summary>Niezgodny SHA-256: plik odrzucony, ponowienie nic nie da (osobny komunikat dla użytkownika).</summary>
        HashMismatch,
        Published,
        LostPublication
    }

    /// <summary>
    /// Pobiera archiwum do prywatnego pliku (<paramref name="tempPath"/>, zawsze świeżo tworzonego przez
    /// <c>CreateNew</c>) i publikuje go pod <paramref name="archivePath"/> dopiero po ukończeniu i weryfikacji SHA-256.
    /// Wspólne archiwum nie jest nadpisywane: przy kolizji wygrywa istniejący plik.
    /// </summary>
    private async Task<DownloadOutcome> DownloadArchiveAsync(
        string url,
        string apiBaseUrl,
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
                log.Write("[Vanilla] Niezgodny SHA256 archiwum 7z — odrzucam plik.");
                try { File.Delete(tempPath); } catch { }
                return DownloadOutcome.HashMismatch;
            }

            return PublishVerifiedDownload(tempPath, archivePath, log, ct);
        }

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
                // Token tylko do originu backendu przez HTTPS (ta sama bramka co w ModManager).
                if (ModDownloadOriginPolicy.AllowsDownloadToken(url, apiBaseUrl))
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
                            progress.Report(10 + pct * 35 / 100, CoreText.Get("ModOperations.Vanilla.Progress.Downloading7z"));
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
                        return DownloadOutcome.HashMismatch;
                    }

                    log.Write($"[Vanilla] SHA256 archiwum 7z OK: {actualHash}");
                }

                return PublishVerifiedDownload(tempPath, archivePath, log, ct);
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
                    return DownloadOutcome.Failed;

                var retry = await userCallbacks.ConfirmAsync(
                    CoreText.Get("ModOperations.Vanilla.Prompts.Download7zRetry"),
                    CoreText.Get("ModOperations.Install.Prompts.DownloadErrorTitle"));

                if (!retry)
                    return DownloadOutcome.Failed;
            }
        }
    }

    /// <summary>
    /// Przeniesienie bez nadpisywania, atomowe względem równoległego publikującego. Na Windows robi to
    /// <c>File.Move</c> (MoveFileEx bez REPLACE_EXISTING). Na Unix <c>File.Move</c> sprawdza cel i dopiero
    /// potem robi rename, więc dwa równoległe wywołania oba "wygrywają" — używamy link(), który zwraca EEXIST.
    /// </summary>
    private static void MoveNoReplace(string source, string destination)
    {
        if (OperatingSystem.IsWindows())
        {
            File.Move(source, destination, overwrite: false);
            return;
        }

        if (UnixLink(source, destination) != 0)
        {
            var errno = System.Runtime.InteropServices.Marshal.GetLastPInvokeError();
            if (File.Exists(destination))
                throw new IOException($"Plik docelowy już istnieje (errno {errno}): {destination}");

            // shortcut: system plików bez twardych dowiązań (np. exFAT) — wracamy do nieatomowego File.Move;
            // blokada międzyprocesowa, jeśli taki wolumin ma obsługiwać równoległe instalacje.
            File.Move(source, destination, overwrite: false);
            return;
        }

        // Publikacja już się udała; pozostały plik tymczasowy sprząta DeleteOwnDownloadTemp.
        try { File.Delete(source); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "link", SetLastError = true)]
    private static extern int UnixLink(string oldPath, string newPath);

    private DownloadOutcome PublishVerifiedDownload(string tempPath, string archivePath, IDiagnosticsOutput log, CancellationToken ct)
    {
        BeforeArchivePublishForTests?.Invoke(archivePath);
        ct.ThrowIfCancellationRequested();
        var outcome = TryPublishDownload(tempPath, archivePath, log);
        // Anulowanie w trakcie publikacji nie może zostać zgłoszone jako kolizja do rozpakowania.
        if (outcome == DownloadOutcome.LostPublication)
            ct.ThrowIfCancellationRequested();
        return outcome;
    }
    /// <summary>SHA-256 pliku albo <c>null</c> przy błędzie odczytu. Anulowanie zawsze propaguje.</summary>
    private static async Task<string?> TryGetFileHashAsync(string path, CancellationToken ct)
    {
        try
        {
            return File.Exists(path) ? await Sha256Verifier.ComputeFileHexAsync(path, ct) : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }
}
