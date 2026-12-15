using SUSModder.Core.Configuration;

namespace SUSModder.Core.Tests.Data;

/// <summary>
/// SUS-72: pojedyncze zmiany w lokalnym katalogu (UpdateMod, DeleteMod, UpdateMods, popularność,
/// dane VirusTotal) oraz normalizacja odwołań do ikon przy odczycie.
/// </summary>
public class ModRepositoryMutationTests : ModRepositoryTestBase
{
    // ---- UpdateMod ----

    [Fact]
    public void UpdateMod_WritesChangedFieldsToTheRow()
    {
        Repo.SaveAllMods([Full(1)]);
        var changed = Full(1, "Nowa nazwa", "2.0.0");
        changed.InstallPath = "/mods/new";
        changed.Description = "opis";
        changed.HasRoles = true;
        changed.IsBeta = true;
        changed.LatestStableVersion = "1.9";
        changed.LatestBetaVersion = "2.0-b";
        changed.Popularity30d = 5;

        Repo.UpdateMod(changed);

        var row = Reopen().GetAllMods().Single();
        Assert.Equal("Nowa nazwa", row.ModName);
        Assert.Equal("2.0.0", row.ModVersion);
        Assert.Equal("/mods/new", row.InstallPath);
        Assert.Equal("opis", row.Description);
        Assert.True(row.HasRoles);
        Assert.True(row.IsBeta);
        Assert.Equal("1.9", row.LatestStableVersion);
        Assert.Equal("2.0-b", row.LatestBetaVersion);
        Assert.Equal(5, row.Popularity30d);
    }

    [Fact]
    public void UpdateMod_ReplacesTheEntryInTheCache()
    {
        Repo.SaveAllMods([Full(1), Full(2, "B")]);
        var cached = Repo.GetAllMods();
        var replacement = Full(1, "Zmieniony");

        Repo.UpdateMod(replacement);

        Assert.Same(replacement, cached.Single(m => m.Id == 1));
        Assert.Equal(2, cached.Count);
    }

    [Fact]
    public void UpdateMod_DoesNotChangeOtherRows()
    {
        Repo.SaveAllMods([Full(1, "A"), Full(2, "B")]);
        MarkRowsAsOld();

        Repo.UpdateMod(Full(1, "A2"));

        Assert.Equal("2000-01-01 00:00:00", UpdatedAt(2));
        Assert.NotEqual("2000-01-01 00:00:00", UpdatedAt(1));
        Assert.Equal("B", Column<string>(2, "ModName"));
    }

    [Fact]
    public void UpdateMod_PreservesVirusTotalColumns()
    {
        Repo.SaveAllMods([Full(1)]);
        Repo.SaveModVirusTotalData(1, "clean", "https://vt.example.test/1", "2026-12-01T00:00:00Z", "{}", "ok", "brak uwag");

        Repo.UpdateMod(Full(1, "Zmieniony"));

        Assert.Equal("clean", Column<string>(1, "VtScanStatus"));
        Assert.Equal("brak uwag", Column<string>(1, "VtAiReviewSummary"));
    }

    [Fact]
    public void UpdateMod_ForUnknownId_WritesNoRowButAddsItToTheLoadedCache()
    {
        Repo.SaveAllMods([Full(1)]);
        var cached = Repo.GetAllMods();

        Repo.UpdateMod(Full(99, "Nieistniejacy"));

        Assert.Equal(1, RowCount());
        Assert.Contains(cached, m => m.Id == 99);
    }

    [Fact]
    public void UpdateMod_DoesNotPersistLobbyRegionUrlOrLobbySharing()
    {
        // BUG? (SUS-72): UPDATE w UpdateMod pomija LobbyRegionBaseUrl i SupportsLobbySharing,
        // choć SaveAllMods je zapisuje. Obecnie UpdateMod nie ma wywołań produkcyjnych poza interfejsem.
        Repo.SaveAllMods([Full(1)]);
        var changed = Full(1);
        changed.LobbyRegionBaseUrl = "https://lobby.example.test";
        changed.SupportsLobbySharing = true;

        Repo.UpdateMod(changed);

        Assert.Null(Column<string>(1, "LobbyRegionBaseUrl"));
        Assert.Equal(0, Column<int>(1, "SupportsLobbySharing"));
    }

    // ---- DeleteMod ----

    [Fact]
    public void DeleteMod_RemovesTheRowAndTheCacheEntry()
    {
        Repo.SaveAllMods([Full(1), Full(2, "B")]);
        var cached = Repo.GetAllMods();

        Repo.DeleteMod(1);

        Assert.Equal(1, RowCount());
        Assert.DoesNotContain(cached, m => m.Id == 1);
        Assert.Single(Reopen().GetAllMods());
    }

    [Fact]
    public void DeleteMod_ThenSyncAddsItBackFromTheCatalog()
    {
        Repo.SaveAllMods([Full(1)]);
        Repo.DeleteMod(1);

        // Po skasowaniu lokalnym katalog z API przywraca pozycję; kasowanie nie jest trwałe.
        var applied = Repo.ApplyRemoteCatalogAsync([Full(1)]).GetAwaiter().GetResult();

        Assert.True(applied);
        Assert.Equal(1, RowCount());
    }

    // ---- UpdateMods ----

    [Fact]
    public void UpdateMods_PassesAllRowsFromTheDatabaseToTheCallback()
    {
        Repo.SaveAllMods([Full(1), Full(2, "B"), Full(3, "C")]);
        List<int>? seen = null;

        Repo.UpdateMods(all => { seen = all.Select(m => m.Id).ToList(); return []; });

        Assert.Equal(new[] { 1, 2, 3 }, seen);
    }

    [Fact]
    public void UpdateMods_SavesOnlyRowsReturnedByTheCallback()
    {
        Repo.SaveAllMods([Full(1, "A"), Full(2, "B")]);
        MarkRowsAsOld();

        var count = Repo.UpdateMods(all =>
        {
            var one = all.Single(m => m.Id == 1);
            one.InstallPath = "/mods/a";
            return [one];
        });

        Assert.Equal(1, count);
        Assert.Equal("/mods/a", Column<string>(1, "InstallPath"));
        Assert.Equal("2000-01-01 00:00:00", UpdatedAt(2));
    }

    [Fact]
    public void UpdateMods_EmptyResult_ReturnsZeroAndDoesNotWrite()
    {
        Repo.SaveAllMods([Full(1)]);
        MarkRowsAsOld();

        var count = Repo.UpdateMods(_ => []);

        Assert.Equal(0, count);
        Assert.Equal("2000-01-01 00:00:00", UpdatedAt(1));
    }

    [Fact]
    public void UpdateMods_RefreshesTheCacheWithSavedValues()
    {
        Repo.SaveAllMods([Full(1)]);
        Repo.GetAllMods();

        Repo.UpdateMods(all => { all[0].InstallPath = "/mods/a"; return all; });

        Assert.Equal("/mods/a", Repo.GetAllMods().Single().InstallPath);
    }

    [Fact]
    public void UpdateMods_ReadsFromDatabaseNotFromStaleCache()
    {
        Repo.SaveAllMods([Full(1, "Z cache")]);
        Repo.GetAllMods();
        Exec("UPDATE mods SET ModName = 'Z bazy' WHERE Id = 1;");
        string? seen = null;

        Repo.UpdateMods(all => { seen = all.Single().ModName; return []; });

        Assert.Equal("Z bazy", seen);
    }

    [Fact]
    public void UpdateMods_NullCallback_Throws() =>
        Assert.Throws<ArgumentNullException>(() => Repo.UpdateMods(null!));

    [Fact]
    public void UpdateMods_CallbackException_PropagatesAndLeavesDataIntact()
    {
        Repo.SaveAllMods([Full(1, "A")]);

        Assert.Throws<InvalidOperationException>(() =>
            Repo.UpdateMods(_ => throw new InvalidOperationException("boom")));

        Assert.Equal("A", Column<string>(1, "ModName"));
        Repo.SaveAllMods([Full(1, "B")]);
        Assert.Equal("B", Column<string>(1, "ModName"));
    }

    [Fact]
    public void UpdateMods_NormalizesIconReferencesInTheCache()
    {
        var mod = Full(1);
        mod.PngFileName = "tou.png";
        Repo.SaveAllMods([mod]);

        Repo.UpdateMods(all => all);

        Assert.Equal($"{StaticBase}/icons/tou.png", Repo.GetAllMods().Single().PngFileName);
    }

    // ---- UpdatePopularity ----

    [Fact]
    public void UpdatePopularity_ChangedValue_IsStoredAndReturnsTrue()
    {
        Repo.SaveAllMods([Full(1), Full(2, "B")]);

        var changed = Repo.UpdatePopularity(new Dictionary<int, int> { [1] = 10, [2] = 20 });

        Assert.True(changed);
        Assert.Equal(10, Column<int>(1, "popularity_30d"));
        Assert.Equal(20, Column<int>(2, "popularity_30d"));
    }

    [Fact]
    public void UpdatePopularity_SameValues_ReturnFalse()
    {
        var mod = Full(1);
        mod.Popularity30d = 10;
        Repo.SaveAllMods([mod]);

        Assert.False(Repo.UpdatePopularity(new Dictionary<int, int> { [1] = 10 }));
    }

    [Fact]
    public void UpdatePopularity_UnknownIds_AreIgnored()
    {
        Repo.SaveAllMods([Full(1)]);

        var changed = Repo.UpdatePopularity(new Dictionary<int, int> { [404] = 5 });

        Assert.False(changed);
        Assert.Equal(1, RowCount());
    }

    [Fact]
    public void UpdatePopularity_MixedKnownAndUnknown_ReportsChangeForKnownOne()
    {
        Repo.SaveAllMods([Full(1)]);

        Assert.True(Repo.UpdatePopularity(new Dictionary<int, int> { [404] = 5, [1] = 3 }));
    }

    [Fact]
    public void UpdatePopularity_UpdatesLoadedCacheWithoutReloading()
    {
        Repo.SaveAllMods([Full(1), Full(2, "B")]);
        var cached = Repo.GetAllMods();

        Repo.UpdatePopularity(new Dictionary<int, int> { [2] = 8 });

        Assert.Same(cached, Repo.GetAllMods());
        Assert.Equal(8, cached.Single(m => m.Id == 2).Popularity30d);
        Assert.Equal(0, cached.Single(m => m.Id == 1).Popularity30d);
    }

    [Fact]
    public void UpdatePopularity_DoesNotTouchUpdatedAt()
    {
        Repo.SaveAllMods([Full(1)]);
        MarkRowsAsOld();

        Repo.UpdatePopularity(new Dictionary<int, int> { [1] = 3 });

        Assert.Equal("2000-01-01 00:00:00", UpdatedAt(1));
    }

    // ---- SaveModVirusTotalData ----

    [Fact]
    public void SaveVirusTotalData_StoresAllSixColumns()
    {
        Repo.SaveAllMods([Full(1)]);

        Repo.SaveModVirusTotalData(1, "clean", "https://vt.example.test/x", "2026-12-14T10:00:00Z", "{\"malicious\":0}", "done", "Bez uwag");

        Assert.Equal("clean", Column<string>(1, "VtScanStatus"));
        Assert.Equal("https://vt.example.test/x", Column<string>(1, "VtPermalink"));
        Assert.Equal("2026-12-14T10:00:00Z", Column<string>(1, "VtLastCheckedAt"));
        Assert.Equal("{\"malicious\":0}", Column<string>(1, "VtStats"));
        Assert.Equal("done", Column<string>(1, "VtAiReviewStatus"));
        Assert.Equal("Bez uwag", Column<string>(1, "VtAiReviewSummary"));
    }

    [Fact]
    public void SaveVirusTotalData_IsReadBackThroughGetAllMods()
    {
        Repo.SaveAllMods([Full(1)]);
        Repo.SaveModVirusTotalData(1, "suspicious", "p", "t", "s", "a", "sum");

        var mod = Reopen().GetAllMods().Single();

        Assert.Equal("suspicious", mod.VtScanStatus);
        Assert.Equal("p", mod.VtPermalink);
        Assert.Equal("t", mod.VtLastCheckedAt);
        Assert.Equal("s", mod.VtStats);
        Assert.Equal("a", mod.VtAiReviewStatus);
        Assert.Equal("sum", mod.VtAiReviewSummary);
    }

    [Fact]
    public void SaveVirusTotalData_InvalidatesTheCache()
    {
        Repo.SaveAllMods([Full(1)]);
        var before = Repo.GetAllMods();
        Assert.Null(before.Single().VtScanStatus);

        Repo.SaveModVirusTotalData(1, "clean", null, null, null, null, null);

        var after = Repo.GetAllMods();
        Assert.NotSame(before, after);
        Assert.Equal("clean", after.Single().VtScanStatus);
    }

    [Fact]
    public void SaveVirusTotalData_NullsOverwritePreviousValues()
    {
        Repo.SaveAllMods([Full(1)]);
        Repo.SaveModVirusTotalData(1, "clean", "p", "t", "s", "a", "sum");

        Repo.SaveModVirusTotalData(1, null, null, null, null, null, null);

        Assert.Null(Column<string>(1, "VtScanStatus"));
        Assert.Null(Column<string>(1, "VtAiReviewSummary"));
    }

    [Fact]
    public void VirusTotalData_SurvivesCatalogUpsert()
    {
        Repo.SaveAllMods([Full(1)]);
        Repo.SaveModVirusTotalData(1, "clean", "p", "t", "s", "a", "sum");

        Repo.SaveAllMods([Full(1, version: "2.0")]);

        Assert.Equal("clean", Column<string>(1, "VtScanStatus"));
        Assert.Equal("2.0", Column<string>(1, "ModVersion"));
    }

    [Fact]
    public async Task VirusTotalData_SurvivesRemoteCatalogApply()
    {
        Repo.SaveAllMods([Full(1)]);
        Repo.SaveModVirusTotalData(1, "clean", "p", "t", "s", "a", "sum");

        await Repo.ApplyRemoteCatalogAsync([Full(1, version: "2.0")]);

        Assert.Equal("clean", Reopen().GetAllMods().Single().VtScanStatus);
    }

    // ---- ClearCache ----

    [Fact]
    public void ClearCache_MakesNextReadReloadFromDatabase()
    {
        Repo.SaveAllMods([Full(1)]);
        var first = Repo.GetAllMods();

        Repo.ClearCache();

        Assert.NotSame(first, Repo.GetAllMods());
    }

    // ---- normalizacja ikon przy odczycie ----

    private string? IconAfterReload(ModConfiguration mod)
    {
        Repo.SaveAllMods([mod]);
        return Reopen().GetAllMods().Single(m => m.Id == mod.Id).PngFileName;
    }

    [Theory]
    [InlineData("tou.png", StaticBase + "/icons/tou.png")]
    [InlineData("/icons/tou.png", StaticBase + "/icons/tou.png")]
    [InlineData("/assets/tou.png", StaticBase + "/assets/tou.png")]
    [InlineData("/api/v2/icons/tou.png", ApiBase + "/icons/tou.png")]
    [InlineData("https://other.example.test/icons/tou.png", StaticBase + "/icons/tou.png")]
    [InlineData("https://other.example.test/files/tou.png", "https://other.example.test/files/tou.png")]
    [InlineData(StaticBase + "/icons/tou.png", StaticBase + "/icons/tou.png")]
    public void IconReference_IsResolvedWhenCatalogIsRead(string stored, string expected)
    {
        var mod = Full(1);
        mod.PngFileName = stored;

        Assert.Equal(expected, IconAfterReload(mod));
    }

    [Fact]
    public void IconReference_EmptyStaysEmpty()
    {
        Assert.Equal(string.Empty, IconAfterReload(Full(1)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Vanilla.png")]
    [InlineData("https://cdn.example.test/icons/Vanilla.png")]
    public void VanillaIcon_IsAlwaysTheBundledAsset(string stored)
    {
        var vanilla = Vanilla(0);
        vanilla.PngFileName = stored;

        Assert.Equal("Vanilla.png", IconAfterReload(vanilla));
    }

    [Fact]
    public void VanillaDetectedByNameOnly_GetsBundledIcon()
    {
        var mod = Full(5, "AmongUs");
        mod.PngFileName = "x.png";

        Assert.Equal("Vanilla.png", IconAfterReload(mod));
    }

    [Fact]
    public void IconNormalization_DoesNotWriteBackToTheDatabase()
    {
        var mod = Full(1);
        mod.PngFileName = "tou.png";
        Repo.SaveAllMods([mod]);
        Exec("UPDATE mods SET PngFileName = 'tou.png' WHERE Id = 1;");

        Reopen().GetAllMods();

        Assert.Equal("tou.png", Column<string>(1, "PngFileName"));
    }

    [Fact]
    public async Task NewCatalogModIcon_IsStoredResolved_SoCacheAndDatabaseAgree()
    {
        Repo.SaveAllMods([Full(1)]);
        var fresh = Full(2, "Nowy");
        fresh.PngFileName = "nowy.png";

        await Repo.ApplyRemoteCatalogAsync([Full(1), fresh]);

        Assert.Equal(Repo.GetAllMods().Single(m => m.Id == 2).PngFileName, Reopen().GetAllMods().Single(m => m.Id == 2).PngFileName);
    }

    [Fact]
    public void SaveAllMods_NormalizesIconReferencesInTheCache()
    {
        var mod = Full(1);
        mod.PngFileName = "tou.png";

        Repo.SaveAllMods([mod]);

        Assert.Equal($"{StaticBase}/icons/tou.png", Repo.GetAllMods().Single().PngFileName);
    }
}
