using Microsoft.Data.Sqlite;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Models;

namespace SUSModder.Core.Tests.Data;

/// <summary>
/// SUS-72 (SM-CAT-080, 081 i okolice): odczyt i zapis wierszy katalogu, pamięć podręczna,
/// uszkodzone dane wydań, pierwsze uruchomienie offline, ograniczenie typu moda w schemacie.
/// </summary>
public class ModRepositoryStorageTests : ModRepositoryTestBase
{
    // ---- SM-CAT-080: uszkodzone dane wydań ----

    private ModConfiguration SeedWithRawReleases(string? rawReleases)
    {
        var mod = Full(3, "Mod z wydaniami");
        mod.Description = "opis";
        mod.LatestStableVersion = "1.0.0";
        Repo.SaveAllMods([mod]);
        Exec("UPDATE mods SET AvailableReleases = @r WHERE Id = 3;", ("@r", rawReleases));
        return Reopen().GetAllMods().Single();
    }

    [Theory]
    [InlineData("{ to nie jest json")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("[{\"releaseId\": }]")]
    [InlineData("[{\"isBeta\": \"nie-bool\"}]")]
    public void CorruptedReleasesColumn_GivesEmptyListAndKeepsOtherFields(string raw)
    {
        var mod = SeedWithRawReleases(raw);

        Assert.Empty(mod.AvailableReleases);
        Assert.Equal("Mod z wydaniami", mod.ModName);
        Assert.Equal("opis", mod.Description);
        Assert.Equal("1.0.0", mod.LatestStableVersion);
    }

    [Fact]
    public void CorruptedReleasesOfOneMod_DoNotBreakReadingOtherMods()
    {
        Repo.SaveAllMods([Full(1, "A"), Full(2, "B")]);
        Exec("UPDATE mods SET AvailableReleases = 'xx' WHERE Id = 1;");

        var mods = Reopen().GetAllMods();

        Assert.Equal(2, mods.Count);
        Assert.Empty(mods.Single(m => m.Id == 1).AvailableReleases);
    }

    [Fact]
    public void ValidReleasesJson_IsReadWithCamelCaseNames()
    {
        var mod = SeedWithRawReleases(
            "[{\"releaseId\":\"r9\",\"version\":\"2.0\",\"isBeta\":true,\"amongVersion\":\"2026.1.1\",\"isCurrent\":true,\"variants\":[{\"platform\":\"steam\",\"architecture\":\"x64\",\"sha256\":\"abc\",\"fileSizeBytes\":42}]}]");

        var release = Assert.Single(mod.AvailableReleases);
        Assert.Equal("r9", release.ReleaseId);
        Assert.True(release.IsBeta);
        Assert.True(release.IsCurrent);
        var variant = Assert.Single(release.Variants);
        Assert.Equal("abc", variant.Sha256);
        Assert.Equal(42, variant.FileSizeBytes);
    }

    [Fact]
    public void ReleasesWithoutVariantsField_GetEmptyVariantList()
    {
        var mod = SeedWithRawReleases("[{\"releaseId\":\"r1\",\"version\":\"1\"}]");

        Assert.Empty(Assert.Single(mod.AvailableReleases).Variants);
    }

    [Fact]
    public void EmptyReleaseList_IsStoredAsEmptyJsonArray()
    {
        Repo.SaveAllMods([Full(1)]);

        Assert.Equal("[]", Column<string>(1, "AvailableReleases"));
    }

    [Fact]
    public void Releases_AreStoredWithCamelCasePropertyNames()
    {
        var mod = Full(1);
        mod.AvailableReleases.Add(new ModRelease { ReleaseId = "r1", Version = "1.0", IsBeta = true });
        Repo.SaveAllMods([mod]);

        var json = Column<string>(1, "AvailableReleases")!;
        Assert.Contains("\"releaseId\":\"r1\"", json);
        Assert.Contains("\"isBeta\":true", json);
    }

    // ---- SM-CAT-081: pierwsze uruchomienie offline ----

    [Fact]
    public void EmptyDatabaseAndOfflineApi_GivesEmptyCatalogWithoutException()
    {
        ApiCatalog = null;

        var mods = Repo.GetAllMods();

        Assert.Empty(mods);
        Assert.Equal(0, RowCount());
    }

    [Fact]
    public void EmptyDatabaseAndEmptyApiAnswer_GivesEmptyCatalog()
    {
        ApiCatalog = new();

        Assert.Empty(Repo.GetAllMods());
        Assert.Equal(1, CatalogFetches);
    }

    [Fact]
    public async Task OfflineStart_DoesNotHangOnFetch()
    {
        ApiCatalog = null;

        var read = Task.Run(Repo.GetAllMods);

        Assert.Same(read, await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(5))));
        Assert.Empty(await read);
    }

    [Fact]
    public void EmptyDatabase_BootstrapsCatalogFromApiAndStoresIt()
    {
        ApiCatalog = [Full(1, "A"), Full(2, "B")];

        var mods = Repo.GetAllMods();

        Assert.Equal(new[] { 1, 2 }, mods.Select(m => m.Id).ToArray());
        Assert.Equal(2, RowCount());
        Assert.Equal(1, CatalogFetches);
    }

    [Fact]
    public void BootstrappedCatalog_IsServedFromMemoryOnSecondRead()
    {
        ApiCatalog = [Full(1)];

        var first = Repo.GetAllMods();
        var second = Repo.GetAllMods();

        Assert.Same(first, second);
        Assert.Equal(1, CatalogFetches);
    }

    [Fact]
    public void OfflineThenOnline_SecondReadAfterClearCacheFetchesAgain()
    {
        ApiCatalog = null;
        Assert.Empty(Repo.GetAllMods());

        ApiCatalog = [Full(1)];
        Repo.ClearCache();

        Assert.Single(Repo.GetAllMods());
        Assert.Equal(2, CatalogFetches);
    }

    [Fact]
    public void EmptyResultOffline_IsCachedForTheSession_SoNextReadsDoNotBlockOnTheNetwork()
    {
        ApiCatalog = null;
        var first = Repo.GetAllMods();
        ApiCatalog = [Full(1)];

        var second = Repo.GetAllMods();

        Assert.Empty(first);
        Assert.Empty(second);
        Assert.Equal(1, CatalogFetches);
    }

    [Fact]
    public async Task OfflineStart_IsRecoveredByTheNextCatalogSync()
    {
        ApiCatalog = null;
        Assert.Empty(Repo.GetAllMods());

        var changed = await Repo.ApplyRemoteCatalogAsync([Full(1), Full(2, "B")]);

        Assert.True(changed);
        Assert.Equal(2, Repo.GetAllMods().Count);
    }

    // ---- pamięć podręczna ----

    [Fact]
    public void GetAllMods_FromNonEmptyDatabase_ReturnsRowsOrderedById()
    {
        Repo.SaveAllMods([Full(30, "C"), Full(10, "A"), Full(20, "B")]);

        Assert.Equal(new[] { 10, 20, 30 }, Reopen().GetAllMods().Select(m => m.Id).ToArray());
    }

    [Fact]
    public void ExternalDatabaseChange_IsInvisibleUntilClearCache()
    {
        Repo.SaveAllMods([Full(1, "Stara")]);
        var repo = Reopen();
        Assert.Equal("Stara", repo.GetAllMods().Single().ModName);

        Exec("UPDATE mods SET ModName = 'Nowa' WHERE Id = 1;");
        Assert.Equal("Stara", repo.GetAllMods().Single().ModName);

        repo.ClearCache();
        Assert.Equal("Nowa", repo.GetAllMods().Single().ModName);
    }

    [Fact]
    public void SaveAllMods_RefreshesTheCacheFromTheDatabase()
    {
        Repo.SaveAllMods([Full(1, "A")]);
        var before = Repo.GetAllMods();

        Repo.SaveAllMods([Full(2, "B")]);

        var after = Repo.GetAllMods();
        Assert.NotSame(before, after);
        Assert.Equal(new[] { 1, 2 }, after.Select(m => m.Id).ToArray());
    }

    // ---- pełna droga pól przez bazę ----

    [Fact]
    public void AllPersistedFields_SurviveRoundTrip()
    {
        var stamp = new DateTime(2026, 7, 8, 9, 10, 11, DateTimeKind.Utc);
        var mod = new ModConfiguration
        {
            Id = 42,
            ModName = "Pelny",
            ModType = "full",
            ModVersion = "4.5.6",
            AmongVersion = "2026.8.18",
            InstallPath = "/mods/pelny",
            DllInstallPath = "BepInEx/plugins",
            GitHubRepoOrLink = "https://example.test/repo",
            EpicGitHubRepoOrLink = "https://example.test/epic",
            Description = "Opis z polskimi znakami: zażółć gęślą jaźń",
            HasRoles = true,
            LobbyRegionBaseUrl = "https://lobby.example.test",
            SupportsLobbySharing = true,
            IsBeta = true,
            LatestStableVersion = "4.5.0",
            LatestBetaVersion = "4.6.0-beta",
            Popularity30d = 123,
            LastUpdated = stamp,
            PngFileName = "https://static.example.test/icons/pelny.png"
        };
        Repo.SaveAllMods([mod]);

        var read = Reopen().GetAllMods().Single();

        Assert.Equal("Pelny", read.ModName);
        Assert.Equal("full", read.ModType);
        Assert.Equal("4.5.6", read.ModVersion);
        Assert.Equal("2026.8.18", read.AmongVersion);
        Assert.Equal("/mods/pelny", read.InstallPath);
        Assert.Equal("BepInEx/plugins", read.DllInstallPath);
        Assert.Equal("https://example.test/repo", read.GitHubRepoOrLink);
        Assert.Equal("https://example.test/epic", read.EpicGitHubRepoOrLink);
        Assert.Equal("Opis z polskimi znakami: zażółć gęślą jaźń", read.Description);
        Assert.True(read.HasRoles);
        Assert.Equal("https://lobby.example.test", read.LobbyRegionBaseUrl);
        Assert.True(read.SupportsLobbySharing);
        Assert.True(read.IsBeta);
        Assert.Equal("4.5.0", read.LatestStableVersion);
        Assert.Equal("4.6.0-beta", read.LatestBetaVersion);
        Assert.Equal(123, read.Popularity30d);
        Assert.Equal(stamp, read.LastUpdated!.Value.ToUniversalTime());
        Assert.Equal("https://static.example.test/icons/pelny.png", read.PngFileName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(true)]
    [InlineData(false)]
    public void HasRoles_ThreeStateSurvivesRoundTrip(bool? value)
    {
        var mod = Full(1);
        mod.HasRoles = value;
        Repo.SaveAllMods([mod]);

        Assert.Equal(value, Reopen().GetAllMods().Single().HasRoles);
    }

    [Fact]
    public void NullableTextFields_AreStoredAsSqlNull()
    {
        Repo.SaveAllMods([Full(1)]);

        Assert.Null(Column<string>(1, "InstallPath"));
        Assert.Null(Column<string>(1, "EpicGitHubRepoOrLink"));
        Assert.Null(Column<string>(1, "DllInstallPath"));
        Assert.Null(Column<string>(1, "LobbyRegionBaseUrl"));
        Assert.Null(Column<string>(1, "LastUpdated"));
        Assert.Null(Column<string>(1, "LatestStableVersion"));
        Assert.Null(Column<string>(1, "LatestBetaVersion"));
    }

    [Fact]
    public void NullStringProperties_AreStoredAsEmptyTextInsteadOfFailing()
    {
        var mod = Full(1);
        mod.ModName = null!;
        mod.Description = null!;
        mod.AmongVersion = null!;
        mod.ModVersion = null!;
        mod.GitHubRepoOrLink = null!;
        mod.PngFileName = null!;
        Repo.SaveAllMods([mod]);

        var read = Reopen().GetAllMods().Single();
        Assert.Equal(string.Empty, read.ModName);
        Assert.Equal(string.Empty, read.Description);
        Assert.Equal(string.Empty, read.AmongVersion);
        Assert.Equal(string.Empty, read.ModVersion);
    }

    [Fact]
    public void LastUpdated_IsStoredInRoundTripFormat()
    {
        var mod = Full(1);
        mod.LastUpdated = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        Repo.SaveAllMods([mod]);

        Assert.Equal("2026-01-02T03:04:05.0000000Z", Column<string>(1, "LastUpdated"));
    }

    [Fact]
    public void LastUpdated_ReadBackKeepsTheInstant()
    {
        // Odczyt używa DateTime.Parse bez RoundtripKind: wartość wraca jako czas lokalny tej samej chwili.
        var instant = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
        var mod = Full(1);
        mod.LastUpdated = instant;
        Repo.SaveAllMods([mod]);

        var read = Reopen().GetAllMods().Single().LastUpdated!.Value;

        Assert.Equal(instant, read.ToUniversalTime());
    }

    [Fact]
    public void Description_WithQuotesAndSqlFragments_IsStoredLiterally()
    {
        var mod = Full(1);
        mod.Description = "O'Brien'); DROP TABLE mods;--";
        Repo.SaveAllMods([mod]);

        Assert.Equal("O'Brien'); DROP TABLE mods;--", Reopen().GetAllMods().Single().Description);
        Assert.Equal(1, RowCount());
    }

    [Fact]
    public void SaveAllMods_PreservesCreatedAtAndMovesUpdatedAt()
    {
        Repo.SaveAllMods([Full(1)]);
        Exec("UPDATE mods SET CreatedAt = '2001-01-01 00:00:00', UpdatedAt = '2001-01-01 00:00:00';");

        Repo.SaveAllMods([Full(1, version: "2.0")]);

        Assert.Equal("2001-01-01 00:00:00", Column<string>(1, "CreatedAt"));
        Assert.NotEqual("2001-01-01 00:00:00", UpdatedAt(1));
    }

    // ---- ograniczenie typu moda ----

    [Theory]
    [InlineData("")]
    [InlineData("DLL")]
    [InlineData("Full")]
    public void UnknownModType_IsRejectedByTheSchema(string type)
    {
        var mod = Full(1);
        mod.ModType = type;

        Assert.Throws<SqliteException>(() => Repo.SaveAllMods([mod]));
    }

    [Theory]
    [InlineData("full")]
    [InlineData("dll")]
    [InlineData("Vanilla")]
    public void KnownModTypes_AreAccepted(string type)
    {
        var mod = Full(1);
        mod.ModType = type;

        Repo.SaveAllMods([mod]);

        Assert.Equal(type, Column<string>(1, "ModType"));
    }

    [Fact]
    public void OneRowWithInvalidType_RollsBackTheWholeBatch()
    {
        var bad = Full(2, "Zly");
        bad.ModType = "nieznany";

        Assert.Throws<SqliteException>(() => Repo.SaveAllMods([Full(1, "Dobry"), bad, Full(3, "Tez dobry")]));

        Assert.Equal(0, RowCount());
    }

    [Fact]
    public void FailedBatch_DoesNotTouchRowsSavedEarlier()
    {
        Repo.SaveAllMods([Full(1, "Stary")]);
        var bad = Full(2, "Zly");
        bad.ModType = "nieznany";

        Assert.Throws<SqliteException>(() => Repo.SaveAllMods([Full(1, "Nowy"), bad]));

        Assert.Equal("Stary", Column<string>(1, "ModName"));
    }

    [Fact]
    public void FailedBatch_LeavesRepositoryUsable()
    {
        var bad = Full(2, "Zly");
        bad.ModType = "nieznany";
        Assert.Throws<SqliteException>(() => Repo.SaveAllMods([bad]));

        Repo.SaveAllMods([Full(1)]);

        Assert.Single(Repo.GetAllMods());
    }

    [Fact]
    public async Task ApplyRemoteCatalog_WithInvalidType_ThrowsAndKeepsLocalCatalog()
    {
        Repo.SaveAllMods([Full(1, "Lokalny")]);
        var bad = Full(2, "Zly");
        bad.ModType = "";

        await Assert.ThrowsAsync<SqliteException>(() => Repo.ApplyRemoteCatalogAsync([Full(1, "Lokalny", "2.0"), bad]));

        Assert.Equal("1.0.0", Column<string>(1, "ModVersion"));
        Assert.Equal(1, RowCount());
    }

    // ---- konstruktor ----

    [Fact]
    public void Constructor_NullDatabase_Throws() =>
        Assert.Throws<ArgumentNullException>(() => new ModRepository(null!, Api.Object));

    [Fact]
    public void Constructor_NullApiClient_Throws() =>
        Assert.Throws<ArgumentNullException>(() => new ModRepository(Db, null!));
}
