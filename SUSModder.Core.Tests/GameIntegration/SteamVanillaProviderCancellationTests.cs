using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using SharpCompress.Common;
using SharpCompress.Writers;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.GameIntegration;

/// <summary>
/// Część Steam zadania SUS-29: anulowanie musi propagować się zamiast zamieniać w prompt
/// retry/fallback, a archiwum 7z ma być weryfikowane po SHA-256 z nagłówka odpowiedzi.
/// Tylko katalogi tymczasowe — żadnych prawdziwych instalacji.
/// </summary>
public sealed class SteamVanillaProviderCancellationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));

    private sealed class ProgressReporter(Action<int, string?>? onReport = null) : IProgressReporter
    {
        public void Report(int percent, string? message = null) => onReport?.Invoke(percent, message);
    }

    [Fact]
    public async Task Fallback_PreCanceledWithoutArchive_ThrowsCancellation_WithoutPrompts()
    {
        var prompts = 0;
        var callbacks = new ModManagerUserCallbacks
        {
            ConfirmAsync = (_, _) => { prompts++; return Task.FromResult(true); }
        };

        var task = InvokeFallbackAsync("2026.9.29", PreCanceled(), callbacks);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(0, prompts);
        Assert.Empty(Directory.GetFiles(_root, "*.7z"));
    }

    [Fact]
    public async Task Fallback_PreCanceledWithArchive_ThrowsCancellation_PreservesArchive_WithoutPrompts()
    {
        var archive = ArchivePath("test");
        Directory.CreateDirectory(Path.GetDirectoryName(archive)!);
        File.WriteAllBytes(archive, new byte[1000]);
        var prompts = 0;
        var callbacks = new ModManagerUserCallbacks
        {
            ConfirmAsync = (_, _) => { prompts++; return Task.FromResult(true); }
        };

        // Brak poprawnego cache rozpakowania — provider musiałby rozpakować archiwum, ale ct jest anulowane.
        var task = InvokeFallbackAsync("test", PreCanceled(), callbacks);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        Assert.Equal(0, prompts);
        Assert.True(File.Exists(archive), "Archiwum nie może być kasowane przy anulowaniu.");
        Assert.Equal(1000, new FileInfo(archive).Length);
    }

    [Fact]
    public async Task Fallback_InterruptedExtraction_MustNotReusePartialCacheOrDeleteArchive()
    {
        var archive = ArchivePath("test");
        Directory.CreateDirectory(_root);
        File.WriteAllBytes(archive, new byte[1000]);
        using var cts = new CancellationTokenSource();
        var provider = new SteamVanillaProvider(ConfigurationFor(null));
        provider.ExtractForTests = (_, path, _, _, token) =>
        {
            Directory.CreateDirectory(Path.Combine(path, "Among Us_Data"));
            File.WriteAllText(Path.Combine(path, "Among Us.exe"), "partial");
            cts.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InvokeFallbackAsync("test", cts.Token, new ModManagerUserCallbacks(), provider: provider));

        var cache = new VanillaCacheService();
        var extracted = VanillaCacheService.GetExtractedPath(_root, "test");
        Assert.False(cache.IsValidExtractedCache(extracted));
        Assert.False(Directory.Exists(extracted), "Częściowe rozpakowanie nie może pojawić się jako cache.");
        Assert.False(cache.TryDeleteArchiveWhenExtractedCacheValid(_root, "test"));
        Assert.True(File.Exists(archive));

        // Ponowienie po anulowaniu nie jest cache hit: musi rozpakować od zera z zachowanego archiwum.
        var extractions = 0;
        var retryProvider = new SteamVanillaProvider(ConfigurationFor(null));
        retryProvider.ExtractForTests = (_, path, _, _, _) =>
        {
            extractions++;
            Directory.CreateDirectory(Path.Combine(path, "Among Us_Data"));
            File.WriteAllText(Path.Combine(path, "Among Us.exe"), "game");
            return Task.CompletedTask;
        };

        var retry = await InvokeFallbackAsync(
            "test", CancellationToken.None, new ModManagerUserCallbacks(),
            target: Path.Combine(_root, "retry-target"), provider: retryProvider);

        Assert.True(retry.Success, retry.ErrorMessage);
        Assert.Equal(1, extractions);
        Assert.Equal("game", File.ReadAllText(Path.Combine(_root, "retry-target", "Among Us.exe")));
        Assert.True(cache.IsValidExtractedCache(extracted));
    }

    [Fact]
    public async Task Fallback_ArchiveHashMatchesHeader_VerifiesArchiveAndDoesNotDeleteIt()
    {
        var archiveBytes = CreateSevenZip();
        var sha = Sha256Verifier.ComputeHex(archiveBytes);
        using var server = new SingleResponseHttpServer(
            archiveBytes,
            "/downloads/vanilla/test",
            new[] { new KeyValuePair<string, string>("X-SUSModder-SHA256", sha) });
        var target = Path.Combine(_root, "target");
        var log = new RecordingDiagnosticsOutput();
        var extracted = new List<(string Source, string Hash)>();

        var result = await InvokeFallbackAsync("test", CancellationToken.None, new ModManagerUserCallbacks(), target: target, log: log,
            provider: RecordingProvider(ApiBaseUrlOf(server.Url), extracted));

        // Dyskryminator: zweryfikowane archiwum faktycznie trafia do ekstraktora i instalacja się udaje.
        Assert.True(result.Success, Failure(result, log));
        var (source, hash) = Assert.Single(extracted);
        Assert.Equal(ArchivePath("test"), source);
        Assert.Equal(sha, hash);
        Assert.Equal("game", File.ReadAllText(Path.Combine(target, "Among Us.exe")));
        Assert.Contains(log.Messages, m => m.Contains("SHA256 archiwum 7z OK", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Fallback_ArchiveHashMismatch_ReturnsFailureAndDeletesArchive()
    {
        var archiveBytes = CreateSevenZip();
        var wrongSha = new string('0', 64);
        using var server = new SingleResponseHttpServer(
            archiveBytes,
            "/downloads/vanilla/test",
            new[] { new KeyValuePair<string, string>("X-SUSModder-SHA256", wrongSha) });
        var target = Path.Combine(_root, "target");

        // Zły hash = uszkodzony plik: oczekujemy porażki; ponowienie jest pytaniem (tu odmowa), więc brak pętli.
        var callbacks = new ModManagerUserCallbacks
        {
            ConfirmAsync = (_, _) => Task.FromResult(false)
        };

        var extracted = new List<(string Source, string Hash)>();
        var result = await InvokeFallbackAsync("test", CancellationToken.None, callbacks, target: target,
            provider: RecordingProvider(ApiBaseUrlOf(server.Url), extracted));

        Assert.False(result.Success);
        // UI mapuje kod na Security.DownloadHashMismatch zamiast ogólnego błędu pobierania.
        Assert.Equal(DownloadVerificationCodes.HashMismatch, result.ErrorCode);
        Assert.False(File.Exists(ArchivePath("test")), "Plik z niezgodnym SHA musi być usunięty.");
        Assert.Empty(extracted);
        Assert.False(Directory.Exists(target), "Niezgodne archiwum nie może zostać rozpakowane.");
    }

    [Fact]
    public async Task Fallback_NoShaHeader_ReturnsSuccess()
    {
        // Serwer bez nagłówka (starsze API): brak twardego wymagania, stare zachowanie.
        var archiveBytes = CreateSevenZip();
        using var server = new SingleResponseHttpServer(archiveBytes, "/downloads/vanilla/test");
        var target = Path.Combine(_root, "target");

        var extracted = new List<(string Source, string Hash)>();
        var result = await InvokeFallbackAsync("test", CancellationToken.None, new ModManagerUserCallbacks(), target: target,
            provider: RecordingProvider(ApiBaseUrlOf(server.Url), extracted));

        // Brak nagłówka SHA nie blokuje pobrania ani rozpakowania — bajty serwera trafiają do ekstraktora.
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(Sha256Verifier.ComputeHex(archiveBytes), Assert.Single(extracted).Hash);
        Assert.Equal("game", File.ReadAllText(Path.Combine(target, "Among Us.exe")));
    }

    [Fact]
    public async Task Fallback_MalformedShaHeader_IgnoresHeaderAndProceeds()
    {
        // Śmieć zamiast heksa: nagłówek ignorowany, archiwum przechodzi jak bez nagłówka.
        var archiveBytes = CreateSevenZip();
        using var server = new SingleResponseHttpServer(
            archiveBytes,
            "/downloads/vanilla/test",
            new[] { new KeyValuePair<string, string>("X-SUSModder-SHA256", "not-a-hash") });
        var target = Path.Combine(_root, "target");

        var extracted = new List<(string Source, string Hash)>();
        var result = await InvokeFallbackAsync("test", CancellationToken.None, new ModManagerUserCallbacks(), target: target,
            provider: RecordingProvider(ApiBaseUrlOf(server.Url), extracted));

        // Zły format nagłówka nie blokuje rozpakowania — bajty serwera trafiają do ekstraktora.
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(Sha256Verifier.ComputeHex(archiveBytes), Assert.Single(extracted).Hash);
        Assert.Equal("game", File.ReadAllText(Path.Combine(target, "Among Us.exe")));
    }

    [Fact(Timeout = 30000)]
    public async Task Fallback_CancelDuringDownload_DeletesPartialFile_WithoutPrompts()
    {
        // Serwer wysyła nagłówki + 100 B i staje: plik częściowy powstaje, anulowanie ma go sprzątnąć,
        // żeby kolejna próba pobrała od zera zamiast utknąć na kontroli rozmiaru.
        using var stall = new StallAfterBytesServer(100);
        var prompts = 0;
        var callbacks = new ModManagerUserCallbacks
        {
            ConfirmAsync = (_, _) => { prompts++; return Task.FromResult(true); }
        };
        using var cts = new CancellationTokenSource();
        // Anulujemy po zapisie pierwszych bajtów; gdy zapis nie ruszy, limit czasu testu go obleje.
        var partialWritten = false;
        var progress = new ProgressReporter((_, message) =>
        {
            if (message == "ModOperations.Vanilla.Progress.Downloading7z")
            {
                partialWritten = true;
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InvokeFallbackAsync("test", cts.Token, callbacks, target: Path.Combine(_root, "target"), apiBaseUrl: stall.BaseUrl, progress: progress));

        Assert.True(partialWritten, "Anulowanie musi nastąpić po zapisie części pliku.");
        Assert.Equal(0, prompts);
        Assert.Empty(Directory.GetFiles(_root, "*.download", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(_root, "*.7z", SearchOption.AllDirectories));
    }

    /// <summary>Serwer HTTP: pełne nagłówki + N bajtów treści, potem cisza aż do dispose.</summary>
    private sealed class StallAfterBytesServer : IDisposable
    {
        private readonly System.Net.Sockets.TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _serverTask;
        private readonly int _bytes;

        public StallAfterBytesServer(int bytes)
        {
            _bytes = bytes;
            _listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;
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
                var headers = System.Text.Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: application/octet-stream\r\n" +
                    "Content-Length: 100000\r\n" +
                    "Connection: close\r\n\r\n");
                await stream.WriteAsync(headers, _cts.Token);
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
    /// <summary>Prawdziwe archiwum 7z (>= 1000 B) — rozpakowanie dochodzi do etapu po weryfikacji SHA.</summary>
    private static byte[] CreateSevenZip()
    {
        using var ms = new MemoryStream();
        using (var writer = WriterFactory.OpenWriter(ms, ArchiveType.SevenZip, new WriterOptions(CompressionType.LZMA)))
        {
            // Kilkadziesiąt wpisów, bo jeden skompresowany wpis daje archiwum &lt; 1000 B (kontrola rozmiaru providera).
            for (var i = 0; i < 40; i++)
            {
                using var payload = new MemoryStream(
                    System.Text.Encoding.UTF8.GetBytes(new string((char)('a' + i % 26), 2000)));
                writer.Write($"f{i}.txt", payload, DateTime.UtcNow);
            }
        }

        return ms.ToArray();
    }

    private static CancellationToken PreCanceled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        return cts.Token;
    }

    /// <summary>
    /// Provider liczy adres z "Configuration:ApiV2BaseUrl"; podstawiamy bazę tak, by
    /// "/downloads/vanilla/{storageVersion}" trafiło w lokalny serwer (HttpClient bez zmian).
    /// </summary>
    private static IConfiguration ConfigurationFor(string? apiBaseUrl) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Configuration:ApiV2BaseUrl"] = apiBaseUrl ?? "http://127.0.0.1:1/api/v2"
            })
            .Build();

    private static string ApiBaseUrlOf(string url) =>
        url[..url.LastIndexOf("/downloads/vanilla/", StringComparison.Ordinal)];

    private async Task<VanillaAcquireResult> InvokeFallbackAsync(
        string storageVersion,
        CancellationToken ct,
        ModManagerUserCallbacks callbacks,
        string? vanillaRoot = null,
        string? target = null,
        string? apiBaseUrl = null,
        IDiagnosticsOutput? log = null,
        SteamVanillaProvider? provider = null,
        IProgressReporter? progress = null)
    {
        vanillaRoot ??= _root;
        target ??= Path.Combine(_root, "target");
        Directory.CreateDirectory(vanillaRoot);

        // Szew tylko dla testów potrzebujących własnego producenta (np. anulowanie w trakcie rozpakowania).
        provider ??= new SteamVanillaProvider(ConfigurationFor(apiBaseUrl));
        var extractedPath = VanillaCacheService.GetExtractedPath(vanillaRoot, storageVersion);
        var method = typeof(SteamVanillaProvider).GetMethod(
            "AcquireViaFallback7zAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var task = (Task<VanillaAcquireResult>)method.Invoke(provider, new object?[]
        {
            storageVersion, storageVersion, vanillaRoot, extractedPath, target, null,
            progress ?? new ProgressReporter(), log ?? new NullDiagnosticsOutput(), callbacks, ct, null, false
        })!;

        return await task;
    }

    /// <summary>Provider z ekstraktorem, który zapisuje źródło i SHA-256 wejścia oraz tworzy kompletną strukturę gry.</summary>
    private static SteamVanillaProvider RecordingProvider(string apiBaseUrl, List<(string Source, string Hash)> extracted)
    {
        var provider = new SteamVanillaProvider(ConfigurationFor(apiBaseUrl));
        provider.ExtractForTests = (source, payload, _, _, _) =>
        {
            extracted.Add((source, Sha256Verifier.ComputeHex(File.ReadAllBytes(source))));
            Directory.CreateDirectory(Path.Combine(payload, "Among Us_Data"));
            File.WriteAllText(Path.Combine(payload, "Among Us.exe"), "game");
            return Task.CompletedTask;
        };
        return provider;
    }

    private string ArchivePath(string storageVersion) =>
        VanillaCacheService.GetArchivePath(_root, storageVersion);

    private static string Failure(VanillaAcquireResult result, RecordingDiagnosticsOutput log) =>
        $"{result.ErrorMessage}{Environment.NewLine}{string.Join(Environment.NewLine, log.Messages)}";

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }
}
