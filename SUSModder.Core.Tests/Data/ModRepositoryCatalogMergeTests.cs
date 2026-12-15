using SUSModder.Core.Data;
using SUSModder.Core.Configuration;
using SUSModder.Core.Models;

namespace SUSModder.Core.Tests.Data;

/// <summary>
/// SUS-72 (SM-CAT-072..077): zapis nowego katalogu z API do lokalnej bazy. Katalog jest scalany
/// z lokalnymi danymi (ścieżki instalacji, mody lokalne, Vanilla), a identyczny katalog nie dotyka bazy.
/// </summary>
public class ModRepositoryCatalogMergeTests : ModRepositoryTestBase
{
    private static readonly DateTime Stamp = new(2026, 11, 5, 8, 30, 0, DateTimeKind.Utc);

    private ModRepository Seed(params ModConfiguration[] local)
    {
        Repo.SaveAllMods(local.ToList());
        return Repo;
    }

    // ---- SM-CAT-072: dane instalacji pełnych modów ----

    [Fact]
    public async Task Apply_FullModWithSameName_KeepsInstallPathAndLastUpdated()
    {
        var local = Full(1);
        local.InstallPath = "/mods/tou";
        local.LastUpdated = Stamp;
        Seed(local);

        var changed = await Repo.ApplyRemoteCatalogAsync([Full(1, version: "2.0.0")]);

        Assert.True(changed);
        var mod = Assert.Single(Reopen().GetAllMods());
        Assert.Equal("/mods/tou", mod.InstallPath);
        Assert.Equal(Stamp, mod.LastUpdated!.Value.ToUniversalTime());
    }

    [Fact]
    public async Task Apply_TakesModVersionFromApi_NotFromLocalRow()
    {
        var local = Full(1, version: "1.0.0");
        local.InstallPath = "/mods/tou";
        Seed(local);

        await Repo.ApplyRemoteCatalogAsync([Full(1, version: "3.4.5")]);

        Assert.Equal("3.4.5", Assert.Single(Reopen().GetAllMods()).ModVersion);
    }

    [Theory]
    [InlineData("town of us")]
    [InlineData("  Town of Us  ")]
    public async Task Apply_NameMatchIsCaseInsensitiveAndTrimmed(string apiName)
    {
        var local = Full(1);
        local.InstallPath = "/mods/tou";
        Seed(local);

        await Repo.ApplyRemoteCatalogAsync([Full(1, apiName, "2.0.0")]);

        Assert.Equal("/mods/tou", Assert.Single(Reopen().GetAllMods()).InstallPath);
    }

    [Fact]
    public async Task Apply_DifferentNameUnderSameId_DoesNotInheritInstallData()
    {
        var local = Full(1, "Town of Us");
        local.InstallPath = "/mods/tou";
        local.LastUpdated = Stamp;
        Seed(local);

        await Repo.ApplyRemoteCatalogAsync([Full(1, "Other Mod", "2.0.0")]);

        var mod = Assert.Single(Reopen().GetAllMods());
        Assert.Equal("Other Mod", mod.ModName);
        Assert.Null(mod.InstallPath);
        Assert.Null(mod.LastUpdated);
    }

    [Fact]
    public async Task Apply_ApiRowOfDllType_DoesNotInheritInstallPathFromFullRow()
    {
        var local = Full(1);
        local.InstallPath = "/mods/tou";
        Seed(local);

        await Repo.ApplyRemoteCatalogAsync([Dll(1, "Town of Us")]);

        Assert.Null(Assert.Single(Reopen().GetAllMods()).InstallPath);
    }

    [Fact]
    public async Task Apply_LocalRowOfDllType_DoesNotLeakInstallPathToFullRow()
    {
        var local = Dll(1, "Town of Us");
        local.InstallPath = "/stale/dll-path";
        Seed(local);

        await Repo.ApplyRemoteCatalogAsync([Full(1)]);

        Assert.Null(Assert.Single(Reopen().GetAllMods()).InstallPath);
    }

    [Theory]
    [InlineData("", "Town of Us")]
    [InlineData("Town of Us", "")]
    [InlineData("  ", "Town of Us")]
    public async Task Apply_BlankNameOnEitherSide_StillInheritsInstallPath(string localName, string apiName)
    {
        var local = Full(1, localName);
        local.InstallPath = "/mods/tou";
        Seed(local);

        await Repo.ApplyRemoteCatalogAsync([Full(1, apiName, "2.0.0")]);

        Assert.Equal("/mods/tou", Assert.Single(Reopen().GetAllMods()).InstallPath);
    }

    [Fact]
    public async Task Apply_InstallPathFromApi_WinsOverLocalOne()
    {
        var local = Full(1);
        local.InstallPath = "/mods/local";
        Seed(local);
        var remote = Full(1, version: "2.0.0");
        remote.InstallPath = "/mods/from-api";

        await Repo.ApplyRemoteCatalogAsync([remote]);

        Assert.Equal("/mods/from-api", Assert.Single(Reopen().GetAllMods()).InstallPath);
    }

    [Fact]
    public async Task Apply_LastUpdatedFromLocalRow_OverridesApiValue()
    {
        var local = Full(1);
        local.LastUpdated = Stamp;
        Seed(local);
        var remote = Full(1, version: "2.0.0");
        remote.LastUpdated = Stamp.AddDays(30);

        await Repo.ApplyRemoteCatalogAsync([remote]);

        Assert.Equal(Stamp, Assert.Single(Reopen().GetAllMods()).LastUpdated!.Value.ToUniversalTime());
    }

    [Fact]
    public async Task Apply_LocalRowWithoutInstallPath_LeavesInstallPathNull()
    {
        Seed(Full(1));

        await Repo.ApplyRemoteCatalogAsync([Full(1, version: "2.0.0")]);

        Assert.Null(Assert.Single(Reopen().GetAllMods()).InstallPath);
    }

    // ---- scalanie metadanych katalogu ----

    [Fact]
    public async Task Apply_MissingDllInstallPathInApi_IsTakenFromLocalRow()
    {
        var local = Dll(4);
        local.DllInstallPath = "BepInEx/plugins";
        Seed(local);

        await Repo.ApplyRemoteCatalogAsync([Dll(4).WithVersion("2.0.0")]);

        Assert.Equal("BepInEx/plugins", Assert.Single(Reopen().GetAllMods()).DllInstallPath);
    }

    [Fact]
    public async Task Apply_DllInstallPathFromApi_WinsOverLocalOne()
    {
        var local = Dll(4);
        local.DllInstallPath = "old";
        Seed(local);
        var remote = Dll(4).WithVersion("2.0.0");
        remote.DllInstallPath = "new";

        await Repo.ApplyRemoteCatalogAsync([remote]);

        Assert.Equal("new", Assert.Single(Reopen().GetAllMods()).DllInstallPath);
    }

    [Fact]
    public async Task Apply_MissingHasRolesInApi_IsTakenFromLocalRow()
    {
        var local = Full(2);
        local.HasRoles = true;
        Seed(local);

        await Repo.ApplyRemoteCatalogAsync([Full(2, version: "2.0.0")]);

        Assert.True(Assert.Single(Reopen().GetAllMods()).HasRoles);
    }

    [Fact]
    public async Task Apply_MissingLobbyRegionUrlInApi_IsTakenFromLocalRow()
    {
        var local = Full(2);
        local.LobbyRegionBaseUrl = "https://lobby.example.test";
        Seed(local);

        await Repo.ApplyRemoteCatalogAsync([Full(2, version: "2.0.0")]);

        Assert.Equal("https://lobby.example.test", Assert.Single(Reopen().GetAllMods()).LobbyRegionBaseUrl);
    }

    [Fact]
    public async Task Apply_LobbySharingSupportedLocally_IsKeptWhenApiOmitsIt()
    {
        var local = Full(2);
        local.SupportsLobbySharing = true;
        Seed(local);

        await Repo.ApplyRemoteCatalogAsync([Full(2, version: "2.0.0")]);

        Assert.True(Assert.Single(Reopen().GetAllMods()).SupportsLobbySharing);
    }

    [Fact]
    public async Task Apply_MissingIconInApi_IsRestoredFromLocalRowAndResolvedToCdnUrl()
    {
        var local = Full(2);
        local.PngFileName = "tou.png";
        Seed(local);

        await Repo.ApplyRemoteCatalogAsync([Full(2, version: "2.0.0")]);

        Assert.Equal($"{StaticBase}/icons/tou.png", Column<string>(2, "PngFileName"));
    }

    [Fact]
    public async Task Apply_IconPathFromApi_IsResolvedAgainstStaticAssetsHost()
    {
        Seed(Full(2));
        var remote = Full(2, version: "2.0.0");
        remote.PngFileName = "new-icon.png";

        await Repo.ApplyRemoteCatalogAsync([remote]);

        Assert.Equal($"{StaticBase}/icons/new-icon.png", Column<string>(2, "PngFileName"));
    }

    [Fact]
    public async Task Apply_VanillaRowInBothSides_GetsBundledIcon()
    {
        Seed(Vanilla(0, "/games/amongus"));
        var remote = Vanilla(0);
        remote.PngFileName = "https://cdn.example.test/icons/Vanilla.png";

        await Repo.ApplyRemoteCatalogAsync([remote, Full(1)]);

        Assert.Equal("Vanilla.png", Column<string>(0, "PngFileName"));
    }

    // ---- SM-CAT-073: mody tylko lokalne ----

    [Fact]
    public async Task Apply_LocalOnlyMod_SurvivesNewCatalog()
    {
        Seed(Full(1), Full(900, "Moj lokalny mod"));

        await Repo.ApplyRemoteCatalogAsync([Full(1, version: "2.0.0")]);

        var ids = Reopen().GetAllMods().Select(m => m.Id).OrderBy(i => i).ToList();
        Assert.Equal(new[] { 1, 900 }, ids);
    }

    [Fact]
    public async Task Apply_LocalOnlyMod_KeepsItsFieldsIncludingInstallPath()
    {
        var localOnly = Full(900, "Moj lokalny mod");
        localOnly.InstallPath = "/mods/local";
        localOnly.Description = "opis lokalny";
        Seed(Full(1), localOnly);

        await Repo.ApplyRemoteCatalogAsync([Full(1, version: "2.0.0")]);

        var kept = Reopen().GetAllMods().Single(m => m.Id == 900);
        Assert.Equal("/mods/local", kept.InstallPath);
        Assert.Equal("opis lokalny", kept.Description);
        Assert.Equal("Moj lokalny mod", kept.ModName);
    }

    [Fact]
    public async Task Apply_RowMissingFromCatalog_StaysInTableBecauseSaveIsUpsertOnly()
    {
        // Zapis katalogu to upsert: pozycja, która zniknęła z API (także Id 0), nie jest kasowana z bazy.
        Seed(Full(1), Full(0, "Zerowy"));

        await Repo.ApplyRemoteCatalogAsync([Full(1, version: "2.0.0")]);

        Assert.Equal(2, RowCount());
        Assert.Contains(Reopen().GetAllMods(), m => m.Id == 0);
    }

    // ---- SM-CAT-074: Vanilla ----

    [Fact]
    public async Task Apply_CatalogWithoutVanilla_KeepsLocalVanillaWithInstallPath()
    {
        Seed(Vanilla(0, "/games/amongus"), Full(1));

        await Repo.ApplyRemoteCatalogAsync([Full(1, version: "2.0.0")]);

        var vanilla = Reopen().GetAllMods().Single(m => m.ModName == "AmongUs");
        Assert.Equal("/games/amongus", vanilla.InstallPath);
    }

    [Fact]
    public async Task Apply_VanillaWithNonZeroId_IsKeptByTypeNotById()
    {
        Seed(Vanilla(55, "/games/amongus"), Full(1));

        await Repo.ApplyRemoteCatalogAsync([Full(1, version: "2.0.0")]);

        Assert.Equal("/games/amongus", Reopen().GetAllMods().Single(m => m.Id == 55).InstallPath);
    }

    [Fact]
    public async Task Apply_LocalVanillaWithoutInstallPath_IsNotAddedAgain()
    {
        Seed(Vanilla(0), Full(1));

        await Repo.ApplyRemoteCatalogAsync([Full(1, version: "2.0.0")]);

        Assert.Single(Reopen().GetAllMods(), m => m.ModName == "AmongUs");
    }

    [Fact]
    public async Task Apply_ToEmptyDatabase_SavesCatalogAsIs()
    {
        ApiCatalog = new();
        // Baza pusta i API puste: GetAllMods wewnątrz Apply nie dostaje nic do zapisania.
        var changed = await Repo.ApplyRemoteCatalogAsync([Full(1), Full(2, "B")]);

        Assert.True(changed);
        Assert.Equal(2, RowCount());
    }

    [Fact]
    public async Task Apply_EmptyList_ReturnsFalseAndLeavesTableAlone()
    {
        Seed(Full(1));

        var changed = await Repo.ApplyRemoteCatalogAsync([]);

        Assert.False(changed);
        Assert.Equal(1, RowCount());
    }

    // ---- SM-CAT-075: identyczny katalog ----

    [Fact]
    public async Task Apply_EquivalentCatalog_ReturnsFalseAndDoesNotTouchRows()
    {
        Seed(Full(1), Full(2, "B"));
        MarkRowsAsOld();

        var changed = await Repo.ApplyRemoteCatalogAsync([Full(1), Full(2, "B")]);

        Assert.False(changed);
        Assert.Equal("2000-01-01 00:00:00", UpdatedAt(1));
        Assert.Equal("2000-01-01 00:00:00", UpdatedAt(2));
    }

    [Fact]
    public async Task Apply_EquivalentCatalog_KeepsTheSameInMemoryList()
    {
        Seed(Full(1));
        var before = Repo.GetAllMods();

        await Repo.ApplyRemoteCatalogAsync([Full(1)]);

        Assert.Same(before, Repo.GetAllMods());
    }

    [Fact]
    public async Task Apply_ChangedCatalog_ReplacesTheInMemoryList()
    {
        Seed(Full(1));
        var before = Repo.GetAllMods();

        await Repo.ApplyRemoteCatalogAsync([Full(1, version: "9.9.9")]);

        Assert.NotSame(before, Repo.GetAllMods());
        Assert.Equal("9.9.9", Repo.GetAllMods().Single().ModVersion);
    }

    [Fact]
    public async Task Apply_OnlyOrderOfCatalogDiffers_IsStillEquivalent()
    {
        Seed(Full(1), Full(2, "B"));
        MarkRowsAsOld();

        var changed = await Repo.ApplyRemoteCatalogAsync([Full(2, "B"), Full(1)]);

        Assert.False(changed);
    }

    [Fact]
    public async Task Apply_RemovedCatalogRow_KeepsLocalRowSoItIsNotAChange()
    {
        Seed(Full(1), Full(2, "B"));
        MarkRowsAsOld();

        var changed = await Repo.ApplyRemoteCatalogAsync([Full(1)]);

        Assert.False(changed);
        Assert.Equal(2, RowCount());
    }

    // ---- SM-CAT-076: pola, które wymuszają zapis ----

    public static IEnumerable<object[]> ChangedFields() =>
    [
        ["ModVersion", (Action<ModConfiguration>)(m => m.ModVersion = "9.9.9")],
        ["IsBeta", (Action<ModConfiguration>)(m => m.IsBeta = true)],
        ["LatestStableVersion", (Action<ModConfiguration>)(m => m.LatestStableVersion = "1.2.0")],
        ["LatestBetaVersion", (Action<ModConfiguration>)(m => m.LatestBetaVersion = "2.0.0-beta1")],
        ["Popularity30d", (Action<ModConfiguration>)(m => m.Popularity30d = 77)],
        ["PngFileName", (Action<ModConfiguration>)(m => m.PngFileName = "inna.png")],
        ["Release: nowe wydanie", (Action<ModConfiguration>)(m => m.AvailableReleases.Add(new ModRelease { ReleaseId = "x", Version = "5" }))],
        ["Release: ReleaseId", (Action<ModConfiguration>)(m => m.AvailableReleases[0].ReleaseId = "inne")],
        ["Release: Version", (Action<ModConfiguration>)(m => m.AvailableReleases[0].Version = "1.0.1")],
        ["Release: IsBeta", (Action<ModConfiguration>)(m => m.AvailableReleases[0].IsBeta = true)],
        ["Release: AmongVersion", (Action<ModConfiguration>)(m => m.AvailableReleases[0].AmongVersion = "2027.1.1")],
        ["Release: IsCurrent", (Action<ModConfiguration>)(m => m.AvailableReleases[0].IsCurrent = false)],
        ["Release: liczba wariantów", (Action<ModConfiguration>)(m => m.AvailableReleases[0].Variants.Add(new ModReleaseVariant { Platform = "epic" }))],
    ];

    private static ModConfiguration WithRelease()
    {
        var m = Full(1);
        m.AvailableReleases.Add(new ModRelease { ReleaseId = "r1", Version = "1.0.0", AmongVersion = "2026.8.18", IsCurrent = true });
        return m;
    }

    [Theory]
    [MemberData(nameof(ChangedFields))]
    public async Task Apply_CatalogDifferingInSingleField_IsSavedAndReturnsTrue(string field, Action<ModConfiguration> change)
    {
        Seed(WithRelease());
        var remote = WithRelease();
        change(remote);

        var changed = await Repo.ApplyRemoteCatalogAsync([remote]);

        Assert.True(changed, field);
    }

    [Fact]
    public async Task Apply_BetaFieldsChangeOnly_ArePersistedToDatabase()
    {
        Seed(WithRelease());
        var remote = WithRelease();
        remote.IsBeta = true;
        remote.LatestBetaVersion = "2.0.0-beta1";
        remote.AvailableReleases.Add(new ModRelease { ReleaseId = "b1", Version = "2.0.0-beta1", IsBeta = true });

        await Repo.ApplyRemoteCatalogAsync([remote]);

        var stored = Reopen().GetAllMods().Single();
        Assert.True(stored.IsBeta);
        Assert.Equal("2.0.0-beta1", stored.LatestBetaVersion);
        Assert.Equal(2, stored.AvailableReleases.Count);
    }

    // ---- SM-CAT-075/076 (SUS-68): sama zmiana pola katalogu trafia do bazy ----

    public static IEnumerable<object[]> ApiOnlyChangedFields() =>
    [
        ["ModName", (Action<ModConfiguration>)(m => m.ModName = "Zmieniona nazwa")],
        ["Description", (Action<ModConfiguration>)(m => m.Description = "Nowy opis")],
        ["GitHubRepoOrLink", (Action<ModConfiguration>)(m => m.GitHubRepoOrLink = "https://example.test/nowy")],
        ["AmongVersion", (Action<ModConfiguration>)(m => m.AmongVersion = "2027.1.1")],
        ["EpicGitHubRepoOrLink", (Action<ModConfiguration>)(m => m.EpicGitHubRepoOrLink = "https://example.test/epic")],
        ["ModType", (Action<ModConfiguration>)(m => m.ModType = "dll")],
        ["DllInstallPath", (Action<ModConfiguration>)(m => m.DllInstallPath = "BepInEx/plugins")],
        ["HasRoles", (Action<ModConfiguration>)(m => m.HasRoles = true)],
        ["LobbyRegionBaseUrl", (Action<ModConfiguration>)(m => m.LobbyRegionBaseUrl = "https://lobby.example.test")],
        ["SupportsLobbySharing", (Action<ModConfiguration>)(m => m.SupportsLobbySharing = true)],
    ];

    [Theory]
    [MemberData(nameof(ApiOnlyChangedFields))]
    public async Task Apply_ChangeOnlyInCatalogField_IsPersisted(string field, Action<ModConfiguration> change)
    {
        Seed(Full(1));
        MarkRowsAsOld();
        var remote = Full(1);
        change(remote);

        var changed = await Repo.ApplyRemoteCatalogAsync([remote]);

        Assert.True(changed, field);
        Assert.NotEqual("2000-01-01 00:00:00", UpdatedAt(1));
    }

    [Fact]
    public async Task Apply_ChangedCatalogField_KeepsLocalInstallPath()
    {
        var local = Full(1);
        local.InstallPath = "/mods/tou";
        Seed(local);
        var remote = Full(1);
        remote.Description = "Nowy opis";

        await Repo.ApplyRemoteCatalogAsync([remote]);

        var stored = Assert.Single(Reopen().GetAllMods());
        Assert.Equal("Nowy opis", stored.Description);
        Assert.Equal("/mods/tou", stored.InstallPath);
    }

    // ---- SM-CAT-077: duplikaty Id ----

    [Fact]
    public void Save_DuplicateIds_KeepsFirstEntry()
    {
        Repo.SaveAllMods([Full(5, "Pierwszy"), Full(5, "Drugi")]);

        var row = Assert.Single(Repo.GetAllMods());
        Assert.Equal("Pierwszy", row.ModName);
        Assert.Equal(1, RowCount());
    }

    [Fact]
    public void Save_DuplicateIdsInterleavedWithOthers_KeepsFirstOfEach()
    {
        Repo.SaveAllMods([Full(5, "A1"), Full(6, "B1"), Full(5, "A2"), Full(6, "B2"), Full(7, "C1")]);

        var names = Repo.GetAllMods().OrderBy(m => m.Id).Select(m => m.ModName).ToArray();
        Assert.Equal(new[] { "A1", "B1", "C1" }, names);
    }

    [Fact]
    public async Task Apply_DuplicateIdsInCatalog_KeepsFirstEntry()
    {
        Seed(Full(1));

        await Repo.ApplyRemoteCatalogAsync([Full(1, "Pierwszy", "2.0.0"), Full(1, "Drugi", "3.0.0")]);

        // Pierwsza pozycja ma inną nazwę niż lokalna, więc nie dziedziczy danych instalacji.
        Assert.Equal("Pierwszy", Assert.Single(Reopen().GetAllMods()).ModName);
    }

}

internal static class ModConfigurationTestExtensions
{
    /// <summary>Ustawia wersję i zwraca ten sam obiekt, żeby skrócić zapis danych w testach.</summary>
    public static ModConfiguration WithVersion(this ModConfiguration mod, string version)
    {
        mod.ModVersion = version;
        return mod;
    }
}
