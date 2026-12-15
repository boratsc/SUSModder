using Microsoft.Data.Sqlite;
using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Data;

/// <summary>
/// Wspólne podłoże testów lokalnego katalogu modów (SUS-72): prawdziwa baza SQLite w katalogu
/// tymczasowym, atrapa klienta API i narzędzia do surowego odczytu/zapisu wierszy tabeli mods.
/// </summary>
public abstract class ModRepositoryTestBase : IAsyncLifetime
{
    protected const string StaticBase = "https://static.example.test";
    protected const string ApiBase = "https://api.example.test/v2";

    private readonly TempDirectory _temp = new("mod-repo");
    protected DatabaseService Db { get; private set; } = null!;
    protected Mock<ISUSModderApiClient> Api { get; } = new(MockBehavior.Strict);
    protected ModRepository Repo { get; private set; } = null!;

    /// <summary>Liczba wywołań pobrania katalogu z API.</summary>
    protected int CatalogFetches { get; private set; }

    /// <summary>Wynik zwracany przez atrapę API; null oznacza wyjątek sieciowy.</summary>
    protected List<ModConfiguration>? ApiCatalog { get; set; } = new();

    public async ValueTask InitializeAsync()
    {
        Db = new DatabaseService(Path.Combine(_temp.Path, "susmodder.db"));
        await Db.InitializeAsync();
        Exec("DELETE FROM mods;");
        Api.SetupGet(a => a.BaseUrl).Returns(ApiBase);
        Api.SetupGet(a => a.StaticAssetsBaseUrl).Returns(StaticBase);
        Api.Setup(a => a.GetCatalogAsModConfigurationsAsync(It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                CatalogFetches++;
                if (ApiCatalog is null)
                    throw new HttpRequestException("offline");
                return Task.FromResult(ApiCatalog);
            });
        Repo = new ModRepository(Db, Api.Object);
    }

    public async ValueTask DisposeAsync()
    {
        await Db.DisposeAsync();
        SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    protected static ModConfiguration Full(int id, string name = "Town of Us", string version = "1.0.0") => new()
    {
        Id = id,
        ModName = name,
        ModType = "full",
        ModVersion = version,
        AmongVersion = "2026.8.18",
        GitHubRepoOrLink = "https://example.test/" + id
    };

    protected static ModConfiguration Dll(int id, string name = "Dll Mod") => new()
    {
        Id = id,
        ModName = name,
        ModType = "dll",
        ModVersion = "1.0.0"
    };

    protected static ModConfiguration Vanilla(int id = 0, string? installPath = null) => new()
    {
        Id = id,
        ModName = "AmongUs",
        ModType = "Vanilla",
        PngFileName = "Vanilla.png",
        InstallPath = installPath
    };

    protected void Exec(string sql, params (string Name, object? Value)[] parameters)
    {
        using var cmd = Db.GetConnection().CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    protected T? Scalar<T>(string sql, params (string Name, object? Value)[] parameters)
    {
        using var cmd = Db.GetConnection().CreateCommand();
        cmd.CommandText = sql;
        foreach (var (name, value) in parameters)
            cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var result = cmd.ExecuteScalar();
        if (result is null || result is DBNull)
            return default;
        return (T)Convert.ChangeType(result, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
    }

    protected int RowCount() => Scalar<int>("SELECT COUNT(*) FROM mods;");

    /// <summary>Surowa wartość kolumny wiersza (bez pamięci podręcznej repozytorium).</summary>
    protected T? Column<T>(int id, string column) =>
        Scalar<T>($"SELECT {column} FROM mods WHERE Id = @id;", ("@id", id));

    /// <summary>Wymusza datę UpdatedAt w przeszłości, żeby wykryć każdy kolejny zapis wiersza.</summary>
    protected void MarkRowsAsOld() => Exec("UPDATE mods SET UpdatedAt = '2000-01-01 00:00:00';");

    protected string? UpdatedAt(int id) => Column<string>(id, "UpdatedAt");

    /// <summary>Świeża instancja repozytorium na tej samej bazie (bez pamięci podręcznej).</summary>
    protected ModRepository Reopen() => new(Db, Api.Object);
}
