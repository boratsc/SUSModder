using System.IO.Compression;
using Microsoft.Extensions.Configuration;
using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
using SUSModder.Core.Configuration;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Services;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.GameIntegration;

/// <summary>
/// Prawdziwa ścieżka instalacji Steam (<see cref="ModManager.InstallFullModToPathAsync"/>) do końca:
/// po instalacji loader musi leżeć OBOK "Among Us.exe" w katalogu instancji, a nie w zagnieżdżonym
/// wrapperze. Bez zainstalowanego Steam i bez sieci — vanilla jest podstawiona poprawnym cache'em
/// "Among Us - Vanilla/extracted/&lt;wersja&gt;", a archiwum moda serwuje lokalny serwer na 127.0.0.1.
/// </summary>
public sealed class ModManagerSteamInstallPathTests : IDisposable
{
    private const string AmongVersion = "2026.9.29";

    private readonly string _modsRoot;
    private readonly string _previousModsInstallPath;
    private readonly ISUSModderApiClient? _previousApiClient;

    public ModManagerSteamInstallPathTests()
    {
        // Ścieżka Steam czyta ustawienia przez "new UserSettingsService()"; bez repozytorium
        // sięgnęłaby do %APPDATA% użytkownika i mogłaby go nadpisać.
        UserSettingsService.SetDefaultRepository(new InMemorySettingsRepository());

        _previousModsInstallPath = PathSettings.ModsInstallPath;
        _previousApiClient = SUSModderApiClientProvider.TryGetDefault();

        _modsRoot = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_modsRoot);
        PathSettings.SetCustomPath(_modsRoot);

        SeedVanillaCache();
    }

    [Fact]
    public void ResolveDefaultInstallDirectory_UsesValidatedModsRoot()
    {
        Assert.Equal(Path.Combine(_modsRoot, "Example"), ModManager.ResolveDefaultInstallDirectory("Example"));
    }

    [Fact]
    public async Task ModifyEpicAsync_ReplacesSavedCustomGameDirectory_NotDefault()
    {
        var custom = Path.Combine(_modsRoot, "custom", "AmongUs");
        var defaultGame = Path.Combine(_modsRoot, "Example", "AmongUs");
        Directory.CreateDirectory(defaultGame);
        File.WriteAllText(Path.Combine(defaultGame, "old.txt"), "default");
        var manager = new EpicVersionManager(new RecordingDiagnosticsOutput(), new NullEpicUserInteraction());
        manager.ContentFetcher = _ => Task.FromResult<Stream>(new MemoryStream(new byte[] { 1, 2, 3 }));
        var mod = new ModConfiguration { Id = 0, ModName = "Example", InstallPath = custom, GitHubRepoOrLink = "https://example.invalid/mod.zip" };

        Assert.False(await manager.ModifyEpicAsync(mod)); // invalid archive stops before configuration writes
        // SUS-27: pierwszy, pusty cel (custom) jest dozwolony — instalator go nie kasuje, a archiwum
        // jest błędne, więc cel nie dostaje żadnych plików (SUS-67: kopiowanie idzie przez katalog roboczy,
        // więc cel może w ogóle nie powstać). Katalog domyślny nie jest dotykany.
        Assert.False(Directory.Exists(custom) && Directory.EnumerateFileSystemEntries(custom).Any());
        Assert.Equal("default", File.ReadAllText(Path.Combine(defaultGame, "old.txt")));
    }


    [Fact]
    public async Task ModifyEpicAsync_InvalidArchive_PreservesExistingInstallation()
    {
        var gameDirectory = Path.Combine(_modsRoot, "preserve", "AmongUs");
        Directory.CreateDirectory(gameDirectory);
        var marker = Path.Combine(gameDirectory, "user-data.txt");
        File.WriteAllText(marker, "preserve me");
        var manager = new EpicVersionManager(new RecordingDiagnosticsOutput(), new NullEpicUserInteraction());
        manager.ContentFetcher = _ => Task.FromResult<Stream>(new MemoryStream(new byte[] { 1, 2, 3 }));
        var mod = new ModConfiguration { Id = 0, ModName = "Example", InstallPath = gameDirectory, GitHubRepoOrLink = "https://example.invalid/mod.zip" };

        Assert.False(await manager.ModifyEpicAsync(mod));
        Assert.Equal("preserve me", File.ReadAllText(marker));
    }

    [Fact]
    public async Task InstallFullModToPathAsync_LoaderNestedUnderBepInExX64_CopiesLoaderNextToGameExecutable()
    {
        // Archiwum CDN ToU Mira 1.7.9-beta2: overlay leży w "BepInEx/x64/", nie w korzeniu zipa.
        var zipBytes = CreateZip(
            ("BepInEx/x64/doorstop_config.ini", "doorstop"),
            ("BepInEx/x64/winhttp.dll", "winhttp"),
            ("BepInEx/x64/dotnet/hostfxr.dll", "hostfxr"),
            ("BepInEx/x64/BepInEx/core/BepInEx.dll", "bepinex-core"),
            ("BepInEx/x64/BepInEx/plugins/TownOfUsMira.dll", "mod"));

        var (result, log, target) = await InstallAsync("TownOfUsMira", zipBytes);

        Assert.True(result.Success, Failure(result, log));
        Assert.Equal("winhttp", File.ReadAllText(Path.Combine(target, "winhttp.dll")));
        Assert.Equal("doorstop", File.ReadAllText(Path.Combine(target, "doorstop_config.ini")));
        Assert.Equal("bepinex-core", File.ReadAllText(Path.Combine(target, "BepInEx", "core", "BepInEx.dll")));
        Assert.Equal("mod", File.ReadAllText(Path.Combine(target, "BepInEx", "plugins", "TownOfUsMira.dll")));
        Assert.Equal("hostfxr", File.ReadAllText(Path.Combine(target, "dotnet", "hostfxr.dll")));

        // Błąd, który poprawka usuwa: wrapper "BepInEx/x64" skopiowany jako całość nakładki.
        Assert.False(Directory.Exists(Path.Combine(target, "BepInEx", "x64")));

        // Vanilla instalacji nie mogła zostać nadpisana ani usunięta.
        Assert.Equal("vanilla", File.ReadAllText(Path.Combine(target, "Among Us.exe")));
        Assert.True(Directory.Exists(Path.Combine(target, "Among Us_Data")));

        // Izolacja testu: vanilla z lokalnego cache'a, archiwum z lokalnego serwera — bez sieci.
        Assert.Contains(log.Messages, message => message.Contains("[Vanilla] Cache hit", StringComparison.Ordinal));
        Assert.Contains(log.Messages, message => message.Contains("127.0.0.1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task InstallFullModToPathAsync_ClassicOverlayInArchiveRoot_CopiesLoaderNextToGameExecutable()
    {
        // Najpopularniejszy istniejący format musi działać dokładnie jak przed poprawką.
        var zipBytes = CreateZip(
            ("doorstop_config.ini", "doorstop"),
            ("winhttp.dll", "winhttp"),
            ("BepInEx/core/BepInEx.dll", "bepinex-core"),
            ("BepInEx/plugins/Escobarland.dll", "mod"),
            ("dotnet/hostfxr.dll", "hostfxr"));

        var (result, log, target) = await InstallAsync("Escobarland", zipBytes);

        Assert.True(result.Success, Failure(result, log));
        Assert.Equal("winhttp", File.ReadAllText(Path.Combine(target, "winhttp.dll")));
        Assert.Equal("bepinex-core", File.ReadAllText(Path.Combine(target, "BepInEx", "core", "BepInEx.dll")));
        Assert.True(File.Exists(Path.Combine(target, "Among Us.exe")));
    }

    private async Task<(ModInstallResult Result, RecordingDiagnosticsOutput Log, string Target)> InstallAsync(
        string instanceName,
        byte[] zipBytes)
    {
        using var server = new SingleResponseHttpServer(zipBytes, "/artifact.dll");
        UseApiClient();

        var target = Path.Combine(_modsRoot, "instances", instanceName);
        var log = new RecordingDiagnosticsOutput();

        var mod = new ModConfiguration
        {
            // Id = 0 ⇒ ModDownloadUrlBuilder używa GitHubRepoOrLink wprost, więc archiwum pobiera
            // się z lokalnego serwera, a nie z CDN.
            Id = 0,
            ModName = instanceName,
            ModType = "full",
            ModVersion = "1.7.9-beta2",
            AmongVersion = AmongVersion,
            GitHubRepoOrLink = server.Url
        };

        var manager = new ModManager(new ConfigurationBuilder().Build());
        var result = await manager.InstallFullModToPathAsync(
            mod,
            target,
            new PrivateSimpleProgressReporter(_ => { }),
            log,
            new ModManagerUserCallbacks(),
            mode: "steam");

        return (result, log, target);
    }

    private static void UseApiClient()
    {
        var api = new Mock<ISUSModderApiClient>();
        api.SetupGet(x => x.BaseUrl).Returns("https://api.example/v2");
        api
            .Setup(x => x.GetAmongUsVersionAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<AmongUsVersionDto> { StatusCode = 404 });
        api
            .Setup(x => x.GetAmongUsVersionsAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<List<AmongUsVersionDto>> { StatusCode = 200, Data = new() });

        SUSModderApiClientProvider.SetDefault(api.Object);
    }

    /// <summary>
    /// Podstawia pobranie gry vanilla: provider traktuje taki katalog jako ważny cache i kopiuje
    /// go do instancji bez żadnego pobierania.
    /// </summary>
    private void SeedVanillaCache()
    {
        var storageVersion = AmongUsVersionHelper.ToStorageVersion(
            AmongUsVersionHelper.NormalizeAmongVersion(AmongVersion));
        var extracted = VanillaCacheService.GetExtractedPath(
            VanillaCacheService.GetVanillaRoot(_modsRoot), storageVersion);

        Directory.CreateDirectory(Path.Combine(extracted, "Among Us_Data"));
        File.WriteAllText(Path.Combine(extracted, "Among Us.exe"), "vanilla");
    }

    private static string Failure(ModInstallResult result, RecordingDiagnosticsOutput log) =>
        $"{result.ErrorMessage}{Environment.NewLine}{string.Join(Environment.NewLine, log.Messages)}";

    private static byte[] CreateZip(params (string Path, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            foreach (var (path, content) in entries)
            {
                using var entryStream = archive.CreateEntry(path).Open();
                using var writer = new StreamWriter(entryStream);
                writer.Write(content);
            }
        }

        return ms.ToArray();
    }

    public void Dispose()
    {
        PathSettings.SetCustomPath(_previousModsInstallPath);

        if (_previousApiClient is null)
            SUSModderApiClientProvider.ResetForTests();
        else
            SUSModderApiClientProvider.SetDefault(_previousApiClient);

        UserSettingsService.ResetDefaultRepositoryForTests();

        try
        {
            if (Directory.Exists(_modsRoot))
                Directory.Delete(_modsRoot, recursive: true);
        }
        catch (IOException)
        {
            // pozostałość w katalogu tymczasowym testów
        }
    }
}
