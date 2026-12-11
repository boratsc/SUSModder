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

    private sealed class ProgressReporter : IProgressReporter
    {
        public void Report(int percent, string? message = null) { }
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
    public async Task Fallback_ArchiveHashMatchesHeader_ReturnsSuccess()
    {
        var archiveBytes = CreateSevenZip();
        var sha = Sha256Verifier.ComputeHex(archiveBytes);
        using var server = new SingleResponseHttpServer(
            archiveBytes,
            "/downloads/vanilla/test",
            new[] { new KeyValuePair<string, string>("X-SUSModder-SHA256", sha) });
        var target = Path.Combine(_root, "target");
        var log = new RecordingDiagnosticsOutput();

        var result = await InvokeFallbackAsync("test", CancellationToken.None, new ModManagerUserCallbacks(), target: target, apiBaseUrl: ApiBaseUrlOf(server.Url), log: log);

        Assert.True(result.Success, Failure(result, log));
        Assert.Equal(archiveBytes.Length, new FileInfo(ArchivePath("test")).Length);
        Assert.Equal(new string('a', 2000), File.ReadAllText(Path.Combine(target, "f0.txt")));
        // Dyskryminator: archiwum zostało zweryfikowane i nie zostało usunięte jako błąd rozpakowywania.
        Assert.True(File.Exists(ArchivePath("test")), "Zgodne z SHA archiwum nie może być kasowane.");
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

        var result = await InvokeFallbackAsync("test", CancellationToken.None, callbacks, target: target, apiBaseUrl: ApiBaseUrlOf(server.Url));

        Assert.False(result.Success);
        Assert.False(File.Exists(ArchivePath("test")), "Plik z niezgodnym SHA musi być usunięty.");
        Assert.False(File.Exists(Path.Combine(target, "f0.txt")), "Niezgodne archiwum nie może zostać rozpakowane.");
    }

    [Fact]
    public async Task Fallback_NoShaHeader_ReturnsSuccess()
    {
        // Serwer bez nagłówka (starsze API): brak twardego wymagania, stare zachowanie.
        var archiveBytes = CreateSevenZip();
        using var server = new SingleResponseHttpServer(archiveBytes, "/downloads/vanilla/test");
        var target = Path.Combine(_root, "target");

        var result = await InvokeFallbackAsync("test", CancellationToken.None, new ModManagerUserCallbacks(), target: target, apiBaseUrl: ApiBaseUrlOf(server.Url));

        Assert.True(result.Success, Failure(result, new RecordingDiagnosticsOutput()));
        Assert.True(File.Exists(Path.Combine(target, "f0.txt")), "Bez nagłówka archiwum ma się rozpakować jak dawniej.");
    }

    [Fact]
    public async Task Fallback_MalformedShaHeader_ReturnsSuccess()
    {
        // Śmieć zamiast heksa: nagłówek ignorowany, stare zachowanie.
        var archiveBytes = CreateSevenZip();
        using var server = new SingleResponseHttpServer(
            archiveBytes,
            "/downloads/vanilla/test",
            new[] { new KeyValuePair<string, string>("X-SUSModder-SHA256", "not-a-hash") });
        var target = Path.Combine(_root, "target");

        var result = await InvokeFallbackAsync("test", CancellationToken.None, new ModManagerUserCallbacks(), target: target, apiBaseUrl: ApiBaseUrlOf(server.Url));

        Assert.True(result.Success, Failure(result, new RecordingDiagnosticsOutput()));
        Assert.True(File.Exists(Path.Combine(target, "f0.txt")), "Zły format nagłówka nie może blokować instalacji.");
    }

    [Fact]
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
        cts.CancelAfter(TimeSpan.FromSeconds(2));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            InvokeFallbackAsync("test", cts.Token, callbacks, target: Path.Combine(_root, "target"), apiBaseUrl: stall.BaseUrl));

        Assert.Equal(0, prompts);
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
        IDiagnosticsOutput? log = null)
    {
        vanillaRoot ??= _root;
        target ??= Path.Combine(_root, "target");
        Directory.CreateDirectory(vanillaRoot);

        var provider = new SteamVanillaProvider(ConfigurationFor(apiBaseUrl));
        var extractedPath = VanillaCacheService.GetExtractedPath(vanillaRoot, storageVersion);
        var method = typeof(SteamVanillaProvider).GetMethod(
            "AcquireViaFallback7zAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var task = (Task<VanillaAcquireResult>)method.Invoke(provider, new object?[]
        {
            storageVersion, storageVersion, vanillaRoot, extractedPath, target, null,
            new ProgressReporter(), log ?? new NullDiagnosticsOutput(), callbacks, ct
        })!;

        return await task;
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
