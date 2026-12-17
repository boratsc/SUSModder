using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Services;

/// <summary>SUS-66: cofnięcie nieudanej aktualizacji nie może nadpisać danych katalogu zapisanych w trakcie.</summary>
public class FailedUpdateConfigRollbackTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    [Fact]
    public async Task WithoutConcurrentSync_RestoresRowFromBeforeTheAttempt()
    {
        await using var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var repo = new ModRepository(db, Mock.Of<ISUSModderApiClient>());
        var before = Row("1.0", "D0", "C:/mods/ToU");
        repo.SaveAllMods(new List<ModConfiguration> { before.Copy() });
        var written = Row("2.0", "D1", "C:/mods/ToU");
        repo.SaveAllMods(new List<ModConfiguration> { written.Copy() });
        // Instalator zdążył zmienić ścieżkę, zanim instalacja się nie udała.
        repo.UpdateMods(rows => { var r = rows.Single(m => m.Id == 5); r.InstallPath = "C:/mods/other"; return new[] { r }; });

        repo.UpdateMods(rows => FailedUpdateConfigRollback.Revert(rows, before, written, previousInstallRestored: true));

        var stored = Assert.Single(repo.GetAllMods(), m => m.Id == 5);
        Assert.Equal("1.0", stored.ModVersion);
        Assert.Equal("D0", stored.Description);
        Assert.Equal("C:/mods/ToU", stored.InstallPath);
    }

    [Fact]
    public async Task CatalogWrittenBySyncDuringAttempt_IsKept()
    {
        await using var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var repo = new ModRepository(db, Mock.Of<ISUSModderApiClient>());
        var before = Row("1.0", "D0", "C:/mods/ToU");
        repo.SaveAllMods(new List<ModConfiguration> { before.Copy() });
        var written = Row("2.0", "D1", "C:/mods/ToU");
        repo.SaveAllMods(new List<ModConfiguration> { written.Copy() });
        repo.SaveAllMods(new List<ModConfiguration> { Row("2.0", "D2", "C:/mods/ToU") }); // synchronizacja

        repo.UpdateMods(rows => FailedUpdateConfigRollback.Revert(rows, before, written, previousInstallRestored: true));

        var stored = Assert.Single(repo.GetAllMods(), m => m.Id == 5);
        Assert.Equal("D2", stored.Description);
        Assert.Equal("2.0", stored.ModVersion);
        Assert.Equal("C:/mods/ToU", stored.InstallPath);
    }

    [Fact]
    public async Task PartialRollback_DoesNotPointAtPartiallyWrittenDirectory()
    {
        await using var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var repo = new ModRepository(db, Mock.Of<ISUSModderApiClient>());
        var before = Row("1.0", "D0", "C:/mods/ToU");
        var written = Row("2.0", "D1", "C:/mods/ToU");
        repo.SaveAllMods(new List<ModConfiguration> { written.Copy() });

        repo.UpdateMods(rows => FailedUpdateConfigRollback.Revert(rows, before, written, previousInstallRestored: false));

        var stored = Assert.Single(repo.GetAllMods(), m => m.Id == 5);
        Assert.True(string.IsNullOrEmpty(stored.InstallPath));
        Assert.Equal("1.0", stored.ModVersion);
    }

    [Fact]
    public void ModWithoutEntryBeforeAttempt_OnlyLosesInstallPath_AndNeverUsesInvalidId()
    {
        var current = Row("2.0", "D1", "C:/mods/ToU");
        Assert.Equal("", Assert.Single(FailedUpdateConfigRollback.Revert(
            new List<ModConfiguration> { current }, null, Row("2.0", "D1", null), true)).InstallPath);
        Assert.Equal("2.0", current.ModVersion);

        var invalid = Row("2.0", "D1", "x");
        invalid.Id = 0;
        Assert.Empty(FailedUpdateConfigRollback.Revert(new List<ModConfiguration> { invalid }, null, invalid.Copy(), true));
    }

    [Fact]
    public async Task UpdateMods_SavesOnlyReturnedRows()
    {
        await using var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var repo = new ModRepository(db, Mock.Of<ISUSModderApiClient>());
        var other = Row("1.0", "other-old", null);
        other.Id = 6;
        other.ModName = "Other";
        repo.SaveAllMods(new List<ModConfiguration> { Row("1.0", "D0", null), other });
        var stale = repo.GetAllMods().ConvertAll(m => m.Copy());
        var otherNow = other.Copy();
        otherNow.Description = "other-new";
        repo.SaveAllMods(new List<ModConfiguration> { otherNow }); // synchronizacja innego moda

        repo.UpdateMods(rows =>
        {
            var r = rows.Single(m => m.Id == 5);
            r.InstallPath = "C:/mods/ToU";
            return new[] { r };
        });

        Assert.Equal("other-new", repo.GetAllMods().Single(m => m.Id == 6).Description);
        Assert.Equal("C:/mods/ToU", repo.GetAllMods().Single(m => m.Id == 5).InstallPath);
        Assert.Equal("other-old", stale.Single(m => m.Id == 6).Description); // kopia nie jest cache
    }

    [Fact]
    public void MigratedInstallState_SkipsRowsChangedDuringMigration()
    {
        var rows = new List<ModConfiguration>
        {
            Row("1.0", "D2", "C:/mods/A"),                       // bez zmian od startu migracji
            WithId(Row("1.0", "D2", "C:/mods/installed-now"), 6)  // instalacja w trakcie migracji
        };
        var before = new Dictionary<int, string?> { [5] = "C:/mods/A", [6] = "C:/mods/B" };
        var cleaned = new List<ModConfiguration> { WithPath(Row("1.0", "D0", null), null), WithId(Row("1.0", "D0", null), 6) };

        var result = InstallationMapManager.MigratedInstallStateRows(rows, cleaned, before, clearInstall: true);

        var saved = Assert.Single(result);
        Assert.Equal(5, saved.Id);
        Assert.Null(saved.InstallPath);
        Assert.Equal("D2", saved.Description); // dane katalogu z aktualnego wiersza
        Assert.Equal("C:/mods/installed-now", rows[1].InstallPath);
    }

    [Fact]
    public void MigratedInstallState_ImportAddsUnknownModAndUpdatesInstallFields()
    {
        var rows = new List<ModConfiguration> { Row("9.9", "D2", null) };
        var before = new Dictionary<int, string?> { [5] = null };
        var imported = new List<ModConfiguration> { Row("1.0", "D-old", "C:/mods/A"), WithId(Row("3.0", "", "C:/mods/N"), 7) };

        var result = InstallationMapManager.MigratedInstallStateRows(rows, imported, before, clearInstall: false);

        Assert.Equal(2, result.Count);
        Assert.Equal("C:/mods/A", rows[0].InstallPath);
        Assert.Equal("1.0", rows[0].ModVersion);
        Assert.Equal("D2", rows[0].Description);
        Assert.Contains(result, r => r.Id == 7);
    }

    [Fact]
    public async Task InstalledVersionState_FailsWithoutMapAndPersistsPinWithMap()
    {
        var dir = Path.Combine(_temp.Path, "pin");
        Directory.CreateDirectory(dir);

        Assert.False(await InstalledVersionState.PersistAndVerifyAsync(dir, "2.0-beta", true, "2.0-beta", true));

        await InstallationMapManager.SaveInstallationMapAsync(dir, new InstallationMap
        {
            FullMod = new FullModInstallation { ModId = 5, ModName = "Town of Us", ModVersion = "1.0", InstallPath = dir }
        });
        Assert.True(await InstalledVersionState.PersistAndVerifyAsync(dir, "2.0-beta", true, "2.0-beta", true));
        var map = await InstallationMapManager.LoadInstallationMapAsync(dir);
        Assert.Equal("2.0-beta", map!.FullMod!.PinnedInstallVersion);
        Assert.True(map.FullMod.IsBeta);
    }

    private static ModConfiguration Row(string version, string description, string? installPath) => new()
    {
        Id = 5, ModName = "Town of Us", ModType = "full", ModVersion = version, AmongVersion = "2025.1",
        Description = description, InstallPath = installPath, GitHubRepoOrLink = "https://example.test/tou.zip",
        AvailableReleases = new List<ModRelease> { new() { ReleaseId = "r-" + version, Version = version, IsCurrent = true } }
    };

    private static ModConfiguration WithId(ModConfiguration m, int id) { m.Id = id; m.ModName = "Mod" + id; return m; }
    private static ModConfiguration WithPath(ModConfiguration m, string? path) { m.InstallPath = path; return m; }

    public void Dispose()
    {
        try { _temp.Dispose(); } catch { }
    }
}
