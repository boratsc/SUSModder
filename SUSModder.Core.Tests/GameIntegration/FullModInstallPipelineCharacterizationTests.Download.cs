using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Configuration;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.GameIntegration;

/// <summary>
/// SUS-52 (część 2): pętle pobierania archiwum moda w trzech potokach. Utrwalają zachowanie zastane przed
/// wydzieleniem wspólnego pobierania: błędy HTTP (404, 500), przerwane połączenie, anulowanie, ponowienie
/// przez dialog (tylko Steam), brak tokenu dla obcego originu, raporty postępu. Steam i Epic z listy modów
/// tworzą własny HttpClient, więc dostają lokalny serwer TCP; instancje Epic mają podstawiony transport.
/// </summary>
public sealed partial class FullModInstallPipelineCharacterizationTests
{
    // ===================== Steam: ModManager =====================

    [Theory]
    [InlineData(404)]
    [InlineData(500)]
    public async Task Steam_HttpError_AsksForRetryAndDeclineStops(int status)
    {
        using var server = new ScriptedHttpServer(ScriptedResponse.Status(status));
        var asked = 0;
        var callbacks = new ModManagerUserCallbacks { ConfirmAsync = (_, _) => { asked++; return Task.FromResult(false); } };
        var log = new RecordingDiagnosticsOutput();

        var result = await new ModManager(new ConfigurationBuilder().Build()).ModifyAsync(
            SteamMod("HttpErr", server.Url), new List<ModConfiguration>(), Progress(), log, callbacks, "steam");

        Assert.False(result.Success);
        Assert.Equal("ModOperations.Install.Errors.InstallAborted", result.ErrorMessage);
        Assert.Equal(1, asked);
        Assert.Contains(log.Messages, l => l.StartsWith("Błąd pobierania mod HttpErr:", StringComparison.Ordinal)
                                         && l.Contains(status.ToString(), StringComparison.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(Root, "HttpErr")));
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task Steam_RetryAfterFailure_SecondAttemptInstalls()
    {
        UseVanillaApi();
        SeedVanillaCache();
        using var server = new ScriptedHttpServer(
            ScriptedResponse.Status(500),
            ScriptedResponse.Ok(Zip(("winhttp.dll", "loader"), ("BepInEx/plugins/Mod.dll", "plugin"))));
        var asked = 0;
        var callbacks = new ModManagerUserCallbacks { ConfirmAsync = (_, _) => { asked++; return Task.FromResult(true); } };
        var log = new RecordingDiagnosticsOutput();

        var result = await new ModManager(new ConfigurationBuilder().Build()).ModifyAsync(
            SteamMod("Retry", server.Url), new List<ModConfiguration>(), Progress(), log, callbacks, "steam");

        Assert.True(result.Success, Failure(result, log));
        Assert.Equal(1, asked);
        Assert.Equal(2, server.RequestCount);
        Assert.Equal("plugin", File.ReadAllText(Path.Combine(Root, "Retry", "BepInEx", "plugins", "Mod.dll")));
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task Steam_TruncatedBody_IsDownloadFailureAndAsksForRetry()
    {
        using var server = new ScriptedHttpServer(ScriptedResponse.Truncated(Zip(("winhttp.dll", "loader")), extraDeclaredBytes: 4096));
        var asked = 0;
        var callbacks = new ModManagerUserCallbacks { ConfirmAsync = (_, _) => { asked++; return Task.FromResult(false); } };
        var log = new RecordingDiagnosticsOutput();

        var result = await new ModManager(new ConfigurationBuilder().Build()).ModifyAsync(
            SteamMod("Cut", server.Url), new List<ModConfiguration>(), Progress(), log, callbacks, "steam");

        Assert.Equal("ModOperations.Install.Errors.InstallAborted", result.ErrorMessage);
        Assert.Equal(1, asked);
        Assert.Contains(log.Messages, l => l.StartsWith("Błąd pobierania mod Cut:", StringComparison.Ordinal));
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task Steam_DownloadFailureWithoutConfirmCallback_Throws()
    {
        using var server = new ScriptedHttpServer(ScriptedResponse.Status(500));

        await Assert.ThrowsAsync<InvalidOperationException>(() => new ModManager(new ConfigurationBuilder().Build()).ModifyAsync(
            SteamMod("NoCb", server.Url), new List<ModConfiguration>(), Progress(), new RecordingDiagnosticsOutput(),
            new ModManagerUserCallbacks(), "steam"));

        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task Steam_ForeignOrigin_GetsNoTokenAndReportsDownloadProgress()
    {
        UseVanillaApi();
        SeedVanillaCache();
        using var server = new ScriptedHttpServer(ScriptedResponse.Ok(Zip(("winhttp.dll", "loader"), ("BepInEx/core/a.dll", "a"))));
        var reports = new List<(int Percent, string? Message)>();
        var speeds = new List<string>();
        var log = new RecordingDiagnosticsOutput();

        var result = await new ModManager(new ConfigurationBuilder().Build()).ModifyAsync(
            SteamMod("NoToken", server.Url), new List<ModConfiguration>(), new RecordingProgress(reports), log,
            new ModManagerUserCallbacks(), "steam", speeds.Add);

        Assert.True(result.Success, Failure(result, log));
        Assert.DoesNotContain("Authorization", server.Requests.Single(), StringComparison.OrdinalIgnoreCase);
        // Postęp pobierania Steam: surowe 0-100% z opisem pliku (bez mapowania na zakres całej instalacji).
        Assert.Contains(reports, r => r.Percent == 100 && r.Message == "ModOperations.Install.Progress.DownloadingModNamed|NoToken");
        Assert.Contains(log.Messages, l => l.StartsWith("Pobrano mod NoToken:", StringComparison.Ordinal));
    }

    // ===================== Epic: EpicVersionManager.ModifyEpicAsync =====================

    [Fact]
    public async Task Epic_ModifyEpicAsync_Http404_ShowsDownloadErrorAndLogsNotFound()
    {
        using var server = new ScriptedHttpServer(ScriptedResponse.Status(404));
        var game = Path.Combine(Root, "Epic404", "AmongUs");
        var ui = new RecordingEpicUserInteraction();
        var manager = new EpicVersionManager(_epicLog, ui);

        Assert.False(await manager.ModifyEpicAsync(EpicModAt("Epic404", game, server.Url)));

        Assert.Null(manager.LastFailureCode);
        Assert.Equal($"GameLaunch.Epic.Errors.ModDownloadFailed|{server.Url}", Assert.Single(ui.Errors));
        Assert.Contains(_epicLog.Messages, l => l.Contains("Nie znaleziono zasobu dla URL", StringComparison.Ordinal));
        Assert.False(Directory.Exists(game));
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task Epic_ModifyEpicAsync_Http500_ShowsDownloadErrorAndLogsHttpError()
    {
        using var server = new ScriptedHttpServer(ScriptedResponse.Status(500));
        var game = Path.Combine(Root, "Epic500", "AmongUs");
        var ui = new RecordingEpicUserInteraction();
        var manager = new EpicVersionManager(_epicLog, ui);

        Assert.False(await manager.ModifyEpicAsync(EpicModAt("Epic500", game, server.Url)));

        Assert.Null(manager.LastFailureCode);
        Assert.Single(ui.Errors);
        Assert.Contains(_epicLog.Messages, l => l.StartsWith("Błąd HTTP:", StringComparison.Ordinal));
        Assert.Equal(1, server.RequestCount);
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task Epic_ModifyEpicAsync_TruncatedBody_FailsWithoutPartialFiles()
    {
        using var server = new ScriptedHttpServer(ScriptedResponse.Truncated(Zip(("winhttp.dll", "loader")), extraDeclaredBytes: 4096));
        var game = Path.Combine(Root, "EpicCut", "AmongUs");
        var ui = new RecordingEpicUserInteraction();
        var manager = new EpicVersionManager(_epicLog, ui);

        Assert.False(await manager.ModifyEpicAsync(EpicModAt("EpicCut", game, server.Url)));

        Assert.Single(ui.Errors);
        Assert.Contains(_epicLog.Messages, l => l.StartsWith("Wystąpił błąd podczas pobierania pliku:", StringComparison.Ordinal));
        Assert.False(Directory.Exists(game));
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task Epic_ModifyEpicAsync_StreamBreaksMidway_FailsWithoutPartialFiles()
    {
        var game = Path.Combine(Root, "EpicBroken", "AmongUs");
        var ui = new RecordingEpicUserInteraction();
        var manager = new EpicVersionManager(_epicLog, ui);
        manager.ContentFetcher = _ => Task.FromResult<Stream>(new BreakingStream(Zip(("winhttp.dll", "loader")), breakAfterReads: 1));

        Assert.False(await manager.ModifyEpicAsync(EpicMod("EpicBroken", game)));

        Assert.StartsWith("GameLaunch.Epic.Errors.ModDownloadFailed|", Assert.Single(ui.Errors));
        Assert.Contains(_epicLog.Messages, l => l.StartsWith("Wystąpił błąd podczas pobierania pliku:", StringComparison.Ordinal));
        Assert.False(Directory.Exists(game));
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task Epic_ModifyEpicAsync_OverHttp_SendsNoTokenAndReportsDownloadStages()
    {
        using var server = new ScriptedHttpServer(ScriptedResponse.Ok(Zip(("winhttp.dll", "loader"), ("BepInEx/core/a.dll", "a"))));
        var game = Path.Combine(Root, "EpicHttpOk", "AmongUs");
        var manager = new EpicVersionManager(_epicLog, new RecordingEpicUserInteraction());
        var stages = new List<(int Percent, string Message)>();
        manager.ProgressChanged += (p, m) => stages.Add((p, m));

        Assert.True(await manager.ModifyEpicAsync(EpicModAt("EpicHttpOk", game, server.Url)), EpicFailure(manager));

        Assert.DoesNotContain("Authorization", server.Requests.Single(), StringComparison.OrdinalIgnoreCase);
        Assert.Contains((15, "GameLaunch.Epic.Progress.Connecting"), stages);
        Assert.Contains((20, "GameLaunch.Epic.Progress.DownloadingFile"), stages);
        // Znana długość: koniec pobierania zgłaszany jako 35%.
        Assert.Contains((35, "GameLaunch.Epic.Progress.DownloadComplete"), stages);
        Assert.True(File.Exists(Path.Combine(game, "winhttp.dll")));
    }

    [Fact]
    public async Task Epic_ModifyEpicAsync_ContentFetcherWithoutLength_SkipsFinalDownloadStage()
    {
        var game = Path.Combine(Root, "EpicNoLen", "AmongUs");
        var manager = EpicManager(new RecordingEpicUserInteraction(), Zip(("winhttp.dll", "loader"), ("BepInEx/core/a.dll", "a")));
        var stages = new List<(int Percent, string Message)>();
        manager.ProgressChanged += (p, m) => stages.Add((p, m));

        Assert.True(await manager.ModifyEpicAsync(EpicMod("EpicNoLen", game)), EpicFailure(manager));

        Assert.Contains((20, "GameLaunch.Epic.Progress.DownloadingFile"), stages);
        Assert.DoesNotContain((35, "GameLaunch.Epic.Progress.DownloadComplete"), stages);
    }

    // ===================== Epic instancje: EpicModInstaller =====================

    [Fact]
    public async Task EpicInstance_Http404_FailsWithDownloadCode()
    {
        var target = Path.Combine(Root, "Pack404");
        var log = new RecordingDiagnosticsOutput();
        var installer = new EpicModInstaller(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))));

        var result = await installer.InstallAsync(InstanceMod(), target, Progress(), log, TestContext.Current.CancellationToken);

        Assert.Equal("mod_pack_full_mod_download_failed", result.ErrorMessage);
        Assert.Contains(log.Messages, l => l.StartsWith("[EpicModInstaller] 404 for ", StringComparison.Ordinal));
        Assert.False(Directory.Exists(target));
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task EpicInstance_Http500_FailsWithDownloadCodeViaHttpError()
    {
        var log = new RecordingDiagnosticsOutput();
        var installer = new EpicModInstaller(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError))));

        var result = await installer.InstallAsync(InstanceMod(), Path.Combine(Root, "Pack500"), Progress(), log,
            TestContext.Current.CancellationToken);

        Assert.Equal("mod_pack_full_mod_download_failed", result.ErrorMessage);
        Assert.Contains(log.Messages, l => l.StartsWith("[EpicModInstaller] HTTP error:", StringComparison.Ordinal));
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task EpicInstance_StreamBreaksMidway_FailsWithDownloadCode()
    {
        var log = new RecordingDiagnosticsOutput();
        var installer = new EpicModInstaller(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new BreakingStream(Zip(("winhttp.dll", "loader")), breakAfterReads: 1))
        })));

        var result = await installer.InstallAsync(InstanceMod(), Path.Combine(Root, "PackBroken"), Progress(), log,
            TestContext.Current.CancellationToken);

        Assert.Equal("mod_pack_full_mod_download_failed", result.ErrorMessage);
        Assert.Contains(log.Messages, l => l.StartsWith("[EpicModInstaller] Download error:", StringComparison.Ordinal));
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task EpicInstance_CancelledMidDownload_ThrowsAndCleansUp()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var target = Path.Combine(Root, "PackCancel");
        var installer = new EpicModInstaller(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new BreakingStream(Zip(("winhttp.dll", "loader")), breakAfterReads: 1, onBreak: cts.Cancel))
        })));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            installer.InstallAsync(InstanceMod(), target, Progress(), new RecordingDiagnosticsOutput(), cts.Token));

        Assert.False(Directory.Exists(target));
        AssertNoInstallTempLeft();
    }

    // ===================== pomocnicze (pobieranie) =====================

    private static ModConfiguration EpicModAt(string name, string gameDirectory, string url) => new()
    {
        Id = 0, ModName = name, ModType = "full", ModVersion = "5.5.0", InstallPath = gameDirectory, GitHubRepoOrLink = url
    };

    private sealed class RecordingProgress(List<(int Percent, string? Message)> reports) : IProgressReporter
    {
        public void Report(int percent, string? message = null) => reports.Add((percent, message));
    }

    /// <summary>
    /// Strumień, który po <paramref name="breakAfterReads"/> odczytach zrywa się jak przerwane połączenie (IOException).
    /// Z <paramref name="onBreak"/> zamiast tego woła akcję (np. anulowanie) i honoruje token odczytu.
    /// </summary>
    private sealed class BreakingStream(byte[] data, int breakAfterReads, Action? onBreak = null) : Stream
    {
        private int _reads;
        private int _position;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            await Task.Yield();
            if (_reads++ >= breakAfterReads)
            {
                if (onBreak == null)
                    throw new IOException("connection reset by peer");
                onBreak();
                ct.ThrowIfCancellationRequested();
                throw new InvalidOperationException("token odczytu nie został anulowany");
            }
            // Po jednym bajcie na odczyt, żeby strumień nie skończył się przed zerwaniem.
            if (_position >= data.Length) return 0;
            buffer.Span[0] = data[_position++];
            return 1;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, default).GetAwaiter().GetResult();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed record ScriptedResponse(int StatusCode, byte[] Body, int DeclaredLength)
    {
        public static ScriptedResponse Ok(byte[] body) => new(200, body, body.Length);
        public static ScriptedResponse Status(int status) => new(status, "blad"u8.ToArray(), 4);
        public static ScriptedResponse Truncated(byte[] body, int extraDeclaredBytes) => new(200, body, body.Length + extraDeclaredBytes);
    }

    /// <summary>Lokalny serwer HTTP odpowiadający kolejno podanymi odpowiedziami (jedno połączenie na odpowiedź).</summary>
    private sealed class ScriptedHttpServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _serverTask;
        private readonly List<string> _requests = new();

        public ScriptedHttpServer(params ScriptedResponse[] responses)
        {
            _listener.Start();
            Url = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/mod.zip";
            _serverTask = Task.Run(() => ServeAsync(responses));
        }

        public string Url { get; }
        public IReadOnlyList<string> Requests { get { lock (_requests) return _requests.ToList(); } }
        public int RequestCount => Requests.Count;

        private async Task ServeAsync(ScriptedResponse[] responses)
        {
            try
            {
                foreach (var response in responses)
                {
                    using var client = await _listener.AcceptTcpClientAsync(_cts.Token);
                    await using var stream = client.GetStream();
                    var buffer = new byte[4096];
                    var read = await stream.ReadAsync(buffer, _cts.Token);
                    lock (_requests) _requests.Add(Encoding.ASCII.GetString(buffer, 0, read));
                    var head = $"HTTP/1.1 {response.StatusCode} X\r\nContent-Type: application/octet-stream\r\n" +
                               $"Content-Length: {response.DeclaredLength}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(head), _cts.Token);
                    await stream.WriteAsync(response.Body, _cts.Token);
                    await stream.FlushAsync(_cts.Token);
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
            try { _serverTask.Wait(TimeSpan.FromSeconds(1)); } catch { }
            _cts.Dispose();
        }
    }
}
