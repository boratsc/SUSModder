using System.IO.Compression;
using System.Net;
using Microsoft.Extensions.Configuration;
using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Services;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.GameIntegration;

/// <summary>
/// SUS-52: testy charakteryzujące trzy potoki instalacji pełnego moda przed wydzieleniem wspólnych kroków:
/// Steam (<see cref="ModManager"/>), Epic z listy modów (<see cref="EpicVersionManager.ModifyEpicAsync"/>)
/// i Epic dla instancji (<see cref="EpicModInstaller"/>). Opisują zachowanie zastane, także różnice między
/// potokami (SHA, układ archiwum, kody błędów, zapis w bazie i mapie). Bez sieci i bez prawdziwej gry:
/// archiwa z lokalnego serwera albo podstawionego transportu, vanilla Steam z cache'a w katalogu tymczasowym.
/// </summary>
public sealed partial class FullModInstallPipelineCharacterizationTests : IDisposable
{
    private const string AmongVersion = "2026.9.29";
    private const string WrongSha = "0000000000000000000000000000000000000000000000000000000000000000";

    private readonly TempDirectory _temp = new("sus52-pipeline");
    private readonly string _previousModsInstallPath = PathSettings.ModsInstallPath;
    private readonly ISUSModderApiClient? _previousApiClient = SUSModderApiClientProvider.TryGetDefault();
    private readonly List<ModConfiguration> _dbRows = new();
    private readonly List<ModConfiguration> _savedRows = new();
    private string Root => _temp.Path;

    public FullModInstallPipelineCharacterizationTests()
    {
        // Ścieżka Steam czyta ustawienia przez "new UserSettingsService()"; bez repozytorium sięgnęłaby do %APPDATA%.
        UserSettingsService.SetDefaultRepository(new InMemorySettingsRepository());
        PathSettings.SetCustomPath(Root);

        var repository = new Mock<IModRepository>();
        repository.Setup(r => r.GetAllMods()).Returns(() => _dbRows.ConvertAll(m => m.Copy()));
        repository
            .Setup(r => r.UpdateMods(It.IsAny<Func<List<ModConfiguration>, IEnumerable<ModConfiguration>>>()))
            .Returns((Func<List<ModConfiguration>, IEnumerable<ModConfiguration>> mutate) =>
            {
                var changed = mutate(_dbRows.ConvertAll(m => m.Copy())).ToList();
                _savedRows.AddRange(changed);
                return changed.Count;
            });
        ConfigManager.SetRepository(repository.Object);
    }

    // ===================== Steam: ModManager =====================

    [Fact]
    public async Task Steam_ModifyAsync_Success_WritesVanillaModDbRowAndMapV1()
    {
        UseVanillaApi();
        SeedVanillaCache();
        var zip = Zip(("winhttp.dll", "loader"), ("doorstop_config.ini", "d"), ("BepInEx/plugins/Mod.dll", "plugin"));
        using var server = new SingleResponseHttpServer(zip, "/mod.zip");
        var mod = SteamMod("SteamOk", server.Url);
        _dbRows.Add(new ModConfiguration { Id = 0, ModName = "SteamOk", ModType = "full" });
        var configs = new List<ModConfiguration> { mod };
        var log = new RecordingDiagnosticsOutput();

        var result = await new ModManager(new ConfigurationBuilder().Build())
            .ModifyAsync(mod, configs, Progress(), log, new ModManagerUserCallbacks(), "steam");

        var target = Path.Combine(Root, "SteamOk");
        Assert.True(result.Success, Failure(result, log));
        Assert.Equal("vanilla", File.ReadAllText(Path.Combine(target, "Among Us.exe")));
        Assert.Equal("plugin", File.ReadAllText(Path.Combine(target, "BepInEx", "plugins", "Mod.dll")));
        var row = Assert.Single(_savedRows);
        Assert.Equal(target, row.InstallPath);
        Assert.Equal(target, mod.InstallPath);
        var map = await InstallationMapManager.LoadInstallationMapAsync(target);
        Assert.NotNull(map);
        Assert.Equal("steam", map!.Platform);
        Assert.Equal(server.Url, map.FullMod!.InstalledFrom);
        Assert.Equal(target, map.FullMod.InstallPath);
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task Steam_InstallFullModToPath_Success_WritesMapV1ButNoDbRow()
    {
        UseVanillaApi();
        SeedVanillaCache();
        using var server = new SingleResponseHttpServer(Zip(("winhttp.dll", "loader"), ("BepInEx/plugins/Mod.dll", "plugin")), "/mod.zip");
        var target = Path.Combine(Root, "instances", "Inst");
        var log = new RecordingDiagnosticsOutput();

        var result = await new ModManager(new ConfigurationBuilder().Build()).InstallFullModToPathAsync(
            SteamMod("Inst", server.Url), target, Progress(), log, new ModManagerUserCallbacks(), "steam");

        Assert.True(result.Success, Failure(result, log));
        Assert.Empty(_savedRows);
        Assert.Equal("steam", (await InstallationMapManager.LoadInstallationMapAsync(target))!.Platform);
    }

    [Fact]
    public async Task Steam_InstallFullModToPath_NonEmptyTarget_ThrowsAfterDownloadAndKeepsFiles()
    {
        using var server = new SingleResponseHttpServer(Zip(("winhttp.dll", "loader")), "/mod.zip");
        var target = Path.Combine(Root, "instances", "Busy");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "user.txt"), "dane");

        await Assert.ThrowsAsync<IOException>(() => new ModManager(new ConfigurationBuilder().Build()).InstallFullModToPathAsync(
            SteamMod("Busy", server.Url), target, Progress(), new RecordingDiagnosticsOutput(), new ModManagerUserCallbacks(), "steam"));

        Assert.Equal("dane", File.ReadAllText(Path.Combine(target, "user.txt")));
        AssertNoInstallTempLeft();
    }

    [Theory]
    [InlineData(WrongSha)]
    [InlineData("nie-hash")]
    public async Task Steam_ShaFromHeaderMismatchOrMalformed_AsksForRetryAndDeclineStopsBeforeTarget(string headerSha)
    {
        using var server = new SingleResponseHttpServer(Zip(("winhttp.dll", "loader")), "/mod.zip",
            new[] { new KeyValuePair<string, string>("X-SUSModder-SHA256", headerSha) });
        string? asked = null;
        var callbacks = new ModManagerUserCallbacks
        {
            ConfirmAsync = (message, _) => { asked = message; return Task.FromResult(false); }
        };
        var log = new RecordingDiagnosticsOutput();

        var result = await new ModManager(new ConfigurationBuilder().Build()).ModifyAsync(
            SteamMod("ShaSteam", server.Url), new List<ModConfiguration>(), Progress(), log, callbacks, "steam");

        Assert.False(result.Success);
        Assert.Equal("ModOperations.Install.Errors.InstallAborted", result.ErrorMessage);
        Assert.Null(result.ErrorCode);
        Assert.Contains("ModOperations.Install.Prompts.ModDownloadRetry", asked);
        Assert.Contains(log.Messages, l => l.Contains("Błąd weryfikacji SHA256", StringComparison.Ordinal));
        Assert.False(Directory.Exists(Path.Combine(Root, "ShaSteam")));
        Assert.Empty(_savedRows);
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task Steam_ShaFromHeaderMatches_Installs()
    {
        UseVanillaApi();
        SeedVanillaCache();
        var zip = Zip(("winhttp.dll", "loader"), ("BepInEx/plugins/Mod.dll", "plugin"));
        using var server = new SingleResponseHttpServer(zip, "/mod.zip",
            new[] { new KeyValuePair<string, string>("X-SUSModder-SHA256", Sha256Verifier.ComputeHex(zip).ToUpperInvariant()) });
        var log = new RecordingDiagnosticsOutput();

        var result = await new ModManager(new ConfigurationBuilder().Build()).ModifyAsync(
            SteamMod("ShaOk", server.Url), new List<ModConfiguration>(), Progress(), log, new ModManagerUserCallbacks(), "steam");

        Assert.True(result.Success, Failure(result, log));
        Assert.Contains(log.Messages, l => l.Contains("SHA256 OK", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Steam_InvalidArchive_FailsAfterVanillaAndLeavesVanillaInTarget()
    {
        UseVanillaApi();
        SeedVanillaCache();
        using var server = new SingleResponseHttpServer("<html>nie zip</html>"u8.ToArray(), "/mod.zip");
        var log = new RecordingDiagnosticsOutput();

        var result = await new ModManager(new ConfigurationBuilder().Build()).ModifyAsync(
            SteamMod("BadZip", server.Url), new List<ModConfiguration>(), Progress(), log, new ModManagerUserCallbacks(), "steam");

        Assert.False(result.Success);
        Assert.Equal("ModOperations.Install.Errors.ExtractFailed", result.ErrorMessage);
        // Steam nie ma katalogu roboczego: vanilla zostaje w celu (transakcja UI ją wycofuje).
        Assert.True(File.Exists(Path.Combine(Root, "BadZip", "Among Us.exe")));
        Assert.Empty(_savedRows);
        Assert.Null(await InstallationMapManager.LoadInstallationMapAsync(Path.Combine(Root, "BadZip")));
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task Steam_EmptyArchive_FailsWithNoFiles()
    {
        UseVanillaApi();
        SeedVanillaCache();
        using var server = new SingleResponseHttpServer(Zip(), "/mod.zip");

        var result = await new ModManager(new ConfigurationBuilder().Build()).ModifyAsync(
            SteamMod("EmptyZip", server.Url), new List<ModConfiguration>(), Progress(), new RecordingDiagnosticsOutput(),
            new ModManagerUserCallbacks(), "steam");

        Assert.False(result.Success);
        Assert.Equal("ModOperations.Install.Errors.NoFilesToCopy", result.ErrorMessage);
        Assert.Empty(_savedRows);
    }

    [Fact]
    public async Task Steam_AmbiguousLayout_TakesFirstFolder()
    {
        UseVanillaApi();
        SeedVanillaCache();
        using var server = new SingleResponseHttpServer(Zip(("FolderA/a.txt", "a"), ("FolderB/b.txt", "b")), "/mod.zip");
        var log = new RecordingDiagnosticsOutput();

        var result = await new ModManager(new ConfigurationBuilder().Build()).ModifyAsync(
            SteamMod("Ambiguous", server.Url), new List<ModConfiguration>(), Progress(), log, new ModManagerUserCallbacks(), "steam");

        Assert.True(result.Success, Failure(result, log));
        Assert.Equal("a", File.ReadAllText(Path.Combine(Root, "Ambiguous", "a.txt")));
        Assert.False(File.Exists(Path.Combine(Root, "Ambiguous", "b.txt")));
    }

    // ===================== Epic: EpicVersionManager.ModifyEpicAsync =====================

    [Fact]
    public async Task Epic_ModifyEpicAsync_Success_WritesDbRowMapV1AndRaisesCompleted()
    {
        var game = Path.Combine(Root, "EpicOk", "AmongUs");
        _dbRows.Add(new ModConfiguration { Id = 0, ModName = "EpicOk", ModType = "full" });
        var ui = new RecordingEpicUserInteraction();
        var manager = EpicManager(ui, Zip(("winhttp.dll", "loader"), ("BepInEx/plugins/Mod.dll", "plugin")));
        ModConfiguration? completed = null;
        manager.InstallationCompleted += m => completed = m;
        var mod = EpicMod("EpicOk", game);

        Assert.True(await manager.ModifyEpicAsync(mod));

        Assert.Null(manager.LastFailureCode);
        Assert.Empty(ui.Errors);
        Assert.Same(mod, completed);
        Assert.Equal("plugin", File.ReadAllText(Path.Combine(game, "BepInEx", "plugins", "Mod.dll")));
        Assert.Equal(game, Assert.Single(_savedRows).InstallPath);
        var map = await InstallationMapManager.LoadInstallationMapAsync(game);
        Assert.Equal("epic", map!.Platform);
        Assert.Equal(mod.GitHubRepoOrLink, map.FullMod!.InstalledFrom);
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task Epic_ModifyEpicAsync_ShaMismatch_FailsWithHashCodeAndTouchesNothing()
    {
        var zip = Zip(("winhttp.dll", "loader"));
        UseCatalogApi(WrongSha);
        var game = Path.Combine(Root, "EpicSha", "AmongUs");
        var ui = new RecordingEpicUserInteraction();
        var manager = EpicManager(ui, zip);
        var completed = false;
        manager.InstallationCompleted += _ => completed = true;

        Assert.False(await manager.ModifyEpicAsync(EpicMod("EpicSha", game, id: 10)));

        Assert.Equal(DownloadVerificationCodes.HashMismatch, manager.LastFailureCode);
        Assert.Equal(DownloadVerificationCodes.HashMismatch, Assert.Single(ui.Errors));
        Assert.False(completed);
        Assert.False(Directory.Exists(game));
        Assert.Empty(_savedRows);
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task Epic_ModifyEpicAsync_MalformedSha_IsTreatedAsMissingAndInstalls()
    {
        UseCatalogApi("nie-hash");
        var game = Path.Combine(Root, "EpicMalformed", "AmongUs");
        var manager = EpicManager(new RecordingEpicUserInteraction(), Zip(("winhttp.dll", "loader"), ("BepInEx/core/a.dll", "a")));

        Assert.True(await manager.ModifyEpicAsync(EpicMod("EpicMalformed", game, id: 10)), EpicFailure(manager));
        Assert.True(File.Exists(Path.Combine(game, "winhttp.dll")));
    }

    [Fact]
    public async Task Epic_ModifyEpicAsync_ShaMatches_Installs()
    {
        var zip = Zip(("winhttp.dll", "loader"), ("BepInEx/core/a.dll", "a"));
        UseCatalogApi(Sha256Verifier.ComputeHex(zip).ToUpperInvariant());
        var game = Path.Combine(Root, "EpicShaOk", "AmongUs");
        var manager = EpicManager(new RecordingEpicUserInteraction(), zip);

        Assert.True(await manager.ModifyEpicAsync(EpicMod("EpicShaOk", game, id: 10)), EpicFailure(manager));
        Assert.Null(manager.LastFailureCode);
    }

    [Fact]
    public async Task Epic_ModifyEpicAsync_DownloadFails_ShowsErrorWithoutCode()
    {
        var game = Path.Combine(Root, "EpicNoNet", "AmongUs");
        var ui = new RecordingEpicUserInteraction();
        var manager = new EpicVersionManager(new RecordingDiagnosticsOutput(), ui);
        manager.ContentFetcher = _ => throw new HttpRequestException("connection reset");

        Assert.False(await manager.ModifyEpicAsync(EpicMod("EpicNoNet", game)));

        Assert.Null(manager.LastFailureCode);
        Assert.StartsWith("GameLaunch.Epic.Errors.ModDownloadFailed|", Assert.Single(ui.Errors));
        Assert.False(Directory.Exists(game));
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task Epic_ModifyEpicAsync_InvalidArchive_ShowsExtractionError()
    {
        var game = Path.Combine(Root, "EpicBadZip", "AmongUs");
        var ui = new RecordingEpicUserInteraction();
        var manager = EpicManager(ui, "<html>nie zip</html>"u8.ToArray());

        Assert.False(await manager.ModifyEpicAsync(EpicMod("EpicBadZip", game)));

        Assert.Equal("ModOperations.Install.Errors.ExtractFailed", Assert.Single(ui.Errors));
        Assert.Null(manager.LastFailureCode);
        AssertNoStagingLeft(game);
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task Epic_ModifyEpicAsync_EmptyArchive_ShowsNoFiles()
    {
        var game = Path.Combine(Root, "EpicEmpty", "AmongUs");
        var ui = new RecordingEpicUserInteraction();
        var manager = EpicManager(ui, Zip());

        Assert.False(await manager.ModifyEpicAsync(EpicMod("EpicEmpty", game)));

        Assert.Equal("ModOperations.Install.Errors.NoFilesToCopy", Assert.Single(ui.Errors));
        Assert.Empty(_savedRows);
        AssertNoStagingLeft(game);
    }

    [Fact]
    public async Task Epic_ModifyEpicAsync_AmbiguousLayout_TakesFirstFolder()
    {
        var game = Path.Combine(Root, "EpicAmbiguous", "AmongUs");
        var manager = EpicManager(new RecordingEpicUserInteraction(), Zip(("FolderA/a.txt", "a"), ("FolderB/b.txt", "b")));

        Assert.True(await manager.ModifyEpicAsync(EpicMod("EpicAmbiguous", game)));

        Assert.Equal("a", File.ReadAllText(Path.Combine(game, "a.txt")));
        Assert.False(File.Exists(Path.Combine(game, "b.txt")));
    }

    [Fact]
    public async Task Epic_ModifyEpicAsync_PreparedTarget_CopiesInPlaceAndKeepsOtherFiles()
    {
        // Transakcja przygotowała cel; instalator kopiuje bez katalogu roboczego i niczego w nim nie kasuje.
        var game = Path.Combine(Root, "EpicPrepared", "AmongUs");
        Directory.CreateDirectory(game);
        File.WriteAllText(Path.Combine(game, "keep.txt"), "zostaje");
        File.WriteAllText(Path.Combine(game, "winhttp.dll"), "stary");
        var manager = EpicManager(new RecordingEpicUserInteraction(), Zip(("winhttp.dll", "nowy"), ("BepInEx/core/a.dll", "a")));
        manager.PreparedInstallTarget = game;

        Assert.True(await manager.ModifyEpicAsync(EpicMod("EpicPrepared", game)), EpicFailure(manager));

        Assert.Equal("nowy", File.ReadAllText(Path.Combine(game, "winhttp.dll")));
        Assert.Equal("zostaje", File.ReadAllText(Path.Combine(game, "keep.txt")));
        AssertNoStagingLeft(game);
    }

    [Fact]
    public async Task Epic_ModifyEpicAsync_OnlyRootFilesWithoutBepInEx_IsRejectedAsNoFiles()
    {
        // Wariant łagodny (ModManager/EVM): bez katalogu BepInEx i bez podkatalogów nie ma czego kopiować.
        var ui = new RecordingEpicUserInteraction();
        var manager = EpicManager(ui, Zip(("winhttp.dll", "loader")));

        Assert.False(await manager.ModifyEpicAsync(EpicMod("EpicRootOnly", Path.Combine(Root, "EpicRootOnly", "AmongUs"))));
        Assert.Equal("ModOperations.Install.Errors.NoFilesToCopy", Assert.Single(ui.Errors));
    }

    // ===================== Epic instancje: EpicModInstaller =====================

    [Fact]
    public async Task EpicInstance_Success_WritesNoDbRowAndNoMap()
    {
        var target = Path.Combine(Root, "PackOk");
        var installer = new EpicModInstaller(HttpReturning(Zip(("winhttp.dll", "loader"))));

        var result = await installer.InstallAsync(InstanceMod(), target, Progress(), new RecordingDiagnosticsOutput(),
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(File.Exists(Path.Combine(target, "AmongUs", "winhttp.dll")));
        Assert.Empty(_savedRows);
        Assert.Null(await InstallationMapManager.LoadInstallationMapAsync(Path.Combine(target, "AmongUs")));
        Assert.Null(await InstallationMapManager.LoadInstallationMapAsync(target));
        AssertNoInstallTempLeft();
    }

    [Theory]
    [InlineData(WrongSha)]
    [InlineData("nie-hash")]
    public async Task EpicInstance_ShaMismatchOrMalformed_FailsWithShaCode(string sha)
    {
        var zip = Zip(("winhttp.dll", "loader"));
        UseCatalogApi(sha);
        var target = Path.Combine(Root, "PackSha");

        var result = await new EpicModInstaller(HttpReturning(zip)).InstallAsync(
            InstanceMod(id: 10), target, Progress(), new RecordingDiagnosticsOutput(), TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_full_mod_sha256_mismatch", result.ErrorMessage);
        Assert.False(Directory.Exists(target));
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task EpicInstance_ShaMatchesCaseInsensitive_Installs()
    {
        var zip = Zip(("winhttp.dll", "loader"));
        UseCatalogApi(Sha256Verifier.ComputeHex(zip).ToUpperInvariant());

        var result = await new EpicModInstaller(HttpReturning(zip)).InstallAsync(
            InstanceMod(id: 10), Path.Combine(Root, "PackShaOk"), Progress(), new RecordingDiagnosticsOutput(),
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
    }

    [Fact]
    public async Task EpicInstance_OnlyRootFiles_AreInstalled()
    {
        // Wariant ścisły (instancje): pliki w korzeniu archiwum to jednoznaczny układ.
        var target = Path.Combine(Root, "PackRootOnly");
        var result = await new EpicModInstaller(HttpReturning(Zip(("winhttp.dll", "loader")))).InstallAsync(
            InstanceMod(), target, Progress(), new RecordingDiagnosticsOutput(), TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("loader", File.ReadAllText(Path.Combine(target, "AmongUs", "winhttp.dll")));
    }

    [Fact]
    public async Task EpicInstance_InvalidArchive_FailsWithGenericEpicCode()
    {
        var result = await new EpicModInstaller(HttpReturning("<html>nie zip</html>"u8.ToArray())).InstallAsync(
            InstanceMod(), Path.Combine(Root, "PackBad"), Progress(), new RecordingDiagnosticsOutput(),
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_epic_install_failed", result.ErrorMessage);
        AssertNoInstallTempLeft();
    }

    [Fact]
    public async Task EpicInstance_EmptyArchive_FailsWithNoFilesCode()
    {
        var result = await new EpicModInstaller(HttpReturning(Zip())).InstallAsync(
            InstanceMod(), Path.Combine(Root, "PackEmpty"), Progress(), new RecordingDiagnosticsOutput(),
            TestContext.Current.CancellationToken);

        Assert.Equal("mod_pack_full_mod_no_files", result.ErrorMessage);
    }

    [Fact]
    public async Task EpicInstance_DoesNotSendDownloadToken()
    {
        HttpRequestMessage? seen = null;
        var installer = new EpicModInstaller(new HttpClient(new FakeHandler(r => { seen = r; return Ok(Zip(("winhttp.dll", "x"))); })));

        await installer.InstallAsync(InstanceMod(), Path.Combine(Root, "PackToken"), Progress(), new RecordingDiagnosticsOutput(),
            TestContext.Current.CancellationToken);

        Assert.NotNull(seen);
        Assert.Null(seen!.Headers.Authorization);
        Assert.False(seen.Headers.Contains("Authorization"));
    }

    // ===================== pomocnicze =====================

    private static ModConfiguration SteamMod(string name, string url) => new()
    {
        Id = 0, ModName = name, ModType = "full", ModVersion = "1.0.0", AmongVersion = AmongVersion, GitHubRepoOrLink = url
    };

    private static ModConfiguration EpicMod(string name, string gameDirectory, int id = 0) => new()
    {
        Id = id, ModName = name, ModType = "full", ModVersion = "5.5.0", InstallPath = gameDirectory,
        GitHubRepoOrLink = "https://example.invalid/" + name + ".zip"
    };

    private static ModConfiguration InstanceMod(int id = 0) => new()
    {
        Id = id, ModName = "Town of Us", ModType = "full", ModVersion = "5.5.0", EpicGitHubRepoOrLink = "https://mods.example.test/epic.zip"
    };

    private readonly RecordingDiagnosticsOutput _epicLog = new();

    private EpicVersionManager EpicManager(RecordingEpicUserInteraction ui, byte[] archive)
    {
        var manager = new EpicVersionManager(_epicLog, ui);
        manager.ContentFetcher = _ => Task.FromResult<Stream>(new MemoryStream(archive));
        return manager;
    }

    private static HttpClient HttpReturning(byte[] body) => new(new FakeHandler(_ => Ok(body)));

    private static HttpResponseMessage Ok(byte[] body) => new(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(responder(request));
    }

    private sealed class RecordingEpicUserInteraction : IEpicUserInteraction
    {
        public List<string> Errors { get; } = new();
        public bool Confirm(string message) => false;
        public void ShowError(string message) => Errors.Add(message);
        public string? Prompt(string message, string title = "") => null;
        public Task<string?> ShowEpicAuthDialogAsync(string browserUrl) => Task.FromResult<string?>(null);
    }

    private static PrivateSimpleProgressReporter Progress() => new(_ => { });

    /// <summary>Wariant z katalogu (Id 10) z podanym SHA; URL nie ma znaczenia, bo transport jest podstawiony.</summary>
    private static void UseCatalogApi(string sha)
    {
        var api = new Mock<ISUSModderApiClient>();
        api.SetupGet(x => x.BaseUrl).Returns("https://api.example/v2");
        api.Setup(x => x.GetCatalogModDetailAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogModDetailDto>
            {
                StatusCode = 200,
                Data = new CatalogModDetailDto
                {
                    Id = 10,
                    CurrentVersion = "5.5.0",
                    Variants = new List<CatalogModVariantDto>
                    {
                        new() { Platform = "epic", Architecture = "x64", Version = "5.5.0", Sha256 = sha }
                    }
                }
            });
        api.Setup(x => x.BuildModDownloadUrl(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns("https://mods.example.test/catalog-epic.zip");
        SUSModderApiClientProvider.SetDefault(api.Object);
    }

    private static void UseVanillaApi()
    {
        var api = new Mock<ISUSModderApiClient>();
        api.SetupGet(x => x.BaseUrl).Returns("https://api.example/v2");
        api.Setup(x => x.GetAmongUsVersionAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<AmongUsVersionDto> { StatusCode = 404 });
        api.Setup(x => x.GetAmongUsVersionsAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<List<AmongUsVersionDto>> { StatusCode = 200, Data = new() });
        SUSModderApiClientProvider.SetDefault(api.Object);
    }

    /// <summary>Vanilla Steam z lokalnego cache'a: provider kopiuje go do celu bez pobierania.</summary>
    private void SeedVanillaCache()
    {
        var storageVersion = AmongUsVersionHelper.ToStorageVersion(AmongUsVersionHelper.NormalizeAmongVersion(AmongVersion));
        var extracted = VanillaCacheService.GetExtractedPath(VanillaCacheService.GetVanillaRoot(Root), storageVersion);
        Directory.CreateDirectory(Path.Combine(extracted, "Among Us_Data"));
        File.WriteAllText(Path.Combine(extracted, "Among Us.exe"), "vanilla");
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

    private void AssertNoInstallTempLeft()
    {
        var tempRoot = Path.Combine(Root, "temp");
        Assert.True(!Directory.Exists(tempRoot) || Directory.GetFileSystemEntries(tempRoot).Length == 0,
            "katalog tymczasowy instalacji powinien być posprzątany");
    }

    private static void AssertNoStagingLeft(string game)
    {
        var parent = Path.GetDirectoryName(game)!;
        Assert.False(Directory.Exists(parent) && Directory.GetDirectories(parent, "*.staging-*").Length > 0);
    }

    private string EpicFailure(EpicVersionManager manager) =>
        $"{manager.LastFailureCode}{Environment.NewLine}{string.Join(Environment.NewLine, _epicLog.Messages)}";

    private static string Failure(ModInstallResult result, RecordingDiagnosticsOutput log) =>
        $"{result.ErrorMessage}{Environment.NewLine}{string.Join(Environment.NewLine, log.Messages)}";

    public void Dispose()
    {
        PathSettings.SetCustomPath(_previousModsInstallPath);
        if (_previousApiClient is null)
            SUSModderApiClientProvider.ResetForTests();
        else
            SUSModderApiClientProvider.SetDefault(_previousApiClient);
        UserSettingsService.ResetDefaultRepositoryForTests();
        _temp.Dispose();
    }
}
