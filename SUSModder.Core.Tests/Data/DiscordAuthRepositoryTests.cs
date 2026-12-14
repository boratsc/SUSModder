using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Core.Tests.Support;
using Xunit;

namespace SUSModder.Core.Tests.Data;

/// <summary>SUS-72 (SM-COM-491, 493, 496): repozytorium tokenów Discord. Prawdziwa baza SQLite w katalogu tymczasowym, sztuczne dane.</summary>
public class DiscordAuthRepositoryTests : IAsyncDisposable
{
    private readonly TempDirectory _temp = new("discord-auth-repo");
    private DatabaseService _db = null!;

    private async Task<DiscordAuthRepository> NewRepoAsync()
    {
        _db ??= await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        return new DiscordAuthRepository(_db);
    }

    public async ValueTask DisposeAsync()
    {
        if (_db is not null) await _db.DisposeAsync();
        _temp.Dispose();
    }

    private static DiscordTokenInfo Token(string suffix = "1", DateTime? expires = null) => new()
    {
        AccessTokenEncrypted = "enc:a" + suffix,
        RefreshTokenEncrypted = "enc:r" + suffix,
        TokenType = "Bearer",
        ExpiresAt = expires ?? DateTime.UtcNow.AddHours(1),
        DiscordUserId = "42",
        DiscordUsername = "tester"
    };

    [Fact]
    public async Task EmptyDatabase_HasNoToken()
    {
        var repo = await NewRepoAsync();

        Assert.Null(await repo.GetTokenInfoAsync());
    }

    [Fact]
    public async Task Save_ThenReadFromFreshRepository_RoundTripsAllFields()
    {
        var repo = await NewRepoAsync();
        var expires = new DateTime(2030, 5, 6, 7, 8, 9, DateTimeKind.Utc);
        await repo.SaveTokenInfoAsync(Token("1", expires));

        var loaded = await new DiscordAuthRepository(_db).GetTokenInfoAsync();

        Assert.NotNull(loaded);
        Assert.Equal("enc:a1", loaded!.AccessTokenEncrypted);
        Assert.Equal("enc:r1", loaded.RefreshTokenEncrypted);
        Assert.Equal("Bearer", loaded.TokenType);
        Assert.Equal("42", loaded.DiscordUserId);
        Assert.Equal("tester", loaded.DiscordUsername);
        Assert.Equal(expires, loaded.ExpiresAt.ToUniversalTime());
    }

    [Fact]
    public async Task Loaded_ExpiresAt_IsUtcSoComparisonWithUtcNowIsCorrect_COM493()
    {
        // Regresja: DateTime.Parse zwracał czas lokalny, więc token wygasły 10 minut temu wyglądał na ważny w strefach na wschód od UTC.
        var repo = await NewRepoAsync();
        await repo.SaveTokenInfoAsync(Token("1", DateTime.UtcNow.AddMinutes(-10)));

        var loaded = (await new DiscordAuthRepository(_db).GetTokenInfoAsync())!;

        Assert.Equal(DateTimeKind.Utc, loaded.ExpiresAt.Kind);
        Assert.True(loaded.ExpiresAt < DateTime.UtcNow);
    }

    [Fact]
    public async Task Save_Twice_KeepsSingleRowAndReplacesValues()
    {
        var repo = await NewRepoAsync();
        await repo.SaveTokenInfoAsync(Token("1"));
        await repo.SaveTokenInfoAsync(Token("2"));

        var loaded = await new DiscordAuthRepository(_db).GetTokenInfoAsync();

        Assert.Equal("enc:a2", loaded!.AccessTokenEncrypted);
        using var cmd = _db.GetConnection().CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM discord_auth;";
        Assert.Equal(1L, cmd.ExecuteScalar());
    }

    [Fact]
    public async Task Save_NullOptionalFields_AreStoredAsNullAndReadBack()
    {
        var repo = await NewRepoAsync();
        var token = Token();
        token.DiscordUserId = null;
        token.DiscordUsername = null;
        token.TokenType = null!;

        await repo.SaveTokenInfoAsync(token);

        var loaded = (await new DiscordAuthRepository(_db).GetTokenInfoAsync())!;
        Assert.Null(loaded.DiscordUserId);
        Assert.Null(loaded.DiscordUsername);
        Assert.Equal("Bearer", loaded.TokenType);
    }

    [Fact]
    public async Task Save_Update_KeepsOriginalCreatedAt()
    {
        var repo = await NewRepoAsync();
        await repo.SaveTokenInfoAsync(Token("1"));
        using (var cmd = _db.GetConnection().CreateCommand())
        {
            cmd.CommandText = "UPDATE discord_auth SET created_at = '2020-01-02 03:04:05' WHERE id = 1;";
            cmd.ExecuteNonQuery();
        }

        await repo.SaveTokenInfoAsync(Token("2"));

        var loaded = (await new DiscordAuthRepository(_db).GetTokenInfoAsync())!;
        Assert.Equal(new DateTime(2020, 1, 2, 3, 4, 5), loaded.CreatedAt);
    }

    [Fact]
    public async Task Get_IsServedFromCache_UntilClear()
    {
        var repo = await NewRepoAsync();
        await repo.SaveTokenInfoAsync(Token("1"));
        using (var cmd = _db.GetConnection().CreateCommand())
        {
            cmd.CommandText = "UPDATE discord_auth SET access_token_enc = 'enc:zmienione-poza-repo' WHERE id = 1;";
            cmd.ExecuteNonQuery();
        }

        Assert.Equal("enc:a1", (await repo.GetTokenInfoAsync())!.AccessTokenEncrypted);
        Assert.Equal("enc:zmienione-poza-repo", (await new DiscordAuthRepository(_db).GetTokenInfoAsync())!.AccessTokenEncrypted);
    }

    [Fact]
    public async Task Clear_RemovesTokenFromDatabaseAndCache_COM496()
    {
        var repo = await NewRepoAsync();
        await repo.SaveTokenInfoAsync(Token("1"));
        Assert.NotNull(await repo.GetTokenInfoAsync());

        await repo.ClearTokenAsync();

        Assert.Null(await repo.GetTokenInfoAsync());
        Assert.Null(await new DiscordAuthRepository(_db).GetTokenInfoAsync());
    }

    [Fact]
    public async Task Clear_WithoutToken_IsHarmless()
    {
        var repo = await NewRepoAsync();

        await repo.ClearTokenAsync();

        Assert.Null(await repo.GetTokenInfoAsync());
    }

    [Fact]
    public async Task SaveAfterClear_WorksAgain()
    {
        var repo = await NewRepoAsync();
        await repo.SaveTokenInfoAsync(Token("1"));
        await repo.ClearTokenAsync();

        await repo.SaveTokenInfoAsync(Token("3"));

        Assert.Equal("enc:a3", (await new DiscordAuthRepository(_db).GetTokenInfoAsync())!.AccessTokenEncrypted);
    }

    [Fact]
    public void Constructor_NullDatabase_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new DiscordAuthRepository(null!));
        Assert.Throws<ArgumentNullException>(() => new SustatsCredentialsRepository(null!));
        Assert.Throws<ArgumentNullException>(() => new TouConfigRepository(null!));
    }
}
