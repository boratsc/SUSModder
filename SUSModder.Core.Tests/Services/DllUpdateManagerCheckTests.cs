using System.Net;
using System.Reflection;
using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// SUS-72 transza 5: DllUpdateManager (wykrywanie aktualizacji DLL w wielu lokalizacjach, aktualizacja,
/// podział na automatyczne i ręczne). Lokalizacje to prawdziwe katalogi tymczasowe z mapami instalacji,
/// katalog jest atrapą, odpowiedzi serwera rozstrzygającego wydania są atrapą.
/// </summary>
[Collection("Mod pack installation")]
public class DllUpdateManagerCheckTests : IDisposable
{
    private readonly TempDirectory _temp = new("dll-update-manager");
    private readonly object? _previousRepository;
    private readonly List<ModConfiguration> _local = new();
    private readonly Mock<ISUSModderApiClient> _api = new();
    private readonly RecordingDiagnosticsOutput _log = new();
    private List<ModConfiguration>? _remote = new();
    private Exception? _remoteThrows;

    public DllUpdateManagerCheckTests()
    {
        _previousRepository = RepositoryField.GetValue(null);
        var repo = new Mock<IModRepository>();
        repo.Setup(r => r.GetAllMods()).Returns(() => _local);
        ConfigManager.SetRepository(repo.Object);
    }

    public void Dispose()
    {
        RepositoryField.SetValue(null, _previousRepository);
        _temp.Dispose();
    }

    private static FieldInfo RepositoryField =>
        typeof(ConfigManager).GetField("_modRepository", BindingFlags.NonPublic | BindingFlags.Static)!;

    private sealed class FakeConfigService(Func<Task<List<ModConfiguration>?>> load) : ConfigService
    {
        public override Task<List<ModConfiguration>?> LoadConfigFromApiAsync(IDiagnosticsOutput? log = null) => load();
    }

    private DllUpdateManager Manager()
    {
        var config = new FakeConfigService(() =>
            _remoteThrows != null ? throw _remoteThrows : Task.FromResult(_remote));
        return new DllUpdateManager(new DllModificationService(config, _log), config, _log, new DllReleaseResolver(_api.Object));
    }

    private static ModConfiguration RemoteDll(int id = 20, string name = "Alpha") => new()
    {
        Id = id, ModName = name, ModType = "dll", ModVersion = "2.0", DllInstallPath = "plugins",
        GitHubRepoOrLink = $"https://example.test/{name}.dll"
    };

    /// <summary>Mod FULL z zainstalowanym DLL: plik DLL na dysku i wpis w mapie instalacji.</summary>
    private async Task<ModConfiguration> InstallFullWithDllAsync(string name, ModConfiguration dll, string dllVersion,
        bool autoUpdate = false, bool dllFileOnDisk = true, bool dllInMap = true, string amongVersion = "2026.8.18")
    {
        var path = Path.Combine(_temp.Path, name);
        Directory.CreateDirectory(Path.Combine(path, "BepInEx", "plugins"));
        if (dllFileOnDisk)
            File.WriteAllText(Path.Combine(path, "BepInEx", "plugins", $"{dll.ModName}.dll"), "dll");
        var map = new InstallationMap
        {
            FullMod = new FullModInstallation { ModId = 1, ModName = name, ModVersion = "1.0", AmongVersion = amongVersion, InstallPath = path }
        };
        if (dllInMap)
            map.InstalledDlls.Add(new DllModInstallation { ModId = dll.Id, ModName = dll.ModName, ModVersion = dllVersion, AutoUpdateEnabled = autoUpdate });
        await InstallationMapManager.SaveInstallationMapAsync(path, map);
        var full = new ModConfiguration { Id = 1 + _local.Count, ModName = name, ModType = "full", InstallPath = path };
        _local.Add(full);
        return full;
    }

    private void Resolves(string version, string? relation, int status = 200) =>
        _api.Setup(a => a.ResolveDllReleaseAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<DllResolveDto>
            {
                StatusCode = status,
                Data = status == 200 ? new DllResolveDto { Version = version } : null,
                Meta = new SusModderApiMeta { Relation = relation }
            });

    // ---- CheckDllUpdatesAsync ----

    [Fact]
    public async Task Check_InstalledDllWithUpgrade_ReportsLocationUpdate()
    {
        var dll = RemoteDll();
        var full = await InstallFullWithDllAsync("ToU", dll, "1.0");
        _remote = [dll];
        Resolves("2.0", "upgrade");

        var update = Assert.Single(await Manager().CheckDllUpdatesAsync("steam"));

        Assert.Equal("Alpha", update.DllMod.ModName);
        Assert.Equal("2.0", update.NewVersion);
        Assert.Equal("1.0", update.CurrentVersion);
        var location = Assert.Single(update.LocationUpdates);
        Assert.Same(full, location.FullMod);
        Assert.Equal(("1.0", "2.0", "upgrade"), (location.CurrentVersion, location.NewVersion, location.Relation));
        Assert.Equal([full], update.SelectedLocations);
    }

    [Fact]
    public async Task Check_PassesInstalledVersionAndGameVersionFromMapToResolver()
    {
        var dll = RemoteDll();
        await InstallFullWithDllAsync("ToU", dll, "1.0", amongVersion: "2026.9.9");
        _remote = [dll];
        Resolves("2.0", "upgrade");

        await Manager().CheckDllUpdatesAsync("epic");

        _api.Verify(a => a.ResolveDllReleaseAsync(20, "2026.9.9", "epic", "1.0", null, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("same")]
    [InlineData("unknown")]
    [InlineData(null)]
    public async Task Check_NonActionableRelation_ReportsNothing(string? relation)
    {
        var dll = RemoteDll();
        await InstallFullWithDllAsync("ToU", dll, "2.0");
        _remote = [dll];
        Resolves("2.0", relation);

        Assert.Empty(await Manager().CheckDllUpdatesAsync("steam"));
    }

    [Fact]
    public async Task Check_Downgrade_IsReportedAsUpdate()
    {
        var dll = RemoteDll();
        await InstallFullWithDllAsync("ToU", dll, "3.0");
        _remote = [dll];
        Resolves("2.0", "downgrade");

        Assert.Equal("downgrade", Assert.Single((await Manager().CheckDllUpdatesAsync("steam")).Single().LocationUpdates).Relation);
    }

    [Fact]
    public async Task Check_DllNotInstalledAnywhere_IsSkippedWithoutAskingServer()
    {
        var dll = RemoteDll();
        await InstallFullWithDllAsync("ToU", dll, "1.0", dllFileOnDisk: false);
        _remote = [dll];
        Resolves("2.0", "upgrade");

        Assert.Empty(await Manager().CheckDllUpdatesAsync("steam"));
        _api.Verify(a => a.ResolveDllReleaseAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string>(),
            It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Check_DllFileOnDiskButMissingFromMap_IsNotOffered()
    {
        var dll = RemoteDll();
        await InstallFullWithDllAsync("ToU", dll, "1.0", dllInMap: false);
        _remote = [dll];
        Resolves("2.0", "upgrade");

        Assert.Empty(await Manager().CheckDllUpdatesAsync("steam"));
        Assert.Contains(_log.Lines, l => l.Contains("Nie znaleziono wersji"));
    }

    [Fact]
    public async Task Check_ServerUnavailable_ReportsNothing()
    {
        var dll = RemoteDll();
        await InstallFullWithDllAsync("ToU", dll, "1.0");
        _remote = [dll];
        Resolves("", null, status: 503);

        Assert.Empty(await Manager().CheckDllUpdatesAsync("steam"));
    }

    [Fact]
    public async Task Check_NonDllRemoteMods_AreIgnored()
    {
        var dll = RemoteDll();
        await InstallFullWithDllAsync("ToU", dll, "1.0");
        _remote = [new ModConfiguration { Id = 1, ModName = "ToU", ModType = "full", ModVersion = "9.0" }];
        Resolves("2.0", "upgrade");

        Assert.Empty(await Manager().CheckDllUpdatesAsync("steam"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Check_EmptyOrNullCatalog_ReturnsEmptyList(bool isNull)
    {
        _remote = isNull ? null : new List<ModConfiguration>();

        Assert.Empty(await Manager().CheckDllUpdatesAsync("steam"));
        Assert.Contains(_log.Lines, l => l.Contains("Nie udało się pobrać danych z API"));
    }

    [Fact]
    public async Task Check_CatalogLoaderThrows_IsLoggedAndReturnsEmptyList()
    {
        _remoteThrows = new InvalidOperationException("boom");

        Assert.Empty(await Manager().CheckDllUpdatesAsync("steam"));
        Assert.Contains(_log.Lines, l => l.Contains("[ERROR]") && l.Contains("boom"));
    }

    [Fact]
    public async Task Check_TwoLocations_ReportsBothAndUsesMostCommonVersionAsCurrent()
    {
        var dll = RemoteDll();
        var a = await InstallFullWithDllAsync("A", dll, "1.0");
        var b = await InstallFullWithDllAsync("B", dll, "1.0");
        var c = await InstallFullWithDllAsync("C", dll, "1.5");
        _remote = [dll];
        Resolves("2.0", "upgrade");

        var update = Assert.Single(await Manager().CheckDllUpdatesAsync("steam"));

        Assert.Equal(3, update.LocationUpdates.Count);
        Assert.Equal("1.0", update.CurrentVersion);
        Assert.Equal([a, b, c], update.SelectedLocations);
    }

    [Fact]
    public async Task Check_LocationsAreOrderedByModName()
    {
        var dll = RemoteDll();
        await InstallFullWithDllAsync("Zeta", dll, "1.0");
        await InstallFullWithDllAsync("Alfa", dll, "1.0");
        _remote = [dll];
        Resolves("2.0", "upgrade");

        var update = Assert.Single(await Manager().CheckDllUpdatesAsync("steam"));

        Assert.Equal(["Alfa", "Zeta"], update.LocationUpdates.Select(l => l.FullMod.ModName));
    }

    [Fact]
    public async Task Check_OneCorruptMap_DoesNotHideOtherLocations()
    {
        var dll = RemoteDll();
        var good = await InstallFullWithDllAsync("Dobry", dll, "1.0");
        var bad = await InstallFullWithDllAsync("Zepsuty", dll, "1.0");
        await File.WriteAllTextAsync(Path.Combine(bad.InstallPath!, ".susmodder-install.json"), "{ nie json",
            TestContext.Current.CancellationToken);
        _remote = [dll];
        Resolves("2.0", "upgrade");

        var update = Assert.Single(await Manager().CheckDllUpdatesAsync("steam"));

        Assert.Equal([good], update.LocationUpdates.Select(l => l.FullMod));
    }

    [Fact]
    public async Task Check_UpToDateInOneLocationAndOutdatedInAnother_ListsOnlyOutdated()
    {
        var dll = RemoteDll();
        var old = await InstallFullWithDllAsync("Stary", dll, "1.0");
        await InstallFullWithDllAsync("Aktualny", dll, "2.0");
        _remote = [dll];
        _api.Setup(a => a.ResolveDllReleaseAsync(20, It.IsAny<string?>(), It.IsAny<string>(), "1.0", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<DllResolveDto> { StatusCode = 200, Data = new() { Version = "2.0" }, Meta = new() { Relation = "upgrade" } });
        _api.Setup(a => a.ResolveDllReleaseAsync(20, It.IsAny<string?>(), It.IsAny<string>(), "2.0", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<DllResolveDto> { StatusCode = 200, Data = new() { Version = "2.0" }, Meta = new() { Relation = "same" } });

        var update = Assert.Single(await Manager().CheckDllUpdatesAsync("steam"));

        Assert.Equal([old], update.LocationUpdates.Select(l => l.FullMod));
    }

    // ---- UpdateDllInLocationsAsync ----

    private static DllUpdateInfo UpdateFor(ModConfiguration dll, params (ModConfiguration Full, string NewVersion, string Relation)[] locations) =>
        new()
        {
            DllMod = dll, NewVersion = locations.FirstOrDefault().NewVersion ?? "",
            LocationUpdates = locations.Select(l => new DllLocationUpdate
                { FullMod = l.Full, CurrentVersion = "1.0", NewVersion = l.NewVersion, Relation = l.Relation }).ToList(),
            SelectedLocations = locations.Select(l => l.Full).ToList()
        };

    [Fact]
    public async Task Update_LocationWithoutInstallPath_CountsAsFailed()
    {
        var full = new ModConfiguration { Id = 1, ModName = "Bez ścieżki", ModType = "full", InstallPath = "" };
        var update = UpdateFor(RemoteDll(), (full, "2.0", "upgrade"));

        var result = await Manager().UpdateDllInLocationsAsync(update, "steam");

        Assert.Equal(("Alpha", 1, 0, 1), (result.DllName, result.TotalLocations, result.SuccessfulUpdates, result.FailedUpdates));
        Assert.Equal(["Bez ścieżki"], result.FailedLocations);
        Assert.Empty(result.UpdatedLocations);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Update_LocationWithoutResolvedVersion_CountsAsFailedWithoutInstalling(string version)
    {
        var full = new ModConfiguration { Id = 1, ModName = "ToU", ModType = "full", InstallPath = _temp.Path };
        var update = UpdateFor(RemoteDll(), (full, version, "upgrade"));

        var result = await Manager().UpdateDllInLocationsAsync(update, "steam");

        Assert.Equal(1, result.FailedUpdates);
        Assert.Contains(_log.Lines, l => l.Contains("Missing resolved DLL version"));
    }

    [Fact]
    public async Task Update_SelectedLocationMissingFromLocationUpdates_CountsAsFailed()
    {
        var known = new ModConfiguration { Id = 1, ModName = "Znany", ModType = "full", InstallPath = _temp.Path };
        var stranger = new ModConfiguration { Id = 2, ModName = "Obcy", ModType = "full", InstallPath = _temp.Path };
        var update = UpdateFor(RemoteDll(), (known, "2.0", "upgrade"));
        update.SelectedLocations = [stranger];

        var result = await Manager().UpdateDllInLocationsAsync(update, "steam");

        Assert.Equal(["Obcy"], result.FailedLocations);
        Assert.Equal(1, result.TotalLocations);
    }

    [Fact]
    public async Task Update_NoSelectedLocations_DoesNothing()
    {
        var update = UpdateFor(RemoteDll());

        var result = await Manager().UpdateDllInLocationsAsync(update, "steam");

        Assert.Equal((0, 0, 0), (result.TotalLocations, result.SuccessfulUpdates, result.FailedUpdates));
    }

    [Fact]
    public async Task Update_OneFailingLocationDoesNotStopTheOthers()
    {
        var okDir = Path.Combine(_temp.Path, "ok");
        Directory.CreateDirectory(okDir);
        var bad = new ModConfiguration { Id = 1, ModName = "Zły", ModType = "full", InstallPath = "" };
        var good = new ModConfiguration { Id = 2, ModName = "Dobry", ModType = "full", InstallPath = okDir };
        var update = UpdateFor(RemoteDll(), (bad, "2.0", "upgrade"), (good, "2.0", "upgrade"));
        var body = new byte[] { 1, 2, 3 };
        var previous = SUSModderApiClientProvider.TryGetDefault();
        _api.SetupGet(a => a.BaseUrl).Returns("https://api.example/v2");
        _api.Setup(a => a.GetCatalogModDetailAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogModDetailDto>
            {
                StatusCode = 200,
                Data = new CatalogModDetailDto
                {
                    Id = 20, CurrentVersion = "2.0",
                    Variants = [new CatalogModVariantDto { Platform = "steam", Architecture = "x86", Version = "2.0", Sha256 = Sha256Verifier.ComputeHex(body) }]
                }
            });
        _api.Setup(a => a.BuildModDownloadUrl(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns("https://api.example/v2/downloads/mod/20/2.0");
        SUSModderApiClientProvider.SetDefault(_api.Object);
        try
        {
            using var http = new HttpClient(new FakeHttpMessageHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }));
            var config = new FakeConfigService(() => Task.FromResult(_remote));
            var manager = new DllUpdateManager(new DllModificationService(config, _log, http), config, _log,
                new DllReleaseResolver(_api.Object));

            var result = await manager.UpdateDllInLocationsAsync(update, "steam");

            Assert.Equal((2, 1, 1), (result.TotalLocations, result.SuccessfulUpdates, result.FailedUpdates));
            Assert.Equal(["Dobry"], result.UpdatedLocations);
            Assert.Equal(["Zły"], result.FailedLocations);
            Assert.True(File.Exists(Path.Combine(okDir, "BepInEx", "plugins", "Alpha.dll")));
        }
        finally
        {
            if (previous != null) SUSModderApiClientProvider.SetDefault(previous);
            else SUSModderApiClientProvider.ResetForTests();
        }
    }

    [Fact]
    public async Task UpdateAll_ReturnsOneResultPerUpdateInOrder()
    {
        var first = UpdateFor(RemoteDll(20, "Alpha"));
        var second = UpdateFor(RemoteDll(21, "Beta"));

        var results = await Manager().UpdateAllDllsAsync([first, second], "steam");

        Assert.Equal(["Alpha", "Beta"], results.Select(r => r.DllName));
    }

    [Fact]
    public async Task UpdateAll_EmptyList_ReturnsEmpty() =>
        Assert.Empty(await Manager().UpdateAllDllsAsync([], "steam"));

    // ---- podział na aktualizacje automatyczne i ręczne ----

    [Fact]
    public async Task FilterAutoUpdates_SplitsLocationsByAutoUpdateFlag()
    {
        var dll = RemoteDll();
        var auto = await InstallFullWithDllAsync("Auto", dll, "1.0", autoUpdate: true);
        var manual = await InstallFullWithDllAsync("Reczny", dll, "1.0", autoUpdate: false);
        var update = UpdateFor(dll, (auto, "2.0", "upgrade"), (manual, "2.0", "upgrade"));

        var (autos, manuals) = await Manager().FilterAutoUpdateDllsAsync([update]);

        Assert.Equal([auto], Assert.Single(autos).SelectedLocations);
        Assert.Equal([manual], Assert.Single(manuals).SelectedLocations);
    }

    [Fact]
    public async Task FilterAutoUpdates_AutoFlagDoesNotMakeADowngradeAutomatic()
    {
        var dll = RemoteDll();
        var auto = await InstallFullWithDllAsync("Auto", dll, "3.0", autoUpdate: true);
        var update = UpdateFor(dll, (auto, "2.0", "downgrade"));

        var (autos, manuals) = await Manager().FilterAutoUpdateDllsAsync([update]);

        Assert.Empty(autos);
        Assert.Single(manuals);
    }

    [Fact]
    public async Task FilterAutoUpdates_AllLocationsAutomatic_LeavesNoManualEntry()
    {
        var dll = RemoteDll();
        var a = await InstallFullWithDllAsync("A", dll, "1.0", autoUpdate: true);
        var b = await InstallFullWithDllAsync("B", dll, "1.0", autoUpdate: true);

        var (autos, manuals) = await Manager().FilterAutoUpdateDllsAsync([UpdateFor(dll, (a, "2.0", "upgrade"), (b, "2.0", "upgrade"))]);

        Assert.Equal(2, Assert.Single(autos).LocationUpdates.Count);
        Assert.Empty(manuals);
    }

    [Fact]
    public async Task FilterAutoUpdates_EmptyInput_ReturnsEmptyLists()
    {
        var (autos, manuals) = await Manager().FilterAutoUpdateDllsAsync([]);

        Assert.Empty(autos);
        Assert.Empty(manuals);
    }

    [Fact]
    public void Split_NoneEnabled_PutsEverythingInManual()
    {
        var full = new ModConfiguration { ModName = "A" };
        var update = UpdateFor(RemoteDll(), (full, "2.0", "upgrade"));

        var (auto, manual) = DllUpdateManager.SplitByAutoEligibility(update, false);

        Assert.Null(auto);
        Assert.Equal([full], manual!.SelectedLocations);
    }

    [Fact]
    public void Split_PreservesSelectionFlagAndTakesVersionFromFirstLocation()
    {
        var a = new ModConfiguration { ModName = "A" };
        var b = new ModConfiguration { ModName = "B" };
        var update = UpdateFor(RemoteDll(), (a, "2.0", "upgrade"), (b, "2.0", "upgrade"));
        update.IsSelected = false;
        update.SelectedLocations = [b];

        var (auto, _) = DllUpdateManager.SplitByAutoEligibility(update, true);

        Assert.False(auto!.IsSelected);
        Assert.Equal([b], auto.SelectedLocations);
        Assert.Equal([a, b], auto.InstallLocations);
        Assert.Equal(("1.0", "2.0"), (auto.CurrentVersion, auto.NewVersion));
    }

    [Fact]
    public void Split_NoLocations_ReturnsNothingOnBothSides()
    {
        var (auto, manual) = DllUpdateManager.SplitByAutoEligibility(new DllUpdateInfo { DllMod = RemoteDll() }, true);

        Assert.Null(auto);
        Assert.Null(manual);
    }

    // ---- RunAutoUpdatesAsync ----

    [Fact]
    public async Task RunAutoUpdates_EmptyList_ReturnsEmptyWithoutLogging()
    {
        Assert.Empty(await Manager().RunAutoUpdatesAsync([], "steam"));
        Assert.Empty(_log.Lines);
    }

    [Fact]
    public async Task RunAutoUpdates_DowngradeOnlyUpdate_IsNotRunSilently()
    {
        var full = new ModConfiguration { ModName = "A", InstallPath = _temp.Path };
        var update = UpdateFor(RemoteDll(), (full, "2.0", "downgrade"));

        var results = await Manager().RunAutoUpdatesAsync([update], "steam");

        Assert.Empty(results);
    }

    [Fact]
    public async Task RunAutoUpdates_FailureIsLoggedForRetryAndDoesNotThrow()
    {
        var full = new ModConfiguration { ModName = "A", InstallPath = "" };
        var update = UpdateFor(RemoteDll(), (full, "2.0", "upgrade"));

        var result = Assert.Single(await Manager().RunAutoUpdatesAsync([update], "steam"));

        Assert.Equal(1, result.FailedUpdates);
        Assert.Contains(_log.Lines, l => l.Contains("ponowna próba przy następnym sprawdzeniu"));
    }

    [Theory]
    [InlineData("upgrade", true)]
    [InlineData("downgrade", true)]
    [InlineData("same", false)]
    public void IsActionableResolution_RequiresNonBlankVersion(string relation, bool expected)
    {
        Assert.Equal(expected, DllUpdateManager.IsActionableResolution(
            new DllResolution { Kind = DllResolutionKind.Matched, Version = "1", Relation = relation }));
        Assert.False(DllUpdateManager.IsActionableResolution(
            new DllResolution { Kind = DllResolutionKind.Matched, Version = " ", Relation = relation }));
    }
}
