using SUSModder.Core.Data;
using SUSModder.Core.Tests.Support;
using Xunit;

namespace SUSModder.Core.Tests.Data;

/// <summary>SUS-72: repozytorium zapisanych konfiguracji ToU (tabela tou_configs). Prawdziwa baza SQLite w katalogu tymczasowym.</summary>
public class TouConfigRepositoryTests : IAsyncDisposable
{
    private readonly TempDirectory _temp = new("tou-config-repo");
    private DatabaseService _db = null!;

    private async Task<TouConfigRepository> NewRepoAsync()
    {
        _db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        return new TouConfigRepository(_db);
    }

    public async ValueTask DisposeAsync()
    {
        if (_db is not null) await _db.DisposeAsync();
        _temp.Dispose();
    }

    [Fact]
    public async Task NewDatabase_HasNoConfigs()
    {
        var repo = await NewRepoAsync();

        Assert.Empty(repo.GetAllConfigs());
    }

    [Fact]
    public async Task Add_StoresHashWithGeneratedIdAndTimestamp()
    {
        var repo = await NewRepoAsync();

        repo.AddConfig("hash-a");

        var all = repo.GetAllConfigs();
        var single = Assert.Single(all);
        Assert.Equal("hash-a", single.Hash);
        Assert.True(single.Id > 0);
        Assert.False(string.IsNullOrWhiteSpace(single.CreatedAt));
    }

    [Fact]
    public async Task Add_SameHashTwice_StoresTwoRows()
    {
        var repo = await NewRepoAsync();

        repo.AddConfig("dup");
        repo.AddConfig("dup");

        Assert.Equal(2, repo.GetAllConfigs().Count);
        Assert.Equal(2, repo.GetAllConfigs().Select(c => c.Id).Distinct().Count());
    }

    [Fact]
    public async Task GetAll_OrdersByCreatedAtDescending()
    {
        var repo = await NewRepoAsync();
        repo.AddConfig("stary");
        repo.AddConfig("sredni");
        repo.AddConfig("nowy");
        using (var cmd = _db.GetConnection().CreateCommand())
        {
            cmd.CommandText = """
                UPDATE tou_configs SET created_at = '2020-01-01 00:00:00' WHERE hash = 'stary';
                UPDATE tou_configs SET created_at = '2021-01-01 00:00:00' WHERE hash = 'sredni';
                UPDATE tou_configs SET created_at = '2022-01-01 00:00:00' WHERE hash = 'nowy';
                """;
            cmd.ExecuteNonQuery();
        }

        Assert.Equal(new[] { "nowy", "sredni", "stary" }, repo.GetAllConfigs().Select(c => c.Hash));
    }

    [Fact]
    public async Task ClearAll_RemovesEverything_AndAddWorksAfterwards()
    {
        var repo = await NewRepoAsync();
        repo.AddConfig("a");
        repo.AddConfig("b");

        repo.ClearAll();

        Assert.Empty(repo.GetAllConfigs());
        repo.AddConfig("c");
        Assert.Equal("c", Assert.Single(repo.GetAllConfigs()).Hash);
    }

    [Fact]
    public async Task Hash_IsStoredLiterally_NotInterpretedAsSql()
    {
        var repo = await NewRepoAsync();

        repo.AddConfig("x'); DROP TABLE tou_configs;--");

        Assert.Equal("x'); DROP TABLE tou_configs;--", Assert.Single(repo.GetAllConfigs()).Hash);
    }
}
