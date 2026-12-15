using System.IO.Compression;
using System.Net;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// SUS-72 (D): ścieżki błędów EpicModInstaller (404, 5xx, brak miejsca, anulowanie, zły układ archiwum, zip-slip).
/// Transport to atrapa HttpClient; adres bezpośredni (Id = 0), więc bez API i bez sieci.
/// </summary>
public class EpicModInstallerFailureTests : IDisposable
{
    private const string Url = "https://mods.example.test/epic.zip";
    private readonly string _previousModsInstallPath = PathSettings.ModsInstallPath;
    private readonly TempDirectory _temp = new("epic-failure");

    public EpicModInstallerFailureTests() => PathSettings.SetCustomPath(_temp.Path);

    private static ModConfiguration Mod() => new() { Id = 0, ModName = "Town of Us", ModVersion = "5.5.0", EpicGitHubRepoOrLink = Url };

    private string Target => Path.Combine(_temp.Path, "Pack");
    private string Game => Path.Combine(Target, "AmongUs");

    private void ExistingGame()
    {
        Directory.CreateDirectory(Game);
        File.WriteAllText(Path.Combine(Game, "Among Us.exe"), "original-exe");
        File.WriteAllText(Path.Combine(Game, "saves.dat"), "user-save");
    }

    private static byte[] Zip(params (string Path, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (path, content) in entries)
            {
                using var writer = new StreamWriter(archive.CreateEntry(path).Open());
                writer.Write(content);
            }
        return ms.ToArray();
    }

    private static EpicModInstaller Installer(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
        new(new HttpClient(new Handler(responder)));

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(responder(request));
        }
    }

    private sealed class ExplodingContent(Exception ex) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => Task.CompletedTask;
        protected override bool TryComputeLength(out long length) { length = -1; return false; }
        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new FailingStream(ex));
    }

    private sealed class FailingStream(Exception ex) : Stream
    {
        private int _served;
        public override int Read(byte[] buffer, int offset, int count) => throw ex;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            // Pierwszy odczyt daje trochę bajtów, drugi kończy się błędem (np. dysk pełny po stronie klienta).
            if (_served++ == 0) { buffer.Span[0] = 1; return new ValueTask<int>(1); }
            throw ex;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    private async Task<ModInstallResult> RunAsync(EpicModInstaller installer, CancellationToken ct = default) =>
        await installer.InstallAsync(Mod(), Target, new NullProgress(), new RecordingDiagnosticsOutput(), ct);

    private sealed class NullProgress : IProgressReporter
    {
        public void Report(int percent, string? message = null) { }
    }

    private void AssertExistingGameUntouchedAndNoTempLeft()
    {
        Assert.Equal("original-exe", File.ReadAllText(Path.Combine(Game, "Among Us.exe")));
        Assert.Equal("user-save", File.ReadAllText(Path.Combine(Game, "saves.dat")));
        var tempRoot = Path.Combine(_temp.Path, "temp");
        Assert.True(!Directory.Exists(tempRoot) || Directory.GetFileSystemEntries(tempRoot).Length == 0,
            "katalog tymczasowy instalacji powinien być posprzątany");
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task HttpErrorStatus_FailsWithDownloadErrorAndKeepsExistingGame(HttpStatusCode status)
    {
        ExistingGame();

        var result = await RunAsync(Installer(_ => new HttpResponseMessage(status)), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_full_mod_download_failed", result.ErrorMessage);
        AssertExistingGameUntouchedAndNoTempLeft();
    }

    [Fact]
    public async Task TransportException_FailsWithDownloadError()
    {
        ExistingGame();

        var result = await RunAsync(Installer(_ => throw new HttpRequestException("connection reset")), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_full_mod_download_failed", result.ErrorMessage);
        AssertExistingGameUntouchedAndNoTempLeft();
    }

    [Fact]
    public async Task DiskFullWhileDownloading_FailsAndKeepsExistingGame()
    {
        ExistingGame();
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ExplodingContent(new IOException("There is not enough space on the disk."))
        };

        var result = await RunAsync(Installer(_ => response), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_full_mod_download_failed", result.ErrorMessage);
        AssertExistingGameUntouchedAndNoTempLeft();
    }

    [Fact]
    public async Task CancelledBeforeDownload_PropagatesCancellationAndTouchesNothing()
    {
        ExistingGame();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            RunAsync(Installer(_ => Ok(Zip(("Among Us.exe", "new")))), cts.Token));

        AssertExistingGameUntouchedAndNoTempLeft();
    }

    [Fact]
    public async Task NotAZipArchive_FailsAndKeepsExistingGame()
    {
        ExistingGame();

        var result = await RunAsync(Installer(_ => Ok("<html>404 page</html>"u8.ToArray())), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        AssertExistingGameUntouchedAndNoTempLeft();
    }

    [Fact]
    public async Task EmptyArchive_FailsWithNoFilesAndKeepsExistingGame()
    {
        ExistingGame();

        var result = await RunAsync(Installer(_ => Ok(Zip())), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        AssertExistingGameUntouchedAndNoTempLeft();
    }

    [Fact]
    public async Task AmbiguousArchiveLayout_IsRejectedInsteadOfPickingFirstFolder()
    {
        ExistingGame();

        var result = await RunAsync(Installer(_ => Ok(Zip(("FolderA/a.txt", "a"), ("FolderB/b.txt", "b")))), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_full_mod_no_files", result.ErrorMessage);
        Assert.False(File.Exists(Path.Combine(Game, "a.txt")));
        Assert.False(File.Exists(Path.Combine(Game, "b.txt")));
        AssertExistingGameUntouchedAndNoTempLeft();
    }

    [Fact]
    public async Task ZipSlipEntries_NeverWriteOutsideTheGameFolder()
    {
        ExistingGame();
        var archive = Zip(("BepInEx/plugins/ok.dll", "ok"), ("../../escape.txt", "evil"), ("..\\..\\escape2.txt", "evil"));

        var result = await RunAsync(Installer(_ => Ok(archive)), TestContext.Current.CancellationToken);

        // Niezależnie od tego, czy instalacja się powiodła: nic nie ma prawa wylądować poza katalogiem modów.
        Assert.False(File.Exists(Path.Combine(_temp.Path, "escape.txt")));
        Assert.False(File.Exists(Path.Combine(_temp.Path, "escape2.txt")));
        Assert.False(File.Exists(Path.Combine(Target, "escape.txt")));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(_temp.Path)!, "escape.txt")));
        Assert.Equal("user-save", File.ReadAllText(Path.Combine(Game, "saves.dat")));
        Assert.True(result.Success || !string.IsNullOrEmpty(result.ErrorMessage));
    }

    [Fact]
    public async Task SuccessfulInstallOverExistingGame_OverwritesSameNamesAndKeepsUserFiles()
    {
        ExistingGame();

        var result = await RunAsync(Installer(_ => Ok(Zip(("Among Us.exe", "patched"), ("BepInEx/plugins/mod.dll", "dll")))),
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("patched", File.ReadAllText(Path.Combine(Game, "Among Us.exe")));
        Assert.Equal("user-save", File.ReadAllText(Path.Combine(Game, "saves.dat")));
        Assert.Equal("dll", File.ReadAllText(Path.Combine(Game, "BepInEx", "plugins", "mod.dll")));
        var tempRoot = Path.Combine(_temp.Path, "temp");
        Assert.True(!Directory.Exists(tempRoot) || Directory.GetFileSystemEntries(tempRoot).Length == 0);
    }

    [Fact]
    public async Task BlankTargetAndNullMod_AreRejectedUpFront()
    {
        var installer = Installer(_ => throw new InvalidOperationException("must not download"));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            installer.InstallAsync(Mod(), "  ", new NullProgress(), new RecordingDiagnosticsOutput(), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            installer.InstallAsync(null!, Target, new NullProgress(), new RecordingDiagnosticsOutput(), TestContext.Current.CancellationToken));
    }

    public void Dispose()
    {
        PathSettings.SetCustomPath(_previousModsInstallPath);
        try { _temp.Dispose(); } catch { }
    }
}
