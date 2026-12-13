using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Tests.Storage;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.GameIntegration;

/// <summary>
/// Równoległy fallback 7z: każda operacja pisze do prywatnego pliku, a wspólne archiwum jest
/// publikowane dopiero po ukończeniu i weryfikacji SHA-256, bez nadpisywania i bez usuwania.
/// Tylko katalogi tymczasowe i lokalny serwer HTTP — żadnych prawdziwych instalacji.
/// </summary>
public sealed class SteamVanillaProviderDownloadIsolationTests : IDisposable
{
    private const string DownloadPath = "/downloads/vanilla/test";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));

    private string Archive => VanillaCacheService.GetArchivePath(_root, "test");

    [Fact]
    public async Task Fallback_ExistingForeignArchive_IsNeverDeletedOnExtractionError()
    {
        Directory.CreateDirectory(_root);
        var foreign = new byte[1000];
        Random.Shared.NextBytes(foreign);
        File.WriteAllBytes(Archive, foreign);
        var prompts = 0;
        var callbacks = new ModManagerUserCallbacks
        {
            ConfirmAsync = (_, _) => { prompts++; return Task.FromResult(false); }
        };

        var (result, log) = await InvokeAsync(callbacks);

        Assert.False(result.Success);
        Assert.Equal(1, prompts);
        // Dyskryminator: archiwum obcej operacji nie może zniknąć ani zostać zmienione.
        Assert.Equal(foreign, File.ReadAllBytes(Archive));
        Assert.Contains(log.Messages, m => m.Contains("Błąd rozpakowywania 7z", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Fallback_CancelDuringDownload_LeavesNoPartialTempOrSharedArchive()
    {
        Directory.CreateDirectory(_root);
        using var stall = new StallAfterBytesServer(100);
        using var cts = new CancellationTokenSource();
        cts.CancelAfter(TimeSpan.FromSeconds(2));
        var provider = new SteamVanillaProvider(ConfigurationFor(stall.BaseUrl));

        // Anulowanie w trakcie pobierania nie może pozostawić częściowego pliku (prywatnego ani wspólnego).
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InvokeAsync(new ModManagerUserCallbacks(), cts.Token, stall.BaseUrl, provider));

        Assert.False(File.Exists(Archive), "Częściowe pobranie nie może stać się wspólnym archiwum.");
        Assert.Empty(Directory.GetFiles(_root, "*.download", SearchOption.TopDirectoryOnly));
    }

    [Fact]
    public async Task Fallback_TwoParallelDownloads_PublishOnce_AndLoserNeverDeletesWinner()
    {
        var archiveBytes = CreateSevenZip();
        var sha = Sha256Verifier.ComputeHex(archiveBytes);
        // Osobny jednorazowy serwer na operację: brak wspólnego gniazda i deterministyczna odpowiedź.
        using var serverA = new SingleResponseHttpServer(
            archiveBytes, DownloadPath, new[] { new KeyValuePair<string, string>("X-SUSModder-SHA256", sha) });
        using var serverB = new SingleResponseHttpServer(
            archiveBytes, DownloadPath, new[] { new KeyValuePair<string, string>("X-SUSModder-SHA256", sha) });
        using var extractionGate = new ManualResetEventSlim(false);
        var started = 0;

        SteamVanillaProvider ProviderFor(string baseUrl)
        {
            var provider = new SteamVanillaProvider(ConfigurationFor(ApiBaseUrlOf(baseUrl)));
            provider.ExtractForTests = async (_, payload, _, _, _) =>
            {
                if (Interlocked.Increment(ref started) == 2)
                    extractionGate.Set();

                // Obie operacje czekają, aż równoległa rozpocznie pracę — deterministyczne współbieżne rozpakowanie.
                await Task.Run(() => extractionGate.Wait(TimeSpan.FromSeconds(20)));
                // Pusty payload: cache nie powstaje, więc sprzątanie archiwum nie zaciera wyniku publikacji.
                Directory.CreateDirectory(payload);
            };
            return provider;
        }

        var first = InvokeAsync(new ModManagerUserCallbacks(), CancellationToken.None, ApiBaseUrlOf(serverA.Url), ProviderFor(serverA.Url));
        var second = InvokeAsync(new ModManagerUserCallbacks(), CancellationToken.None, ApiBaseUrlOf(serverB.Url), ProviderFor(serverB.Url));
        var results = await Task.WhenAll(first, second);

        // Payload nie jest publikowany, więc operacje kończą się porażką, ale pobieranie i publikacja
        // archiwum muszą się udać dokładnie raz — zwycięzcą jest treść serwera, nikt jej nie nadpisał.
        var diagnostics = $"{Failure(results[0].Result, results[0].Log)}{Environment.NewLine}{Failure(results[1].Result, results[1].Log)}";
        Assert.False(results[0].Result.Success, diagnostics);
        Assert.False(results[1].Result.Success, diagnostics);
        Assert.True(File.Exists(Archive), $"Archiwum zniknęło.{Environment.NewLine}{diagnostics}");
        Assert.Equal(sha, Sha256Verifier.ComputeHex(File.ReadAllBytes(Archive)));
        Assert.Empty(Directory.GetFiles(_root, "*.download", SearchOption.TopDirectoryOnly));
    }

    [Fact]
    public async Task Fallback_CancelBeforeArchivePublish_DoesNotPublish()
    {
        var archiveBytes = CreateSevenZip();
        using var server = new SingleResponseHttpServer(archiveBytes, DownloadPath);
        using var cts = new CancellationTokenSource();
        var provider = new SteamVanillaProvider(ConfigurationFor(ApiBaseUrlOf(server.Url)));
        provider.BeforeArchivePublishForTests = _ => cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InvokeAsync(new ModManagerUserCallbacks(), cts.Token, ApiBaseUrlOf(server.Url), provider));
        Assert.False(File.Exists(Archive));
    }

    [Fact]
    public async Task Fallback_DownloadPublishCollidesWithWinner_KeepsWinnerBytes()
    {
        var archiveBytes = CreateSevenZip();
        var sha = Sha256Verifier.ComputeHex(archiveBytes);
        using var server = new SingleResponseHttpServer(
            archiveBytes, DownloadPath, new[] { new KeyValuePair<string, string>("X-SUSModder-SHA256", sha) });
        var provider = new SteamVanillaProvider(ConfigurationFor(ApiBaseUrlOf(server.Url)));
        // Świeże, kompletne pobranie (nagłówkowy hash zgodny) zapisane tymczasowo — padnie tylko publikacja.
        var own = CreateSevenZip();
        var ownSha = Sha256Verifier.ComputeHex(own);
        provider.DownloadArchiveForTests = (tempPath, _) =>
        {
            File.WriteAllBytes(tempPath, own);
            return Task.FromResult<string?>(ownSha);
        };
        var extractionSources = new List<string>();
        var extractionHashes = new List<string>();
        var foreign = new byte[1000];
        Random.Shared.NextBytes(foreign);
        foreign[0] = 0x00;

        // Równoległa operacja wygrywa publikację tuż przed publikacją pobrania tego testu.
        provider.BeforeArchivePublishForTests = _ => File.WriteAllBytes(Archive, foreign);
        provider.ExtractForTests = (source, payload, _, _, _) =>
        {
            extractionSources.Add(source);
            extractionHashes.Add(Sha256Verifier.ComputeHex(File.ReadAllBytes(source)));
            Directory.CreateDirectory(payload);
            return Task.CompletedTask;
        };

        var (result, log) = await InvokeAsync(new ModManagerUserCallbacks(), CancellationToken.None, ApiBaseUrlOf(server.Url), provider);

        var diagnostics = Failure(result, log);
        Assert.True(File.Exists(Archive), $"Archiwum zniknęło.{Environment.NewLine}{diagnostics}");
        Assert.False(result.Success, diagnostics);
        Assert.Contains(log.Messages, m => m.Contains("Równoległe pobranie opublikowało archiwum", StringComparison.Ordinal));
        // Publikacja przegrała, więc źródłem rozpakowania jest własne zweryfikowane pobranie, nie zwycięzca.
        Assert.Equal(ownSha, Assert.Single(extractionHashes));
        Assert.NotEqual(Archive, Assert.Single(extractionSources));
        Assert.Equal(foreign, File.ReadAllBytes(Archive));
        Assert.Empty(Directory.GetFiles(_root, "*.download", SearchOption.TopDirectoryOnly));
    }

    [Fact(Timeout = 60000)]
    public async Task Fallback_RetryAfterExtractionError_UsesFreshDownloadWithoutOverwritingExistingArchive()
    {
        Directory.CreateDirectory(_root);
        var original = new byte[1000];
        Random.Shared.NextBytes(original);
        original[0] = 0x00;
        File.WriteAllBytes(Archive, original);
        var fresh = CreateSevenZip();
        Random.Shared.NextBytes(fresh);
        Assert.True(fresh.Length >= 1000);
        using var server = new SingleResponseHttpServer(fresh, DownloadPath);
        var provider = new SteamVanillaProvider(ConfigurationFor(ApiBaseUrlOf(server.Url)));        // Własna treść pobrania: publikacja musi przegrać z istniejącym plikiem, ale bajty
        // własnego zweryfikowanego pobrania nadal trafiają do rozpakowania.
        var own = new byte[1500];
        Random.Shared.NextBytes(own);
        var ownSha = Sha256Verifier.ComputeHex(own);
        provider.DownloadArchiveForTests = (tempPath, _) =>
        {
            File.WriteAllBytes(tempPath, own);
            return Task.FromResult<string?>(ownSha);
        };

        var prompts = 0;
        var callbacks = new ModManagerUserCallbacks
        {
            ConfirmAsync = (_, _) => { prompts++; return Task.FromResult(true); }
        };

        var attempts = 0;
        // Wywołanie produkcyjne honoruje anulowanie przed rozpakowaniem; szew testowy tylko je rejestruje.
        var extractionToken = CancellationToken.None;
        provider.ExtractForTests = (source, payload, _, _, ct) =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
                throw new InvalidOperationException("symulowany błąd rozpakowywania");

            // Druga próba musi dostać ukończone, zweryfikowane pobranie tej operacji — nie stare archiwum —
            // i otrzymać nieanulowany token; kontrolę przed rozpakowaniem honoruje też szew.
            Assert.NotEqual(Archive, source);
            Assert.Equal(ownSha, Sha256Verifier.ComputeHex(File.ReadAllBytes(source)));
            extractionToken = ct;
            FillGame(payload);
            return Task.CompletedTask;
        };

        var (result, log) = await InvokeAsync(callbacks, TestContext.Current.CancellationToken, ApiBaseUrlOf(server.Url), provider);

        var diagnostics = Failure(result, log);
        Assert.False(extractionToken.IsCancellationRequested);
        Assert.True(result.Success, diagnostics);
        Assert.Equal(VanillaAcquireSource.Fallback7z, result.Source);
        Assert.Equal(1, prompts);
        Assert.Equal(2, attempts);
        Assert.Contains(log.Messages, m => m.Contains("rozpakowuję własne zweryfikowane pobranie", StringComparison.Ordinal));
        // Dyskryminator: istniejące archiwum zostaje nietknięte (ani usunięte, ani nadpisane).
        Assert.Equal(original, File.ReadAllBytes(Archive));
        Assert.Empty(Directory.GetFiles(_root, "*.download", SearchOption.TopDirectoryOnly));
    }

    [Fact(Timeout = 60000)]
    public async Task Fallback_TwoParallelRetries_OnOneInstance_StayIsolated()
    {
        var rootA = Path.Combine(_root, "A");
        var rootB = Path.Combine(_root, "B");
        Directory.CreateDirectory(Path.GetDirectoryName(VanillaCacheService.GetArchivePath(rootA, "a"))!);
        Directory.CreateDirectory(Path.GetDirectoryName(VanillaCacheService.GetArchivePath(rootB, "b"))!);

        var initialA = new byte[1200];
        Random.Shared.NextBytes(initialA);
        var initialB = new byte[1400];
        Random.Shared.NextBytes(initialB);
        File.WriteAllBytes(VanillaCacheService.GetArchivePath(rootA, "a"), initialA);
        File.WriteAllBytes(VanillaCacheService.GetArchivePath(rootB, "b"), initialB);

        var freshA = CreateSevenZip();
        var freshB = CreateSevenZip();
        Assert.NotEqual(Sha256Verifier.ComputeHex(freshA), Sha256Verifier.ComputeHex(freshB));

        // Jedna instancja providera obsługuje obie operacje — wspólny jest tylko kod, nie ścieżki.
        var provider = new SteamVanillaProvider(ConfigurationFor(null));
        // Realne nakładanie: każda pierwsza ekstrakcja odsłania się i czeka, aż druga też jest w środku.
        // Bez drugiej strony czekanie kończy się po 30 s błędem — test nigdy nie przechodzi na fałszywym szwie.
        var bothInside = new CountdownEvent(2);
        var firstsEntered = 0;
        var extractionSources = new System.Collections.Concurrent.ConcurrentBag<string>();
        var retryBytesError = new System.Collections.Concurrent.ConcurrentQueue<string>();
        provider.ExtractForTests = async (source, payload, _, _, _) =>
        {
            extractionSources.Add(source);
            if (Interlocked.Increment(ref firstsEntered) <= 2)
            {
                bothInside.Signal();
                // Czekanie blokuje wątek roboczy operacji, więc obie są w ekstrakcji jednocześnie.
                // Wynik zapisujemy zamiast rzucać: wyjątek w lambdzie szwu zostałby w produkcji połknięty.
                if (!await Task.Run(() => bothInside.Wait(TimeSpan.FromSeconds(30))))
                    retryBytesError.Enqueue("Druga operacja nie weszła do rozpakowania równolegle.");
                throw new InvalidOperationException("symulowany błąd rozpakowywania");
            }

            // Retry musi rozpakować świeże bajty właściwej operacji, nie drugiej ani starej. Błąd zapisujemy
            // na głównym wątku: wyjątek w lambdzie szwu byłby w produkcji logowany jako błąd rozpakowywania.
            var hash = Sha256Verifier.ComputeHex(File.ReadAllBytes(source));
            var expected = source.Contains(rootA, StringComparison.OrdinalIgnoreCase) ? freshA : freshB;
            if (hash != Sha256Verifier.ComputeHex(expected))
                retryBytesError.Enqueue($"Retry rozpakował nieświeże lub mieszane bajty: {source}");
            FillGame(payload);
        };
        // Oba retry publikują własne pobranie, ale publikacja nigdy nie nadpisuje początkowego archiwum,
        // więc oba są kolizją i rozpakowują własne prywatne pobranie. Świeże bajty wybieramy po katalogu.
        provider.DownloadArchiveForTests = (tempPath, _) =>
        {
            var bytes = tempPath.Contains(rootA, StringComparison.OrdinalIgnoreCase) ? freshA : freshB;
            File.WriteAllBytes(tempPath, bytes);
            return Task.FromResult<string?>(Sha256Verifier.ComputeHex(bytes));
        };

        var retriesReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prompts = 0;
        var callbacks = new ModManagerUserCallbacks
        {
            ConfirmAsync = async (_, _) =>
            {
                if (Interlocked.Increment(ref prompts) == 2)
                    retriesReady.TrySetResult();
                await retriesReady.Task.WaitAsync(TimeSpan.FromSeconds(30));
                return true;
            }
        };

        // Osobne wątki: wywołanie refleksyjne jest synchroniczne do pierwszego await, więc
        // bez tego druga operacja zaczyna się dopiero po zakończeniu pierwszej.
        var first = Task.Run(() => InvokeAsync(callbacks, TestContext.Current.CancellationToken, null, provider, rootA, "a"));
        var second = Task.Run(() => InvokeAsync(callbacks, TestContext.Current.CancellationToken, null, provider, rootB, "b"));
        var results = await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(45));

        var diagnostics = $"{Failure(results[0].Result, results[0].Log)}{Environment.NewLine}{Failure(results[1].Result, results[1].Log)}";
        Assert.True(results[0].Result.Success, diagnostics);
        Assert.True(results[1].Result.Success, diagnostics);
        // Świeże bajty muszą pasować do właściwej operacji (błąd sprawdzany tutaj, nie w lambdzie szwu).
        Assert.Empty(retryBytesError);
        // Dokładnie dwie pierwsze ekstrakcje (po jednej na operację) i dwie retry — po jednej na operację.
        var extractions = extractionSources.ToArray();
        Assert.Equal(4, extractions.Length);
        Assert.Single(extractions, s => s.EndsWith("a.7z", StringComparison.OrdinalIgnoreCase) && !s.Contains(".download"));
        Assert.Single(extractions, s => s.EndsWith("b.7z", StringComparison.OrdinalIgnoreCase) && !s.Contains(".download"));
        Assert.Single(extractions, s => s.Contains(rootA, StringComparison.OrdinalIgnoreCase) && s.Contains(".download"));
        Assert.Single(extractions, s => s.Contains(rootB, StringComparison.OrdinalIgnoreCase) && s.Contains(".download"));
        Assert.Equal(2, Volatile.Read(ref prompts));
        // Każda operacja utworzyła własny szkielet gry w cache.
        Assert.True(File.Exists(Path.Combine(VanillaCacheService.GetExtractedPath(rootA, "a"), "Among Us.exe")), diagnostics);
        Assert.True(File.Exists(Path.Combine(VanillaCacheService.GetExtractedPath(rootB, "b"), "Among Us.exe")), diagnostics);
        // Początkowe archiwa nietknięte przez rozpakowanie ani publikację świeżych pobrań.
        Assert.Equal(initialA, File.ReadAllBytes(VanillaCacheService.GetArchivePath(rootA, "a")));
        Assert.Equal(initialB, File.ReadAllBytes(VanillaCacheService.GetArchivePath(rootB, "b")));
    }

    private async Task<(VanillaAcquireResult Result, RecordingDiagnosticsOutput Log)> InvokeAsync(
        ModManagerUserCallbacks callbacks,
        CancellationToken ct = default,
        string? apiBaseUrl = null,
        SteamVanillaProvider? provider = null,
        string? vanillaRoot = null,
        string storageVersion = "test")
    {
        // Pobieranie kick-offu testu kolizji: archivePath musi nie istnieć w momencie startu dwóch operacji,
        // więc katalogi wspólne zakładamy wcześniej tam, gdzie to potrzebne.
        provider ??= new SteamVanillaProvider(ConfigurationFor(apiBaseUrl));
        var root = vanillaRoot ?? _root;
        var log = new RecordingDiagnosticsOutput();
        var target = Path.Combine(_root, Guid.NewGuid().ToString("N"), "target");
        var method = typeof(SteamVanillaProvider).GetMethod(
            "AcquireViaFallback7zAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var task = (Task<VanillaAcquireResult>)method.Invoke(provider, new object?[]
        {
            "test", storageVersion, root, VanillaCacheService.GetExtractedPath(root, storageVersion), target, null,
            new ProgressReporter(), log, callbacks, ct, null
        })!;

        return (await task, log);
    }

    /// <summary>Wywołuje core rozpakowania z przeoczonym hashem operacji — bez sieci i bez DD.</summary>
    private async Task<(VanillaAcquireResult Result, RecordingDiagnosticsOutput Log)> InvokeFallbackCoreAsync(
        SteamVanillaProvider provider,
        byte[] archiveBytes,
        string? failedHash,
        SteamManifestInfo manifest)
    {
        Directory.CreateDirectory(_root);
        var storage = manifest.ManifestId;
        var archive = VanillaCacheService.GetArchivePath(_root, storage);
        File.WriteAllBytes(archive, archiveBytes);
        var log = new RecordingDiagnosticsOutput();
        var method = typeof(SteamVanillaProvider).GetMethod(
            "ExtractAndPublishFallbackCoreAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var task = (Task<VanillaAcquireResult>)method.Invoke(provider, new object?[]
        {
            "test", storage, _root, VanillaCacheService.GetExtractedPath(_root, storage),
            Path.Combine(_root, "target-" + storage), archive, failedHash, manifest,
            new ProgressReporter(), log, new ModManagerUserCallbacks(), CancellationToken.None
        })!;

        return (await task, log);
    }

    private static void FillGame(string directory)
    {
        Directory.CreateDirectory(Path.Combine(directory, "Among Us_Data"));
        File.WriteAllText(Path.Combine(directory, "Among Us.exe"), "game");
    }

    private static string Failure(VanillaAcquireResult result, RecordingDiagnosticsOutput log) =>
        $"{result.ErrorMessage}{Environment.NewLine}{string.Join(Environment.NewLine, log.Messages)}";

    private static string ApiBaseUrlOf(string url) =>
        url[..url.LastIndexOf(DownloadPath, StringComparison.Ordinal)];

    private static IConfiguration ConfigurationFor(string? apiBaseUrl) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Configuration:ApiV2BaseUrl"] = apiBaseUrl ?? "http://127.0.0.1:1/api/v2"
            })
            .Build();

    /// <summary>Prawdziwe archiwum 7z (>= 1000 B) — kontrola rozmiaru providera.</summary>
    private static byte[] CreateSevenZip()
    {
        using var ms = new MemoryStream();
        using (var writer = SharpCompress.Writers.WriterFactory.OpenWriter(
                   ms, SharpCompress.Common.ArchiveType.SevenZip,
                   new SharpCompress.Writers.WriterOptions(SharpCompress.Common.CompressionType.LZMA)))
        {
            for (var i = 0; i < 40; i++)
            {
                using var payload = new MemoryStream(Encoding.UTF8.GetBytes(new string((char)('a' + i % 26), 2000)));
                writer.Write($"f{i}.txt", payload, DateTime.UtcNow);
            }
        }

        return ms.ToArray();
    }

    /// <summary>Serwer HTTP: nagłówki + N bajtów treści, potem cisza aż do dispose.</summary>
    private sealed class StallAfterBytesServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _serverTask;
        private readonly int _bytes;

        public StallAfterBytesServer(int bytes)
        {
            _bytes = bytes;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = $"http://127.0.0.1:{port}";
            _serverTask = Task.Run(ServeAsync);
        }

        public string BaseUrl { get; }

        private async Task ServeAsync()
        {
            try
            {
                using var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                await using var stream = client.GetStream();
                var buffer = new byte[4096];
                _ = await stream.ReadAsync(buffer, _cts.Token);
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: application/octet-stream\r\n" +
                    "Content-Length: 100000\r\n" +
                    "Connection: close\r\n\r\n"), _cts.Token);
                await stream.WriteAsync(new byte[_bytes], _cts.Token);
                await Task.Delay(Timeout.Infinite, _cts.Token);
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try { _serverTask.Wait(TimeSpan.FromSeconds(5)); } catch { }
            _cts.Dispose();
        }
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (Exception ex)
        {
            // Porzucony staging/pliki z równoległych operacji mogą być chwilę zajęte — nie wywracaj sprzątania.
            System.Diagnostics.Debug.WriteLine($"[SteamVanillaProviderDownloadIsolationTests] Sprzątanie: {ex.Message}");
        }
    }

    private sealed class ProgressReporter : IProgressReporter
    {
        public void Report(int percent, string? message = null) { }
    }
}
