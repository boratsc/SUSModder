using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Core.Tests.Support;
using Xunit;

namespace SUSModder.Core.Tests.Data;

/// <summary>SUS-72 (SM-COM-530): przechowywanie danych dostępowych SUStats na prawdziwej bazie SQLite w katalogu tymczasowym.</summary>
public class SustatsCredentialsRepositoryTests : IAsyncDisposable
{
    private readonly TempDirectory _temp = new("sustats-creds");
    private DatabaseService _db = null!;
    private SustatsCredentialsRepository _repo = null!;
    private UserSettingsRepository _settings = null!;

    private async Task InitAsync()
    {
        _db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        _repo = new SustatsCredentialsRepository(_db);
        _settings = new UserSettingsRepository(_db);
    }

    public async ValueTask DisposeAsync()
    {
        if (_db is not null) await _db.DisposeAsync();
        _temp.Dispose();
    }

    private static SustatsCredentials Creds(string guild, string name = "Serwer") => new()
    {
        GuildId = guild,
        ServerName = name,
        TokenEncrypted = "enc:tok-" + guild,
        SecretEncrypted = "enc:sec-" + guild,
        Endpoint = "https://stats.test/" + guild
    };

    private long CountRows()
    {
        using var cmd = _db.GetConnection().CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sustats_credentials;";
        return (long)cmd.ExecuteScalar()!;
    }

    [Fact]
    public async Task NoActiveServer_ReturnsNull_COM530()
    {
        await InitAsync();

        Assert.Null(await _repo.GetActiveAsync());
    }

    [Fact]
    public async Task SavedServersWithoutActiveSetting_AreNotReturned_COM530()
    {
        await InitAsync();
        await _repo.SaveAsync(Creds("g1"));

        Assert.Null(await _repo.GetActiveAsync());
    }

    [Fact]
    public async Task Active_ReturnsDataOfTheMarkedServerOnly_COM530()
    {
        await InitAsync();
        await _repo.SaveAsync(Creds("g1", "Alfa"));
        await _repo.SaveAsync(Creds("g2", "Beta"));
        _settings.UpdateSingleField("active_sustats_guild_id", "g2");

        var active = await _repo.GetActiveAsync();

        Assert.NotNull(active);
        Assert.Equal("g2", active!.GuildId);
        Assert.Equal("Beta", active.ServerName);
        Assert.Equal("enc:tok-g2", active.TokenEncrypted);
        Assert.Equal("enc:sec-g2", active.SecretEncrypted);
        Assert.Equal("https://stats.test/g2", active.Endpoint);
    }

    [Fact]
    public async Task Active_FollowsTheSettingWhenSwitched_COM530()
    {
        await InitAsync();
        await _repo.SaveAsync(Creds("g1"));
        await _repo.SaveAsync(Creds("g2"));
        _settings.UpdateSingleField("active_sustats_guild_id", "g1");
        Assert.Equal("g1", (await _repo.GetActiveAsync())!.GuildId);

        _settings.UpdateSingleField("active_sustats_guild_id", "g2");

        Assert.Equal("g2", (await _repo.GetActiveAsync())!.GuildId);
    }

    [Fact]
    public async Task Save_SameGuildTwice_UpdatesInsteadOfDuplicating_COM530()
    {
        await InitAsync();
        await _repo.SaveAsync(Creds("g1", "Stara nazwa"));

        var updated = Creds("g1", "Nowa nazwa");
        updated.TokenEncrypted = "enc:nowy";
        await _repo.SaveAsync(updated);
        _settings.UpdateSingleField("active_sustats_guild_id", "g1");

        Assert.Equal(1, CountRows());
        var active = (await _repo.GetActiveAsync())!;
        Assert.Equal("Nowa nazwa", active.ServerName);
        Assert.Equal("enc:nowy", active.TokenEncrypted);
    }

    [Fact]
    public async Task Save_Update_KeepsOriginalCreatedAt_COM530()
    {
        await InitAsync();
        await _repo.SaveAsync(Creds("g1"));
        using (var cmd = _db.GetConnection().CreateCommand())
        {
            cmd.CommandText = "UPDATE sustats_credentials SET created_at = '2020-01-02 03:04:05' WHERE guild_id = 'g1';";
            cmd.ExecuteNonQuery();
        }

        await _repo.SaveAsync(Creds("g1", "Zmieniona"));
        _settings.UpdateSingleField("active_sustats_guild_id", "g1");

        var active = (await _repo.GetActiveAsync())!;
        Assert.Equal(new DateTime(2020, 1, 2, 3, 4, 5), active.CreatedAt);
    }

    [Fact]
    public async Task Save_NullEncryptedFieldsAndName_AreStoredAsEmptyStrings()
    {
        await InitAsync();
        await _repo.SaveAsync(new SustatsCredentials
        {
            GuildId = "g1",
            ServerName = null!,
            TokenEncrypted = null!,
            SecretEncrypted = null!,
            Endpoint = null!
        });
        _settings.UpdateSingleField("active_sustats_guild_id", "g1");

        var active = (await _repo.GetActiveAsync())!;
        Assert.Equal("", active.ServerName);
        Assert.Equal("", active.TokenEncrypted);
        Assert.Equal("", active.SecretEncrypted);
        Assert.Equal("", active.Endpoint);
    }

    [Fact]
    public async Task Save_Null_Throws()
    {
        await InitAsync();

        await Assert.ThrowsAsync<ArgumentNullException>(() => _repo.SaveAsync(null!));
    }

    [Fact]
    public async Task Delete_RemovesOnlyThatServer_COM530()
    {
        await InitAsync();
        await _repo.SaveAsync(Creds("g1"));
        await _repo.SaveAsync(Creds("g2"));
        _settings.UpdateSingleField("active_sustats_guild_id", "g1");

        await _repo.DeleteAsync("g1");

        Assert.Equal(1, CountRows());
        Assert.Null(await _repo.GetActiveAsync());
        _settings.UpdateSingleField("active_sustats_guild_id", "g2");
        Assert.Equal("g2", (await _repo.GetActiveAsync())!.GuildId);
    }

    [Fact]
    public async Task Delete_UnknownGuild_IsHarmless()
    {
        await InitAsync();
        await _repo.SaveAsync(Creds("g1"));

        await _repo.DeleteAsync("nie-ma-takiego");

        Assert.Equal(1, CountRows());
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public async Task Delete_EmptyGuildId_Throws(string? guildId)
    {
        await InitAsync();

        await Assert.ThrowsAsync<ArgumentException>(() => _repo.DeleteAsync(guildId!));
    }

    [Fact]
    public async Task DeleteAll_RemovesEverythingAndActiveIsNull_COM530()
    {
        await InitAsync();
        await _repo.SaveAsync(Creds("g1"));
        await _repo.SaveAsync(Creds("g2"));
        _settings.UpdateSingleField("active_sustats_guild_id", "g1");

        await _repo.DeleteAllAsync();

        Assert.Equal(0, CountRows());
        Assert.Null(await _repo.GetActiveAsync());
    }

    [Fact]
    public async Task ClearedActiveSetting_StoredAsEmptyString_MatchesNoServer()
    {
        // Obserwacja (3) z dokumentu SUStats: UpdateSingleField(..., null) zapisuje pusty tekst zamiast NULL.
        await InitAsync();
        await _repo.SaveAsync(Creds("g1"));
        _settings.UpdateSingleField("active_sustats_guild_id", "g1");
        Assert.NotNull(await _repo.GetActiveAsync());

        _settings.UpdateSingleField("active_sustats_guild_id", null);

        using var cmd = _db.GetConnection().CreateCommand();
        cmd.CommandText = "SELECT active_sustats_guild_id FROM user_settings WHERE id = 1;";
        Assert.Equal("", cmd.ExecuteScalar());
        Assert.Null(await _repo.GetActiveAsync());
    }

    [Fact]
    public async Task SavedCredentials_SurviveDatabaseReopen_COM530()
    {
        var dbPath = Path.Combine(_temp.Path, "reopen", "susmodder.db");
        _db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path, dbPath);
        _repo = new SustatsCredentialsRepository(_db);
        await _repo.SaveAsync(Creds("g1", "Alfa"));
        new UserSettingsRepository(_db).UpdateSingleField("active_sustats_guild_id", "g1");
        await _db.DisposeAsync();

        _db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path, dbPath);

        var active = await new SustatsCredentialsRepository(_db).GetActiveAsync();
        Assert.Equal("Alfa", active!.ServerName);
    }
}
