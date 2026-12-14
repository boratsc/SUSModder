using System.Net;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Api;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// SUS-72: instalacja zewnętrznego DLL w zestawie (<c>InstallExternalDllAsync</c> przez <c>InstallPackAsync</c>).
/// Błąd tutaj zapisuje nieweryfikowane bajty do katalogu pluginów gry albo niszczy działającą wtyczkę.
/// Transport podstawia atrapa handlera HTTP (żadnej sieci), pliki trafiają tylko do katalogu tymczasowego.
/// Scenariusz szczęśliwy (czysty artefakt + SHA) jest w <c>ModPackInstallerInstallAsNewInstanceTests</c>.
/// </summary>
[Collection("Mod pack installation")]
public sealed class ModPackInstallerExternalDllTests : IDisposable
{
    private static readonly byte[] DllBytes = "MZ external dll payload"u8.ToArray();

    private readonly TempDirectory _temp = new("ext-dll");
    private readonly string _previousModsInstallPath = PathSettings.ModsInstallPath;
    private readonly FakeFullModInstaller _fakeFull = new();

    public ModPackInstallerExternalDllTests() => PathSettings.SetCustomPath(_temp.Path);

    public void Dispose()
    {
        PathSettings.SetCustomPath(_previousModsInstallPath);
        _temp.Dispose();
    }

    private string PluginsDir => Path.Combine(_fakeFull.LastTargetPath!, "BepInEx", "plugins");

    private static ModPackExternalDll Ext(
        string fileName = "ext.dll", byte[]? content = null, string vtStatus = "clean", string? installPath = null,
        string? sha = null) => new()
    {
        FileName = fileName,
        Sha256 = sha ?? Sha256Verifier.ComputeHex(content ?? DllBytes),
        VtStatus = vtStatus,
        DownloadUrl = $"https://cdn.test/{fileName.Replace('/', '_')}",
        DllInstallPath = installPath
    };

    private async Task<ModPackInstallResult> InstallAsync(
        FakeHttpMessageHandler handler, IReadOnlyList<ModPackExternalDll> dlls,
        CancellationToken ct = default)
    {
        await using var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var log = new RecordingDiagnosticsOutput();
        var repo = new ModRepository(db, new SUSModderApiClient(new ConfigurationBuilder().Build(), log));
        ConfigManager.SetRepository(repo);
        repo.SaveAllMods([ModInstanceInstallerTestsHelpers.CreateFullMod()]);
        var instanceRepo = new ModInstanceRepository(db);
        var instanceInstaller = new ModInstanceInstaller(
            instanceRepo, _fakeFull, new ModInstanceInstallerTestsHelpers.FakeDllInstaller());
        var configService = new ConfigService();
        using var http = new HttpClient(handler);
        var installer = new ModPackInstaller(
            new ConfigurationBuilder().Build(), configService,
            new DllModificationService(configService, log), log, instanceInstaller, instanceRepo,
            versionService: null, httpClient: http);
        var pack = new ModPack
        {
            PackCode = "EXT-DLL-0001",
            ModName = "Ext DLL pack",
            FullMod = new ModPackFullMod { Id = 10, Version = "5.5.0" },
            ExternalDlls = dlls
        };

        return await installer.InstallPackAsync(pack, "steam", displayName: "ext", ct: ct);
    }

    private static HttpResponseMessage Ok(byte[] bytes) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };

    private IEnumerable<string> LeftoverTemps() =>
        Directory.Exists(PluginsDir) ? Directory.EnumerateFiles(PluginsDir, "*.tmp", SearchOption.AllDirectories) : [];

    [Fact]
    public async Task CleanDll_WithMatchingSha_IsWrittenAtomically_ToDefaultPluginsDirectory()
    {
        var handler = new FakeHttpMessageHandler(_ => Ok(DllBytes));

        var result = await InstallAsync(handler, [Ext()], TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Contains("ext.dll", result.InstalledMods);
        Assert.Empty(result.FailedMods);
        Assert.Equal(DllBytes, await File.ReadAllBytesAsync(Path.Combine(PluginsDir, "ext.dll"), TestContext.Current.CancellationToken));
        Assert.Equal("https://cdn.test/ext.dll", handler.LastRequest.Uri.ToString());
        Assert.Empty(LeftoverTemps());
    }

    [Fact]
    public async Task ShaMismatch_DoesNotWriteDll_AndReportsFailure()
    {
        var handler = new FakeHttpMessageHandler(_ => Ok("tampered bytes"u8.ToArray()));

        var result = await InstallAsync(handler, [Ext()], TestContext.Current.CancellationToken);

        Assert.Contains("ext.dll", result.FailedMods);
        Assert.DoesNotContain("ext.dll", result.InstalledMods);
        Assert.False(File.Exists(Path.Combine(PluginsDir, "ext.dll")));
        Assert.Empty(LeftoverTemps());
        // BUG?: mod główny zainstalowany, więc zestaw z odrzuconym DLL kończy się Success=true
        // (warunek FailedMods.Count == 0 || InstalledMods.Count > 0); porażka widoczna tylko w FailedMods.
        Assert.True(result.Success);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task HttpError_DoesNotWriteDll_AndReportsFailure(HttpStatusCode status)
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(status));

        var result = await InstallAsync(handler, [Ext()], TestContext.Current.CancellationToken);

        Assert.Contains("ext.dll", result.FailedMods);
        Assert.False(File.Exists(Path.Combine(PluginsDir, "ext.dll")));
        Assert.Empty(LeftoverTemps());
    }

    [Fact]
    public async Task NetworkFailure_OnOneDll_DoesNotBlockTheNext()
    {
        var other = "other dll"u8.ToArray();
        var handler = new FakeHttpMessageHandler(request =>
            request.Uri.AbsolutePath.EndsWith("bad.dll", StringComparison.Ordinal)
                ? throw new HttpRequestException("No such host is known")
                : Ok(other));

        var result = await InstallAsync(
            handler, [Ext("bad.dll"), Ext("good.dll", other)], TestContext.Current.CancellationToken);

        Assert.Equal(["bad.dll"], result.FailedMods);
        Assert.Contains("good.dll", result.InstalledMods);
        Assert.True(File.Exists(Path.Combine(PluginsDir, "good.dll")));
        Assert.False(File.Exists(Path.Combine(PluginsDir, "bad.dll")));
    }

    [Fact]
    public async Task DeclaredTooLarge_IsRejected_WithoutWriting()
    {
        var handler = new FakeHttpMessageHandler(_ =>
        {
            var content = new ByteArrayContent(DllBytes);
            content.Headers.ContentLength = 10 * 1024 * 1024 + 1;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });

        var result = await InstallAsync(handler, [Ext()], TestContext.Current.CancellationToken);

        Assert.Contains("ext.dll", result.FailedMods);
        Assert.False(File.Exists(Path.Combine(PluginsDir, "ext.dll")));
    }

    [Theory]
    [InlineData("suspicious")]
    [InlineData("pending")]
    [InlineData("unknown")]
    public async Task NonCleanDll_IsNeverDownloaded(string vtStatus)
    {
        var handler = new FakeHttpMessageHandler(_ => Ok(DllBytes));

        var result = await InstallAsync(handler, [Ext(vtStatus: vtStatus)], TestContext.Current.CancellationToken);

        Assert.Equal(["ext.dll"], result.FailedMods);
        Assert.Equal(0, handler.RequestCount);
        Assert.False(File.Exists(Path.Combine(PluginsDir, "ext.dll")));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("BepInEx/plugins/../../..")]
    [InlineData("C:/Windows/System32")]
    [InlineData("/etc")]
    public async Task UnsafeInstallPath_IsBlocked_AndNothingEscapesPlugins(string installPath)
    {
        var handler = new FakeHttpMessageHandler(_ => Ok(DllBytes));

        var result = await InstallAsync(handler, [Ext(installPath: installPath)], TestContext.Current.CancellationToken);

        Assert.Equal(["ext.dll"], result.FailedMods);
        var dlls = Directory.EnumerateFiles(_temp.Path, "ext.dll", SearchOption.AllDirectories);
        Assert.Empty(dlls);
    }

    [Theory]
    [InlineData("../../evil.dll")]
    [InlineData("sub/evil.dll")]
    [InlineData("evil.exe")]
    [InlineData("evil")]
    public async Task UnsafeOrNonDllFileName_IsBlocked_AndNothingIsWritten(string fileName)
    {
        var handler = new FakeHttpMessageHandler(_ => Ok(DllBytes));

        var result = await InstallAsync(handler, [Ext(fileName)], TestContext.Current.CancellationToken);

        Assert.Equal([fileName], result.FailedMods);
        Assert.Empty(Directory.EnumerateFiles(_temp.Path, "evil*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task CustomPluginsSubdirectory_IsCreatedAndUsed()
    {
        var handler = new FakeHttpMessageHandler(_ => Ok(DllBytes));

        var result = await InstallAsync(
            handler, [Ext(installPath: "plugins/Custom")], TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.True(File.Exists(Path.Combine(PluginsDir, "Custom", "ext.dll")));
    }

    [Fact]
    public async Task EmptySha_InstallsUnverifiedBytes()
    {
        // BUG?: pusty Sha256 w deklaracji wyłącza weryfikację skrótu, więc dowolne bajty z DownloadUrl
        // trafiają do pluginów (gate to tylko status skanu "clean"). Charakteryzujemy obecne zachowanie.
        var handler = new FakeHttpMessageHandler(_ => Ok("anything"u8.ToArray()));
        var dll = Ext();
        dll.Sha256 = string.Empty;

        var result = await InstallAsync(handler, [dll], TestContext.Current.CancellationToken);

        Assert.Contains("ext.dll", result.InstalledMods);
        Assert.Equal("anything"u8.ToArray(), await File.ReadAllBytesAsync(Path.Combine(PluginsDir, "ext.dll"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MissingDownloadUrl_FallsBackToPackEndpointBySha()
    {
        var handler = new FakeHttpMessageHandler(_ => Ok(DllBytes));
        var dll = Ext();
        dll.DownloadUrl = null;

        var result = await InstallAsync(handler, [dll], TestContext.Current.CancellationToken);

        Assert.Contains("ext.dll", result.InstalledMods);
        Assert.EndsWith($"/modpacks/EXT-DLL-0001/dlls/{dll.Sha256}", handler.LastRequest.Uri.AbsolutePath, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CancelBeforeSecondDll_StopsWithCancelledResult_AndSecondIsNotDownloaded()
    {
        using var cts = new CancellationTokenSource();
        var handler = new FakeHttpMessageHandler(_ =>
        {
            cts.Cancel();
            return Ok(DllBytes);
        });

        var result = await InstallAsync(handler, [Ext("a.dll"), Ext("b.dll")], cts.Token);

        Assert.False(result.Success);
        Assert.Equal(ModPackInstaller.CancelledErrorCode, result.ErrorMessage);
        Assert.Equal(1, handler.RequestCount);
        Assert.False(File.Exists(Path.Combine(PluginsDir, "b.dll")));
    }

    [Fact]
    public async Task CancelDuringLastDllDownload_IsReportedAsFailedDll_NotAsCancellation()
    {
        // BUG?: InstallExternalDllAsync łapie każdy wyjątek (także OperationCanceledException) i zwraca false,
        // więc anulowanie w trakcie pobierania OSTATNIEGO DLL nie propaguje się: wynik to FailedMods + Success=true.
        using var cts = new CancellationTokenSource();
        var handler = new FakeHttpMessageHandler(_ =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        });

        var result = await InstallAsync(handler, [Ext()], cts.Token);

        Assert.Contains("ext.dll", result.FailedMods);
        Assert.NotEqual(ModPackInstaller.CancelledErrorCode, result.ErrorMessage);
        Assert.False(File.Exists(Path.Combine(PluginsDir, "ext.dll")));
    }
}
