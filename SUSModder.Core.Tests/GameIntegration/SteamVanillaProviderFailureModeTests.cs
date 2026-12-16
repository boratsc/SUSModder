using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.GameIntegration.Steam;
using SUSModder.Core.Models;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.GameIntegration;

/// <summary>
/// SUS-72: pobieranie vanilli ze Steam (fallback 7z przez prawdziwy HTTP na pętli zwrotnej oraz tor DepotDownloader
/// przez szwy testowe): zła suma, 404/500, brak sieci, brak miejsca, ponawianie i anulowanie. Nic nie dotyka
/// prawdziwego DepotDownloader, Steam ani katalogu gry: tylko katalog tymczasowy i lokalny serwer na porcie 0.
/// Scenariusze wspólne z <c>SteamVanillaProviderDownloadIsolationTests</c> (równoległość, kolizje publikacji) nie są powtarzane.
/// </summary>
public sealed class SteamVanillaProviderFailureModeTests : IDisposable
{
    private const string Version = "test";

    private readonly TempDirectory _temp = new("steam-failure");
    private string Root => _temp.Path;
    private string Archive => VanillaCacheService.GetArchivePath(Root, Version);
    private string Extracted => VanillaCacheService.GetExtractedPath(Root, Version);
    private string Target => Path.Combine(Root, "target");

    public void Dispose() => _temp.Dispose();

    // ---------- pomocnicze ----------

    private sealed record Reply(int Status, byte[] Body, string[]? Headers = null, int? DeclaredLength = null, bool Drop = false);

    /// <summary>Serwer na porcie 0, który odpowiada kolejnymi scenariuszami (jedno połączenie = jedna odpowiedź).</summary>
    private sealed class ScriptedServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Queue<Reply> _replies;
        private readonly Task _loop;
        private int _requests;

        public ScriptedServer(params Reply[] replies)
        {
            _replies = new Queue<Reply>(replies);
            _listener.Start();
            BaseUrl = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
            _loop = Task.Run(ServeAsync);
        }

        public string BaseUrl { get; }
        public int Requests => Volatile.Read(ref _requests);

        private async Task ServeAsync()
        {
            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    using var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                    await using var stream = client.GetStream();
                    var buffer = new byte[4096];
                    _ = await stream.ReadAsync(buffer, _cts.Token);
                    Interlocked.Increment(ref _requests);
                    var reply = _replies.Count > 0 ? _replies.Dequeue() : new Reply(503, []);
                    if (reply.Drop)
                        continue; // zamknięcie połączenia bez odpowiedzi

                    var head = new StringBuilder($"HTTP/1.1 {reply.Status} X\r\nContent-Type: application/octet-stream\r\n");
                    head.Append($"Content-Length: {reply.DeclaredLength ?? reply.Body.Length}\r\n");
                    foreach (var header in reply.Headers ?? [])
                        head.Append(header).Append("\r\n");
                    head.Append("Connection: close\r\n\r\n");
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), _cts.Token);
                    await stream.WriteAsync(reply.Body, _cts.Token);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException or IOException)
            {
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            try { _loop.Wait(TimeSpan.FromSeconds(2)); } catch { }
            _cts.Dispose();
        }
    }

    private sealed class Reporter : IProgressReporter
    {
        public void Report(int percent, string? message = null) { }
    }

    private static IConfiguration ConfigFor(string apiBase) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Configuration:ApiV2BaseUrl"] = apiBase
        }).Build();

    private static void FillGame(string directory)
    {
        Directory.CreateDirectory(Path.Combine(directory, "Among Us_Data"));
        File.WriteAllText(Path.Combine(directory, "Among Us.exe"), "game");
    }

    private static byte[] Padded(int length = 2000) => Enumerable.Range(0, length).Select(i => (byte)(i % 251)).ToArray();

    private static Reply GoodArchive(byte[] bytes) =>
        new(200, bytes, [$"X-SUSModder-SHA256: {Sha256Verifier.ComputeHex(bytes)}"]);

    private async Task<(VanillaAcquireResult Result, RecordingDiagnosticsOutput Log)> FallbackAsync(
        SteamVanillaProvider provider, ModManagerUserCallbacks callbacks, CancellationToken ct = default)
    {
        var log = new RecordingDiagnosticsOutput();
        var method = typeof(SteamVanillaProvider).GetMethod(
            "AcquireViaFallback7zAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var task = (Task<VanillaAcquireResult>)method.Invoke(provider, new object?[]
        {
            Version, Version, Root, Extracted, Target, null, new Reporter(), log, callbacks, ct, null, false
        })!;
        return (await task, log);
    }

    private IEnumerable<string> PartialFiles() =>
        Directory.EnumerateFiles(Root, "*.download", SearchOption.AllDirectories);

    // ---------- HTTP: błędy statusu ----------

    [Theory(Timeout = 30000)]
    [InlineData(404)]
    [InlineData(500)]
    public async Task Http_ErrorStatus_WithoutUi_FailsCleanly_LeavingNoFiles(int status)
    {
        using var server = new ScriptedServer(new Reply(status, "nope"u8.ToArray()));
        var provider = new SteamVanillaProvider(ConfigFor(server.BaseUrl));

        var (result, log) = await FallbackAsync(provider, new ModManagerUserCallbacks());

        Assert.False(result.Success);
        Assert.Equal("ModOperations.Vanilla.Errors.Download7zFailed", result.ErrorMessage);
        Assert.Null(result.ErrorCode);
        Assert.Equal(1, server.Requests);
        Assert.False(File.Exists(Archive));
        Assert.Empty(PartialFiles());
        Assert.False(Directory.Exists(Extracted));
        Assert.Contains(log.Messages, m => m.Contains("Błąd pobierania 7z", StringComparison.Ordinal));
    }

    [Fact(Timeout = 30000)]
    public async Task Http_404_UserDeclinesRetry_AsksOnceAndFails()
    {
        using var server = new ScriptedServer(new Reply(404, []));
        var prompts = new List<string>();
        var callbacks = new ModManagerUserCallbacks
        {
            ConfirmAsync = (message, title) => { prompts.Add(title); return Task.FromResult(false); }
        };

        var (result, _) = await FallbackAsync(new SteamVanillaProvider(ConfigFor(server.BaseUrl)), callbacks);

        Assert.False(result.Success);
        Assert.Equal(["ModOperations.Install.Prompts.DownloadErrorTitle"], prompts);
        Assert.Equal(1, server.Requests);
        Assert.Empty(PartialFiles());
    }

    // ---------- ponawianie ----------

    [Fact(Timeout = 30000)]
    public async Task Http_ServerErrorThenSuccess_UserRetries_InstallsFromSecondDownload()
    {
        var archive = Padded();
        using var server = new ScriptedServer(new Reply(500, []), GoodArchive(archive));
        var prompts = 0;
        var callbacks = new ModManagerUserCallbacks { ConfirmAsync = (_, _) => { prompts++; return Task.FromResult(true); } };
        var provider = new SteamVanillaProvider(ConfigFor(server.BaseUrl))
        {
            ExtractForTests = (source, payload, _, _, _) =>
            {
                Assert.Equal(archive, File.ReadAllBytes(source));
                FillGame(payload);
                return Task.CompletedTask;
            }
        };

        var (result, _) = await FallbackAsync(provider, callbacks);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(VanillaAcquireSource.Fallback7z, result.Source);
        Assert.Equal(1, prompts);
        Assert.Equal(2, server.Requests);
        Assert.Equal("game", File.ReadAllText(Path.Combine(Target, "Among Us.exe")));
        Assert.Empty(PartialFiles());
    }

    [Fact(Timeout = 30000)]
    public async Task Http_RepeatedFailures_KeepAskingUntilUserDeclines()
    {
        using var server = new ScriptedServer(new Reply(500, []), new Reply(502, []), new Reply(503, []));
        var answers = new Queue<bool>([true, true, false]);
        var callbacks = new ModManagerUserCallbacks { ConfirmAsync = (_, _) => Task.FromResult(answers.Dequeue()) };

        var (result, _) = await FallbackAsync(new SteamVanillaProvider(ConfigFor(server.BaseUrl)), callbacks);

        Assert.False(result.Success);
        Assert.Equal(3, server.Requests);
        Assert.Empty(answers);
        Assert.False(File.Exists(Archive));
        Assert.Empty(PartialFiles());
    }

    // ---------- brak sieci ----------

    [Fact(Timeout = 30000)]
    public async Task NoNetwork_ConnectionRefused_FailsAndAsksOncePerAttempt()
    {
        // Port zwolniony tuż po przydzieleniu: nic na nim nie słucha, więc połączenie jest odrzucane.
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var prompts = 0;
        var callbacks = new ModManagerUserCallbacks { ConfirmAsync = (_, _) => { prompts++; return Task.FromResult(false); } };

        var (result, log) = await FallbackAsync(new SteamVanillaProvider(ConfigFor($"http://127.0.0.1:{port}")), callbacks);

        Assert.False(result.Success);
        Assert.Equal(1, prompts);
        Assert.Contains(log.Messages, m => m.Contains("Błąd pobierania 7z", StringComparison.Ordinal));
        Assert.False(File.Exists(Archive));
        Assert.Empty(PartialFiles());
    }

    [Fact(Timeout = 30000)]
    public async Task NoNetwork_ConnectionDropped_ThenRecovers_OnUserRetry()
    {
        var archive = Padded();
        using var server = new ScriptedServer(new Reply(0, [], Drop: true), GoodArchive(archive));
        var callbacks = new ModManagerUserCallbacks { ConfirmAsync = (_, _) => Task.FromResult(true) };
        var provider = new SteamVanillaProvider(ConfigFor(server.BaseUrl))
        {
            ExtractForTests = (_, payload, _, _, _) => { FillGame(payload); return Task.CompletedTask; }
        };

        var (result, _) = await FallbackAsync(provider, callbacks);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, server.Requests);
    }

    [Fact(Timeout = 30000)]
    public async Task TruncatedDownload_IsNotKept_NorPublishedAsArchive()
    {
        // Serwer deklaruje 100000 B i zamyka połączenie po 100 B: częściowy plik nie może stać się archiwum.
        using var server = new ScriptedServer(new Reply(200, new byte[100], DeclaredLength: 100000));
        var callbacks = new ModManagerUserCallbacks { ConfirmAsync = (_, _) => Task.FromResult(false) };

        var (result, _) = await FallbackAsync(new SteamVanillaProvider(ConfigFor(server.BaseUrl)), callbacks);

        Assert.False(result.Success);
        Assert.False(File.Exists(Archive));
        Assert.Empty(PartialFiles());
    }

    // ---------- zła suma ----------

    [Fact(Timeout = 30000)]
    public async Task WrongSha_FromHeader_IsRejected_WithCode_NoRetryPrompt_NoFiles()
    {
        var archive = Padded();
        using var server = new ScriptedServer(new Reply(200, archive, [$"X-SUSModder-SHA256: {new string('0', 64)}"]));
        var prompts = 0;
        var callbacks = new ModManagerUserCallbacks { ConfirmAsync = (_, _) => { prompts++; return Task.FromResult(true); } };
        var extracted = false;
        var provider = new SteamVanillaProvider(ConfigFor(server.BaseUrl))
        {
            ExtractForTests = (_, _, _, _, _) => { extracted = true; return Task.CompletedTask; }
        };

        var (result, _) = await FallbackAsync(provider, callbacks);

        Assert.False(result.Success);
        Assert.Equal(DownloadVerificationCodes.HashMismatch, result.ErrorCode);
        Assert.Equal(0, prompts);
        Assert.False(extracted);
        Assert.Equal(1, server.Requests);
        Assert.False(File.Exists(Archive));
        Assert.Empty(PartialFiles());
    }

    [Fact(Timeout = 30000)]
    public async Task TinyArchive_IsRejectedAsInvalid_AndNextAttemptDownloadsAgain()
    {
        // Archiwum < 1000 B zostaje na dysku, ale jest zapisane jako uszkodzone, więc kolejna próba pobiera od nowa.
        var tiny = new byte[] { 1, 2, 3 };
        using var server = new ScriptedServer(GoodArchive(tiny), GoodArchive(Padded()));
        var provider = new SteamVanillaProvider(ConfigFor(server.BaseUrl))
        {
            ExtractForTests = (_, payload, _, _, _) => { FillGame(payload); return Task.CompletedTask; }
        };

        var (first, _) = await FallbackAsync(provider, new ModManagerUserCallbacks());
        var (second, _) = await FallbackAsync(provider, new ModManagerUserCallbacks());

        Assert.False(first.Success);
        Assert.Equal("ModOperations.Vanilla.Errors.Archive7zInvalid", first.ErrorMessage);
        Assert.True(second.Success);
        Assert.Equal(2, server.Requests);
    }

    // ---------- brak miejsca na dysku ----------

    [Fact(Timeout = 30000)]
    public async Task DiskFull_DuringExtraction_ReportsReason_KeepsSharedArchive_RemovesStaging()
    {
        var archive = Padded();
        using var server = new ScriptedServer(GoodArchive(archive));
        var provider = new SteamVanillaProvider(ConfigFor(server.BaseUrl))
        {
            ExtractForTests = (_, payload, _, _, _) =>
            {
                Directory.CreateDirectory(payload);
                File.WriteAllText(Path.Combine(payload, "partial.bin"), "half");
                throw new IOException("There is not enough space on the disk.");
            }
        };

        var (result, log) = await FallbackAsync(provider, new ModManagerUserCallbacks());

        Assert.False(result.Success);
        Assert.Equal("ModOperations.Vanilla.Errors.Extract7zFailed", result.ErrorMessage);
        Assert.Contains(log.Messages, m => m.Contains("Błąd rozpakowywania 7z", StringComparison.Ordinal));
        // Pobrane archiwum zostaje do ponowienia, ale w stagingu nie ma śladu po połowicznym rozpakowaniu.
        Assert.Equal(archive, File.ReadAllBytes(Archive));
        Assert.False(Directory.Exists(Extracted));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(Extracted)!, ".staging-*"));
        Assert.False(Directory.Exists(Target) && File.Exists(Path.Combine(Target, "Among Us.exe")));
        // Rekord nieudanego archiwum: kolejna instalacja nie użyje ponownie tych samych bajtów.
        Assert.Equal(Sha256Verifier.ComputeHex(archive),
            File.ReadAllText(VanillaCacheService.GetFailedArchiveRecordPath(Root, Version)).Trim());
    }

    [Fact(Timeout = 30000)]
    public async Task DiskFull_ThenUserFreesSpaceAndRetries_DownloadsFreshCopyAndSucceeds()
    {
        var archive = Padded();
        using var server = new ScriptedServer(GoodArchive(archive), GoodArchive(archive));
        var extractions = 0;
        var provider = new SteamVanillaProvider(ConfigFor(server.BaseUrl))
        {
            ExtractForTests = (_, payload, _, _, _) =>
            {
                if (++extractions == 1)
                    throw new IOException("There is not enough space on the disk.");
                FillGame(payload);
                return Task.CompletedTask;
            }
        };
        var callbacks = new ModManagerUserCallbacks { ConfirmAsync = (_, _) => Task.FromResult(true) };

        var (result, _) = await FallbackAsync(provider, callbacks);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(2, extractions);
        // Ten sam uszkodzony plik nie jest rozpakowywany ponownie: potrzebne było drugie pobranie.
        Assert.Equal(2, server.Requests);
        Assert.Equal("game", File.ReadAllText(Path.Combine(Target, "Among Us.exe")));
    }

    // ---------- anulowanie ----------

    [Fact(Timeout = 30000)]
    public async Task Cancel_WhileUserDecidesOnRetry_StopsWithoutAnotherDownload()
    {
        using var server = new ScriptedServer(new Reply(500, []), GoodArchive(Padded()));
        using var cts = new CancellationTokenSource();
        var callbacks = new ModManagerUserCallbacks
        {
            ConfirmAsync = (_, _) =>
            {
                cts.Cancel();
                return Task.FromResult(true);
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            FallbackAsync(new SteamVanillaProvider(ConfigFor(server.BaseUrl)), callbacks, cts.Token));

        Assert.Equal(1, server.Requests);
        Assert.False(File.Exists(Archive));
        Assert.Empty(PartialFiles());
    }

    // ---------- DepotDownloader (szwy testowe) ----------

    private async Task<VanillaAcquireResult> DepotAsync(SteamVanillaProvider provider, ModManagerUserCallbacks callbacks, CancellationToken ct = default)
    {
        var method = typeof(SteamVanillaProvider).GetMethod(
            "TryDepotDownloaderAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var manifest = new SteamManifestInfo { AmongVersion = Version, ManifestId = "m1" };
        return await (Task<VanillaAcquireResult>)method.Invoke(provider, new object?[]
        {
            Version, Version, Root, Extracted, Target, manifest, new Reporter(), new NullDiagnosticsOutput(), callbacks, ct
        })!;
    }

    private static SteamVanillaProvider DepotProvider(Func<string, Task> run) =>
        new(new ConfigurationBuilder().Build())
        {
            HasSavedCredentialsForTests = () => true,
            RunDownloadForTests = (payload, _, _, _, _) => run(payload)
        };

    [Fact]
    public async Task Depot_Success_PublishesCache_AndCopiesToTarget()
    {
        var result = await DepotAsync(DepotProvider(payload => { FillGame(payload); return Task.CompletedTask; }),
            new ModManagerUserCallbacks());

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(VanillaAcquireSource.DepotDownloader, result.Source);
        Assert.Equal("game", File.ReadAllText(Path.Combine(Target, "Among Us.exe")));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(Extracted)!, ".staging-*"));
    }

    [Fact]
    public async Task Depot_ExitsOkButNoGameFiles_FailsAndCleansStaging()
    {
        var result = await DepotAsync(DepotProvider(payload => { Directory.CreateDirectory(payload); return Task.CompletedTask; }),
            new ModManagerUserCallbacks());

        Assert.False(result.Success);
        Assert.Equal("ModOperations.Vanilla.Errors.SteamNoFiles", result.ErrorMessage);
        Assert.False(File.Exists(Path.Combine(Target, "Among Us.exe")));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(Extracted)!, ".staging-*"));
    }

    // Treść wyjątków IO i HTTP nie trafia do użytkownika (jest tylko w logu), tylko krótki tekst z lokalizacji.
    [Theory]
    [InlineData("There is not enough space on the disk.")]
    [InlineData("Response status code does not indicate success: 404 (Not Found).")]
    public async Task Depot_Error_WithoutUi_ReturnsMessage_AndNoCache(string message)
    {
        var provider = DepotProvider(_ => throw new InvalidOperationException(message));

        var result = await DepotAsync(provider, new ModManagerUserCallbacks());

        Assert.False(result.Success);
        Assert.Equal("ModOperations.Vanilla.Errors.SteamFailed", result.ErrorMessage);
        Assert.False(Directory.Exists(Extracted));
        Assert.False(File.Exists(Path.Combine(Target, "Among Us.exe")));
    }

    // Komunikat runnera DepotDownloadera jest już z lokalizacji i mówi użytkownikowi, co zrobić, więc przechodzi dalej.
    [Fact]
    public async Task Depot_RunnerError_WithoutUi_KeepsRunnerMessage()
    {
        var provider = DepotProvider(_ => throw new DepotDownloaderExitedException("ModOperations.Vanilla.DepotDownloader.RateLimit"));

        var result = await DepotAsync(provider, new ModManagerUserCallbacks());

        Assert.Equal("ModOperations.Vanilla.DepotDownloader.RateLimit", result.ErrorMessage);
    }

    [Theory]
    [InlineData(true, "fallback_7z")]
    [InlineData(false, "ModOperations.Vanilla.Errors.SteamFailed")]
    public async Task Depot_Error_WithUi_OffersFallbackTo7z(bool userAcceptsFallback, string expectedError)
    {
        var provider = DepotProvider(_ => throw new IOException("Brak miejsca"));
        string? prompt = null;
        var callbacks = new ModManagerUserCallbacks
        {
            ConfirmAsync = (message, _) => { prompt = message; return Task.FromResult(userAcceptsFallback); }
        };

        var result = await DepotAsync(provider, callbacks);

        Assert.False(result.Success);
        Assert.Equal(expectedError, result.ErrorMessage);
        Assert.Equal("ModOperations.Vanilla.Prompts.SteamFailedFallback|ModOperations.Vanilla.Errors.SteamFailed", prompt);
    }

    [Fact]
    public async Task Depot_Cancelled_PropagatesWithoutPromptOrCache()
    {
        using var cts = new CancellationTokenSource();
        var prompts = 0;
        var provider = DepotProvider(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });
        var callbacks = new ModManagerUserCallbacks { ConfirmAsync = (_, _) => { prompts++; return Task.FromResult(true); } };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DepotAsync(provider, callbacks, cts.Token));

        Assert.Equal(0, prompts);
        Assert.False(Directory.Exists(Extracted));
    }

    // ---------- Depot: logowanie QR ----------

    private static SteamVanillaProvider QrProvider() =>
        new(new ConfigurationBuilder().Build()) { HasSavedCredentialsForTests = () => false };

    [Fact]
    public async Task Qr_WithoutQrHandlerInUi_FallsBackTo7z()
    {
        var result = await DepotAsync(QrProvider(), new ModManagerUserCallbacks());

        Assert.False(result.Success);
        Assert.Equal("fallback_7z", result.ErrorMessage);
    }

    [Theory]
    [InlineData(true, "fallback_7z")]
    [InlineData(false, "ModOperations.Vanilla.Errors.QrCancelled")]
    public async Task Qr_LoginCancelled_OffersFallback(bool userAcceptsFallback, string expectedError)
    {
        var callbacks = new ModManagerUserCallbacks
        {
            RunSteamQrDownloadAsync = _ => Task.FromResult(false),
            ConfirmAsync = (_, _) => Task.FromResult(userAcceptsFallback)
        };

        var result = await DepotAsync(QrProvider(), callbacks);

        Assert.False(result.Success);
        Assert.Equal(expectedError, result.ErrorMessage);
        Assert.False(Directory.Exists(Extracted));
    }

    [Fact]
    public async Task Qr_LoginCancelled_WithoutConfirmHandler_ReportsCancelled()
    {
        var callbacks = new ModManagerUserCallbacks { RunSteamQrDownloadAsync = _ => Task.FromResult(false) };

        var result = await DepotAsync(QrProvider(), callbacks);

        Assert.Equal("ModOperations.Vanilla.Errors.QrCancelled", result.ErrorMessage);
    }

    [Fact]
    public async Task Qr_SuccessButProducerWroteNothing_FailsWithoutCache()
    {
        var callbacks = new ModManagerUserCallbacks { RunSteamQrDownloadAsync = _ => Task.FromResult(true) };

        var result = await DepotAsync(QrProvider(), callbacks);

        Assert.False(result.Success);
        Assert.False(Directory.Exists(Extracted));
    }

    [Fact]
    public async Task Qr_Success_PublishesCacheAndCopiesGame()
    {
        var callbacks = new ModManagerUserCallbacks
        {
            RunSteamQrDownloadAsync = context => { FillGame(context.ExtractedCachePath); return Task.FromResult(true); }
        };

        var result = await DepotAsync(QrProvider(), callbacks);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(VanillaAcquireSource.DepotDownloader, result.Source);
        Assert.Equal("game", File.ReadAllText(Path.Combine(Target, "Among Us.exe")));
    }
}

/// <summary>SUS-72: tłumaczenie wyjścia DepotDownloader na komunikat dla użytkownika (czysta funkcja).</summary>
public sealed class DepotDownloaderErrorParsingTests
{
    [Theory]
    [InlineData("Login failed: InvalidPassword", "ModOperations.Vanilla.DepotDownloader.InvalidPassword")]
    [InlineData("RateLimitExceeded", "ModOperations.Vanilla.DepotDownloader.RateLimit")]
    [InlineData("Depot 945361 is not available from this account.", "ModOperations.Vanilla.DepotDownloader.NotOwned")]
    [InlineData("TwoFactorCodeMismatch", "ModOperations.Vanilla.DepotDownloader.TwoFactorMismatch")]
    [InlineData("AccountLogonDenied", "ModOperations.Vanilla.DepotDownloader.LogonDenied")]
    [InlineData("invalidpassword", "ModOperations.Vanilla.DepotDownloader.InvalidPassword")]
    public void ParseDdError_MapsKnownFailures(string output, string expected) =>
        Assert.Equal(expected, DepotDownloaderRunner.ParseDdError(output));

    [Fact]
    public void ParseDdError_UnknownOutput_ReturnsLastThreeNonEmptyLines()
    {
        var output = "one\n\ntwo\nthree\n\nfour\n";

        Assert.Equal("two | three | four", DepotDownloaderRunner.ParseDdError(output));
    }

    [Fact]
    public void ParseDdError_FirstKnownPatternWins_WhenSeveralAppear()
    {
        Assert.Equal(
            "ModOperations.Vanilla.DepotDownloader.InvalidPassword",
            DepotDownloaderRunner.ParseDdError("RateLimitExceeded after InvalidPassword"));
    }

    [Fact]
    public void ParseDdError_EmptyOutput_ReturnsEmpty() =>
        Assert.Equal(string.Empty, DepotDownloaderRunner.ParseDdError(string.Empty));

    [Theory]
    [InlineData("    ", false)]
    [InlineData("", false)]
    [InlineData("██ ██", false)]
    [InlineData("█████████", true)]
    [InlineData("██ ██ ██ ██ ▀▀", true)]
    [InlineData("██████ text", false)]
    public void IsQrArtLine_RequiresEnoughGlyphsAndNothingElse(string line, bool expected) =>
        Assert.Equal(expected, DepotDownloaderRunner.IsQrArtLine(line));

    [Fact]
    public void TryExtractQrBlock_TooFewLines_IsNotAQrCode()
    {
        var lines = new[] { "header", "█████████", "█████████", "footer" };

        Assert.False(DepotDownloaderRunner.TryExtractQrBlock(lines, out var block));
        Assert.Equal(string.Empty, block);
    }

    [Fact]
    public void TryExtractQrBlock_StopsAtFirstNonQrLineAfterBlock()
    {
        var lines = new[] { "x", "█████████", "█████████", "█████████", "log", "█████████" };

        Assert.True(DepotDownloaderRunner.TryExtractQrBlock(lines, out var block));
        Assert.Equal(3, block.Split(System.Environment.NewLine).Length);
    }
}
