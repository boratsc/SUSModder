using System.Reflection;
using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Core.Repositories;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// SUS-72 transza 5: ModUpdateManager (SM-INS-601..603 i niespisane scenariusze aktualizacji katalogu).
/// Prawdziwa baza SQLite w katalogu tymczasowym jako ConfigManager, katalog "z API" jest atrapą,
/// mapy instalacji leżą w katalogu tymczasowym.
/// </summary>
[Collection("Mod pack installation")]
public class ModUpdateManagerCheckTests : IAsyncLifetime
{
    private readonly TempDirectory _temp = new("mod-update-manager");
    private DatabaseService _db = null!;
    private ModRepository _repo = null!;
    private object? _previousRepository;
    private List<ModConfiguration>? _remote = new();
    private Exception? _remoteThrows;
    private int _remoteCalls;

    public async ValueTask InitializeAsync()
    {
        _db = new DatabaseService(Path.Combine(_temp.Path, "susmodder.db"));
        await _db.InitializeAsync();
        var api = new Mock<ISUSModderApiClient>();
        api.SetupGet(a => a.BaseUrl).Returns("https://api.example.test/v2");
        api.SetupGet(a => a.StaticAssetsBaseUrl).Returns("https://static.example.test");
        _repo = new ModRepository(_db, api.Object);
        using (var cmd = _db.GetConnection().CreateCommand())
        {
            cmd.CommandText = "DELETE FROM mods;";
            cmd.ExecuteNonQuery();
        }
        _repo.ClearCache();
        _previousRepository = RepositoryField.GetValue(null);
        ConfigManager.SetRepository(_repo);
    }

    public async ValueTask DisposeAsync()
    {
        RepositoryField.SetValue(null, _previousRepository);
        await _db.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    private static FieldInfo RepositoryField =>
        typeof(ConfigManager).GetField("_modRepository", BindingFlags.NonPublic | BindingFlags.Static)!;

    private sealed class FakeConfigRepository(string dir, Func<Task<List<ModConfiguration>?>> load) : ConfigRepository(dir)
    {
        public override Task<List<ModConfiguration>?> LoadConfigFromApiAsync(
            SUSModder.Core.Diagnostics.IDiagnosticsOutput? log = null) => load();
    }

    private ModUpdateManager CreateManager() => new(new ConfigService(), new FakeConfigRepository(_temp.Path, () =>
    {
        _remoteCalls++;
        if (_remoteThrows != null)
            throw _remoteThrows;
        return Task.FromResult(_remote);
    }));

    private static ModConfiguration Mod(int id, string name, string version, string? installPath = null,
        string type = "full") => new()
    {
        Id = id,
        ModName = name,
        ModType = type,
        ModVersion = version,
        AmongVersion = "2026.8.18",
        InstallPath = installPath ?? string.Empty
    };

    private async Task<string> InstallWithMapAsync(ModConfiguration mod, string installedVersion,
        Action<InstallationMap>? tweak = null, int? mapModId = null, string? mapModName = null)
    {
        var path = Path.Combine(_temp.Path, "mods", $"{mod.Id}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        var map = new InstallationMap
        {
            FullMod = new FullModInstallation
            {
                ModId = mapModId ?? mod.Id,
                ModName = mapModName ?? mod.ModName,
                ModVersion = installedVersion,
                InstallPath = path
            }
        };
        tweak?.Invoke(map);
        await InstallationMapManager.SaveInstallationMapAsync(path, map);
        mod.InstallPath = path;
        return path;
    }

    private void Seed(params ModConfiguration[] mods) => _repo.SaveAllMods(mods.ToList());

    private ModConfiguration Stored(int id) => ConfigManager.LoadConfig().Single(m => m.Id == id);

    // ---- SM-INS-601: porównywanie wersji katalog vs zainstalowana ----

    [Theory]
    [InlineData("v1.2.1", "1.2.0", true)]
    [InlineData("1.2", "1.2.0", false)]
    [InlineData("1.0.0", "1.0.0-beta", true)]
    [InlineData("3b", "3", false)]
    [InlineData("2.0.0", "1.9.9", true)]
    [InlineData("1.0.0", "1.0.0", false)]
    [InlineData("0.9.0", "1.0.0", false)]
    public void IsUpdateCandidate_ComparesCatalogWithInstalledVersion_SM_INS_601(string catalog, string installed, bool expected)
    {
        Assert.Equal(expected, ModUpdateManager.IsUpdateCandidate(installed, Mod(1, "A", catalog)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void IsUpdateCandidate_EmptyCatalogVersion_NeverOffersUpdate(string? catalog)
    {
        Assert.False(ModUpdateManager.IsUpdateCandidate("1.0.0", Mod(1, "A", catalog!)));
    }

    [Theory]
    [InlineData("Nieznana")]
    [InlineData("unknown")]
    [InlineData("")]
    public void IsUpdateCandidate_UnknownInstalledVersion_OffersUpdateAsFallback(string installed)
    {
        Assert.True(ModUpdateManager.IsUpdateCandidate(installed, Mod(1, "A", "1.0.0")));
    }

    [Fact]
    public void IsUpdateCandidate_BetaRemote_IsNeverOffered_SM_INS_603()
    {
        var remote = Mod(1, "A", "9.0.0");
        remote.IsBeta = true;
        Assert.False(ModUpdateManager.IsUpdateCandidate("1.0.0", remote));
    }

    // ---- SM-INS-602 / 603: pomijanie instalacji ----

    [Fact]
    public async Task Check_InstalledModWithNewerCatalogVersion_ReportsUpdateWithMapVersion()
    {
        var local = Mod(1, "Town of Us", "1.0.0");
        await InstallWithMapAsync(local, "1.0.0");
        Seed(local);
        _remote = [Mod(1, "Town of Us", "1.1.0")];

        var result = await CreateManager().CheckForUpdatesAsync();

        Assert.True(result.Success);
        var update = Assert.Single(result.InstalledModUpdates);
        Assert.Equal("Town of Us", update.ModName);
        Assert.Equal("1.0.0", update.CurrentVersion);
        Assert.Equal("1.1.0", update.NewVersion);
        Assert.True(update.IsSelected);
    }

    [Fact]
    public async Task Check_UsesVersionFromInstallationMapNotFromConfigCache()
    {
        // Baza uważa, że jest 2.0.0 (zafałszowane), a mapa instalacji mówi 1.0.0.
        var local = Mod(1, "Town of Us", "2.0.0");
        await InstallWithMapAsync(local, "1.0.0");
        Seed(local);
        _remote = [Mod(1, "Town of Us", "1.5.0")];

        var result = await CreateManager().CheckForUpdatesAsync();

        var update = Assert.Single(result.InstalledModUpdates);
        Assert.Equal("1.0.0", update.CurrentVersion);
        Assert.Equal("1.5.0", update.NewVersion);
    }

    [Fact]
    public async Task Check_SameVersion_ReportsNoUpdate()
    {
        var local = Mod(1, "Town of Us", "1.0.0");
        await InstallWithMapAsync(local, "1.0.0");
        Seed(local);
        _remote = [Mod(1, "Town of Us", "1.0.0")];

        var result = await CreateManager().CheckForUpdatesAsync();

        Assert.True(result.Success);
        Assert.Empty(result.InstalledModUpdates);
    }

    [Fact]
    public async Task Check_InstallationFromPack_IsSkipped_SM_INS_602()
    {
        var local = Mod(1, "Town of Us", "1.0.0");
        await InstallWithMapAsync(local, "1.0.0", map => map.SourcePackCode = "ABCD-EFGH-JKLM");
        Seed(local);
        _remote = [Mod(1, "Town of Us", "9.0.0")];

        var result = await CreateManager().CheckForUpdatesAsync();

        Assert.Empty(result.InstalledModUpdates);
    }

    [Theory]
    [InlineData(99, "Town of Us")]
    [InlineData(1, "Inny Mod")]
    public async Task Check_MapPointingAtDifferentMod_IsSkipped_SM_INS_603(int mapId, string mapName)
    {
        var local = Mod(1, "Town of Us", "1.0.0");
        await InstallWithMapAsync(local, "1.0.0", mapModId: mapId, mapModName: mapName);
        Seed(local);
        _remote = [Mod(1, "Town of Us", "9.0.0")];

        var result = await CreateManager().CheckForUpdatesAsync();

        Assert.Empty(result.InstalledModUpdates);
    }

    [Fact]
    public async Task Check_MapNameDiffersOnlyByCaseAndWhitespace_IsStillMatching()
    {
        var local = Mod(1, "Town of Us", "1.0.0");
        await InstallWithMapAsync(local, "1.0.0", mapModName: "  town OF us ");
        Seed(local);
        _remote = [Mod(1, "Town of Us", "2.0.0")];

        var result = await CreateManager().CheckForUpdatesAsync();

        Assert.Single(result.InstalledModUpdates);
    }

    [Fact]
    public async Task Check_MapWithoutModId_IsNotTreatedAsMismatch()
    {
        var local = Mod(1, "Town of Us", "1.0.0");
        await InstallWithMapAsync(local, "1.0.0", mapModId: 0);
        Seed(local);
        _remote = [Mod(1, "Town of Us", "2.0.0")];

        Assert.Single((await CreateManager().CheckForUpdatesAsync()).InstalledModUpdates);
    }

    [Fact]
    public async Task Check_PinnedToInstalledVersionWithPromptsDisabled_IsSkipped_SM_INS_603()
    {
        var local = Mod(1, "Town of Us", "1.0.0");
        await InstallWithMapAsync(local, "1.0.0", map =>
        {
            map.FullMod.DisableAutoUpdatePrompt = true;
            map.FullMod.PinnedInstallVersion = "1.0.0";
        });
        Seed(local);
        _remote = [Mod(1, "Town of Us", "2.0.0")];

        Assert.Empty((await CreateManager().CheckForUpdatesAsync()).InstalledModUpdates);
    }

    [Fact]
    public async Task Check_PinComparisonIgnoresCase()
    {
        var local = Mod(1, "Town of Us", "1.0.0-RC1");
        await InstallWithMapAsync(local, "1.0.0-RC1", map =>
        {
            map.FullMod.DisableAutoUpdatePrompt = true;
            map.FullMod.PinnedInstallVersion = "1.0.0-rc1";
        });
        Seed(local);
        _remote = [Mod(1, "Town of Us", "2.0.0")];

        Assert.Empty((await CreateManager().CheckForUpdatesAsync()).InstalledModUpdates);
    }

    [Theory]
    [InlineData(false, "1.0.0")]   // przypięcie, ale monity włączone
    [InlineData(true, "0.9.0")]    // monity wyłączone, ale przypięta inna wersja niż zainstalowana
    [InlineData(true, "")]         // monity wyłączone bez przypiętej wersji
    [InlineData(true, "  ")]       // przypięta wersja z samych białych znaków
    public async Task Check_PinThatDoesNotSuppress_StillOffersUpdate(bool disablePrompt, string pinned)
    {
        var local = Mod(1, "Town of Us", "1.0.0");
        await InstallWithMapAsync(local, "1.0.0", map =>
        {
            map.FullMod.DisableAutoUpdatePrompt = disablePrompt;
            map.FullMod.PinnedInstallVersion = pinned;
        });
        Seed(local);
        _remote = [Mod(1, "Town of Us", "2.0.0")];

        Assert.Single((await CreateManager().CheckForUpdatesAsync()).InstalledModUpdates);
    }

    [Fact]
    public async Task Check_BetaCatalogEntryWithValidStableRelease_OffersStableVersion_SM_INS_603()
    {
        var local = Mod(7, "Mira", "1.0.0");
        await InstallWithMapAsync(local, "1.0.0");
        Seed(local);
        var remote = Mod(7, "Mira", "3.0.0-beta1");
        remote.IsBeta = true;
        remote.LatestStableVersion = "2.0.0";
        remote.AvailableReleases =
        [
            new ModRelease { Version = "2.0.0", AmongVersion = "2026.8.18" },
            new ModRelease { Version = "3.0.0-beta1", IsBeta = true, AmongVersion = "2026.9.1" }
        ];
        _remote = [remote];

        var update = Assert.Single((await CreateManager().CheckForUpdatesAsync()).InstalledModUpdates);

        Assert.Equal("2.0.0", update.NewVersion);
    }

    [Fact]
    public async Task Check_BetaCatalogEntryWithoutStableRelease_OffersNothing()
    {
        var local = Mod(7, "Mira", "1.0.0");
        await InstallWithMapAsync(local, "1.0.0");
        Seed(local);
        var remote = Mod(7, "Mira", "3.0.0-beta1");
        remote.IsBeta = true;
        _remote = [remote];

        Assert.Empty((await CreateManager().CheckForUpdatesAsync()).InstalledModUpdates);
    }

    [Fact]
    public async Task Check_OnlyInstalledFullModsAreCheckedForUpdates()
    {
        var dll = Mod(2, "Dodatek", "1.0.0", type: "dll");
        await InstallWithMapAsync(dll, "1.0.0");
        var notInstalled = Mod(3, "Niezainstalowany", "1.0.0");
        Seed(dll, notInstalled);
        _remote = [Mod(2, "Dodatek", "2.0.0", type: "dll"), Mod(3, "Niezainstalowany", "2.0.0")];

        Assert.Empty((await CreateManager().CheckForUpdatesAsync()).InstalledModUpdates);
    }

    [Fact]
    public async Task Check_InstalledModMissingFromRemoteCatalog_IsIgnored()
    {
        var local = Mod(1, "Town of Us", "1.0.0");
        await InstallWithMapAsync(local, "1.0.0");
        Seed(local);
        _remote = [Mod(2, "Inny", "5.0.0")];

        var result = await CreateManager().CheckForUpdatesAsync();

        Assert.Empty(result.InstalledModUpdates);
        Assert.Equal("1.0.0", Stored(1).ModVersion);
    }

    [Fact]
    public async Task Check_MissingInstallationMap_FallsBackToVersionFromConfig()
    {
        var local = Mod(1, "Town of Us", "1.0.0");
        var path = Path.Combine(_temp.Path, "no-map");
        Directory.CreateDirectory(path);
        local.InstallPath = path;
        Seed(local);
        _remote = [Mod(1, "Town of Us", "1.2.0")];

        var update = Assert.Single((await CreateManager().CheckForUpdatesAsync()).InstalledModUpdates);

        Assert.Equal("1.0.0", update.CurrentVersion);
    }

    [Fact]
    public async Task Check_CorruptInstallationMap_FallsBackToVersionFromConfig()
    {
        var local = Mod(1, "Town of Us", "1.0.0");
        var path = Path.Combine(_temp.Path, "corrupt-map");
        Directory.CreateDirectory(path);
        await File.WriteAllTextAsync(Path.Combine(path, ".susmodder-install.json"), "{ to nie jest json",
            TestContext.Current.CancellationToken);
        local.InstallPath = path;
        Seed(local);
        _remote = [Mod(1, "Town of Us", "1.2.0")];

        var result = await CreateManager().CheckForUpdatesAsync();

        Assert.True(result.Success);
        Assert.Single(result.InstalledModUpdates);
    }

    [Fact]
    public async Task Check_OffersDescriptionAndRemoteModInTheUpdateInfo()
    {
        var local = Mod(1, "Town of Us", "1.0.0");
        await InstallWithMapAsync(local, "1.0.0");
        Seed(local);
        var remote = Mod(1, "Town of Us", "1.1.0");
        remote.Description = "Nowe role";
        _remote = [remote];

        var update = Assert.Single((await CreateManager().CheckForUpdatesAsync()).InstalledModUpdates);

        Assert.Equal("Nowe role", update.Description);
        Assert.Same(remote, update.RemoteMod);
        Assert.Equal(1, update.LocalMod.Id);
    }

    [Fact]
    public async Task Check_MultipleInstalledMods_ReportsOnlyOutdatedOnes()
    {
        var a = Mod(1, "A", "1.0.0");
        var b = Mod(2, "B", "1.0.0");
        await InstallWithMapAsync(a, "1.0.0");
        await InstallWithMapAsync(b, "2.0.0");
        Seed(a, b);
        _remote = [Mod(1, "A", "1.5.0"), Mod(2, "B", "2.0.0")];

        var update = Assert.Single((await CreateManager().CheckForUpdatesAsync()).InstalledModUpdates);

        Assert.Equal("A", update.ModName);
    }

    // ---- uzupełnianie pól zainstalowanych modów ----

    [Fact]
    public async Task Check_FillsMissingIconAndDllPathOfInstalledMod_AndPersistsThem()
    {
        var local = Mod(1, "Town of Us", "1.0.0");
        await InstallWithMapAsync(local, "1.0.0");
        Seed(local);
        var remote = Mod(1, "Town of Us", "1.0.0");
        remote.PngFileName = "tou.png";
        remote.DllInstallPath = "plugins";
        _remote = [remote];

        await CreateManager().CheckForUpdatesAsync();

        var stored = Stored(1);
        Assert.Contains("tou.png", stored.PngFileName);
        Assert.Equal("plugins", stored.DllInstallPath);
    }

    [Fact]
    public async Task Check_DoesNotOverwriteExistingIconOrDllPathOfInstalledMod()
    {
        var local = Mod(1, "Town of Us", "1.0.0");
        local.DllInstallPath = "moje";
        await InstallWithMapAsync(local, "1.0.0");
        Seed(local);
        var remote = Mod(1, "Town of Us", "1.0.0");
        remote.DllInstallPath = "plugins";
        _remote = [remote];

        await CreateManager().CheckForUpdatesAsync();

        Assert.Equal("moje", Stored(1).DllInstallPath);
    }

    // ---- błędy katalogu ----

    [Fact]
    public async Task Check_EmptyRemoteCatalog_IsSuccessWithoutUpdatesAndKeepsLocalData()
    {
        var local = Mod(1, "Town of Us", "1.0.0");
        await InstallWithMapAsync(local, "1.0.0");
        Seed(local, Mod(2, "Inny", "1.0.0"));
        _remote = new List<ModConfiguration>();

        var result = await CreateManager().CheckForUpdatesAsync();

        Assert.True(result.Success);
        Assert.Empty(result.InstalledModUpdates);
        Assert.False(result.ConfigWasUpdated);
        Assert.Equal(2, ConfigManager.LoadConfig().Count);
    }

    [Fact]
    public async Task Check_NullRemoteCatalog_IsSuccessWithoutChanges()
    {
        Seed(Mod(2, "Inny", "1.0.0"));
        _remote = null;

        var result = await CreateManager().CheckForUpdatesAsync();

        Assert.True(result.Success);
        Assert.False(result.ConfigWasUpdated);
        Assert.Equal("1.0.0", Stored(2).ModVersion);
    }

    [Fact]
    public async Task Check_RemoteLoaderThrows_ReturnsFailureWithMessage()
    {
        Seed(Mod(2, "Inny", "1.0.0"));
        _remoteThrows = new InvalidOperationException("katalog padł");

        var result = await CreateManager().CheckForUpdatesAsync();

        Assert.False(result.Success);
        Assert.Equal("katalog padł", result.ErrorMessage);
        Assert.Empty(result.InstalledModUpdates);
    }

    [Fact]
    public async Task Check_DownloadsCatalogForBothStages()
    {
        // Dwa niezależne pobrania (zainstalowane, niezainstalowane); regres z planu SUS "bez podwójnego fetchu" to osobna decyzja.
        Seed(Mod(2, "Inny", "1.0.0"));
        _remote = [Mod(2, "Inny", "1.0.0")];

        await CreateManager().CheckForUpdatesAsync();

        Assert.Equal(2, _remoteCalls);
    }

    // ---- aktualizacja konfiguracji niezainstalowanych modów ----

    [Fact]
    public async Task Check_UninstalledModWithNewVersion_IsUpdatedSilently()
    {
        Seed(Mod(5, "Los Modos", "1.0.0"));
        var remote = Mod(5, "Los Modos", "1.4.0");
        remote.Description = "Opis";
        remote.AmongVersion = "2026.9.9";
        _remote = [remote];

        var result = await CreateManager().CheckForUpdatesAsync();

        Assert.True(result.ConfigWasUpdated);
        Assert.Empty(result.InstalledModUpdates);
        var stored = Stored(5);
        Assert.Equal("1.4.0", stored.ModVersion);
        Assert.Equal("Opis", stored.Description);
        Assert.Equal("2026.9.9", stored.AmongVersion);
        Assert.True(string.IsNullOrEmpty(stored.InstallPath));
    }

    [Fact]
    public async Task Check_UninstalledModIdenticalToRemote_ReportsNoConfigChange()
    {
        Seed(Mod(5, "Los Modos", "1.0.0"));
        _remote = [Mod(5, "Los Modos", "1.0.0")];

        Assert.False((await CreateManager().CheckForUpdatesAsync()).ConfigWasUpdated);
    }

    [Fact]
    public async Task Check_NameDifferingOnlyByCase_IsNotAChange()
    {
        Seed(Mod(5, "Los Modos", "1.0.0"));
        _remote = [Mod(5, "LOS MODOS", "1.0.0")];

        var result = await CreateManager().CheckForUpdatesAsync();

        Assert.False(result.ConfigWasUpdated);
        Assert.Equal("Los Modos", Stored(5).ModName);
    }

    [Fact]
    public async Task Check_RenamedUninstalledMod_TakesNewName()
    {
        Seed(Mod(5, "Los Modos", "1.0.0"));
        _remote = [Mod(5, "Los Modos Reloaded", "1.0.0")];

        var result = await CreateManager().CheckForUpdatesAsync();

        Assert.True(result.ConfigWasUpdated);
        Assert.Equal("Los Modos Reloaded", Stored(5).ModName);
    }

    [Fact]
    public async Task Check_RemoteMissingFromLocalDatabase_IsAddedWithoutInstallPath()
    {
        Seed(Mod(5, "Los Modos", "1.0.0"));
        var added = Mod(6, "Nowy", "2.0.0");
        added.Description = "Świeżak";
        added.GitHubRepoOrLink = "https://example.test/6";
        _remote = [Mod(5, "Los Modos", "1.0.0"), added];

        var result = await CreateManager().CheckForUpdatesAsync();

        Assert.True(result.ConfigWasUpdated);
        var stored = Stored(6);
        Assert.Equal("Nowy", stored.ModName);
        Assert.Equal("2.0.0", stored.ModVersion);
        Assert.Equal("Świeżak", stored.Description);
        Assert.True(string.IsNullOrEmpty(stored.InstallPath));
    }

    [Fact]
    public async Task Check_AddingNewModsWorksEvenWhenNothingIsUninstalled()
    {
        var local = Mod(1, "Town of Us", "1.0.0");
        await InstallWithMapAsync(local, "1.0.0");
        Seed(local);
        _remote = [Mod(1, "Town of Us", "1.0.0"), Mod(2, "Nowy", "1.0.0")];

        var result = await CreateManager().CheckForUpdatesAsync();

        Assert.True(result.ConfigWasUpdated);
        Assert.Equal(2, ConfigManager.LoadConfig().Count);
    }

    [Fact]
    public async Task Check_ModMissingFromRemoteCatalog_IsNotRemovedLocally()
    {
        Seed(Mod(5, "Los Modos", "1.0.0"), Mod(6, "Tylko lokalny", "1.0.0"));
        _remote = [Mod(5, "Los Modos", "1.0.0")];

        await CreateManager().CheckForUpdatesAsync();

        Assert.Contains(ConfigManager.LoadConfig(), m => m.Id == 6);
    }

    [Fact]
    public async Task Check_LocalLinkIsKeptWhenRemoteHasDifferentOne()
    {
        var local = Mod(5, "Los Modos", "1.0.0");
        local.GitHubRepoOrLink = "https://local.example/5";
        local.EpicGitHubRepoOrLink = "https://local.example/epic5";
        Seed(local);
        var remote = Mod(5, "Los Modos", "1.1.0");
        remote.GitHubRepoOrLink = "https://remote.example/5";
        remote.EpicGitHubRepoOrLink = "https://remote.example/epic5";
        _remote = [remote];

        await CreateManager().CheckForUpdatesAsync();

        var stored = Stored(5);
        Assert.Equal("1.1.0", stored.ModVersion);
        Assert.Equal("https://local.example/5", stored.GitHubRepoOrLink);
        Assert.Equal("https://local.example/epic5", stored.EpicGitHubRepoOrLink);
    }

    [Fact]
    public async Task Check_EmptyLocalLinkIsFilledFromRemote()
    {
        var local = Mod(5, "Los Modos", "1.0.0");
        local.GitHubRepoOrLink = string.Empty;
        Seed(local);
        var remote = Mod(5, "Los Modos", "1.0.0");
        remote.GitHubRepoOrLink = "https://remote.example/5";
        remote.EpicGitHubRepoOrLink = "https://remote.example/epic5";
        _remote = [remote];

        var result = await CreateManager().CheckForUpdatesAsync();

        Assert.True(result.ConfigWasUpdated);
        Assert.Equal("https://remote.example/5", Stored(5).GitHubRepoOrLink);
        Assert.Equal("https://remote.example/epic5", Stored(5).EpicGitHubRepoOrLink);
    }

    [Fact]
    public async Task Check_BetaMetadataOfUninstalledModComesOnlyFromCatalog()
    {
        Seed(Mod(5, "Los Modos", "1.0.0"));
        var remote = Mod(5, "Los Modos", "1.0.0");
        remote.IsBeta = true;
        remote.LatestStableVersion = "0.9.0";
        remote.LatestBetaVersion = "1.0.0";
        remote.AvailableReleases =
        [
            new ModRelease { Version = "0.9.0", AmongVersion = "2026.8.18" },
            new ModRelease { Version = "1.0.0", IsBeta = true, AmongVersion = "2026.8.18" }
        ];
        _remote = [remote];

        var result = await CreateManager().CheckForUpdatesAsync();

        Assert.True(result.ConfigWasUpdated);
        var stored = Stored(5);
        Assert.True(stored.IsBeta);
        Assert.Equal("0.9.0", stored.LatestStableVersion);
        Assert.Equal("1.0.0", stored.LatestBetaVersion);
        Assert.Equal(2, stored.AvailableReleases.Count);
    }

    [Fact]
    public async Task Check_ChangedStableVersionAlone_IsDetectedAsAChange()
    {
        var local = Mod(5, "Los Modos", "1.0.0");
        local.LatestStableVersion = "1.0.0";
        Seed(local);
        var remote = Mod(5, "Los Modos", "1.0.0");
        remote.LatestStableVersion = "1.1.0";
        _remote = [remote];

        Assert.True((await CreateManager().CheckForUpdatesAsync()).ConfigWasUpdated);
        Assert.Equal("1.1.0", Stored(5).LatestStableVersion);
    }

    [Fact]
    public async Task Check_InstalledModsConfigIsNeverTouchedByUninstalledUpdate()
    {
        var installed = Mod(1, "Town of Us", "1.0.0");
        await InstallWithMapAsync(installed, "1.0.0");
        installed.Description = "Lokalny opis zainstalowanego";
        Seed(installed, Mod(5, "Los Modos", "1.0.0"));
        var remoteInstalled = Mod(1, "Town of Us", "1.0.0");
        remoteInstalled.Description = "Zdalny opis";
        _remote = [remoteInstalled, Mod(5, "Los Modos", "1.3.0")];

        await CreateManager().CheckForUpdatesAsync();

        Assert.Equal("Lokalny opis zainstalowanego", Stored(1).Description);
        Assert.Equal("1.3.0", Stored(5).ModVersion);
        Assert.False(string.IsNullOrEmpty(Stored(1).InstallPath));
    }

    [Fact]
    public async Task Check_NewlyAddedBetaMod_KeepsBetaMetadata_BUG()
    {
        // BUG?: AddNewMods nie kopiuje IsBeta/LatestStableVersion/LatestBetaVersion/AvailableReleases,
        // choć UpdateModConfiguration (istniejące niezainstalowane) je kopiuje (3.1-11). Nowy mod beta trafia
        // do bazy bez metadanych kanału do czasu kolejnego sprawdzenia. Test opisuje stan obecny; intencja
        // (czy dodanie ma być pełne) wygląda jednoznacznie, ale wymaga decyzji, bo dotyka katalogu na starcie.
        var remote = Mod(6, "Nowy beta", "2.0.0-beta1");
        remote.IsBeta = true;
        remote.LatestStableVersion = "1.0.0";
        remote.AvailableReleases = [new ModRelease { Version = "1.0.0", AmongVersion = "2026.8.18" }];
        _remote = [remote];

        await CreateManager().CheckForUpdatesAsync();

        var stored = Stored(6);
        Assert.False(stored.IsBeta);
        Assert.Null(stored.LatestStableVersion);
        Assert.Empty(stored.AvailableReleases);
    }

    [Fact]
    public async Task Check_SecondCheckAfterAddingBetaMod_CompletesMetadata()
    {
        var remote = Mod(6, "Nowy beta", "2.0.0-beta1");
        remote.IsBeta = true;
        remote.LatestStableVersion = "1.0.0";
        _remote = [remote];
        var manager = CreateManager();

        await manager.CheckForUpdatesAsync();
        _repo.ClearCache();
        var second = await manager.CheckForUpdatesAsync();

        Assert.True(second.ConfigWasUpdated);
        Assert.True(Stored(6).IsBeta);
        Assert.Equal("1.0.0", Stored(6).LatestStableVersion);
    }
}
