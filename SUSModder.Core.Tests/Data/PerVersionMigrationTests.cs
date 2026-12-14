using Microsoft.Data.Sqlite;
using SUSModder.Core.Data;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Data;

/// <summary>
/// Migracje v2..v13, v23 i v24 osobno (SM-SET-150): baza w wersji N-1 z danymi użytkownika jest podnoszona
/// do najnowszej, a test sprawdza skutek właśnie migracji N (nowa kolumna/tabela, wartość domyślna na już
/// istniejących wierszach, działanie ograniczeń) oraz to, że dane sprzed migracji nie zmieniły się.
/// Drugi test dla każdej wersji powtarza migrację na bazie, która ma już jej skutki (EnsureColumn, IF NOT EXISTS).
/// Bazy vN budowane z bieżącego schematu: <see cref="MigrationCharacterizationTests.SeedDatabaseAtVersionAsync"/>.
/// </summary>
public sealed class PerVersionMigrationTests : IDisposable
{
    private readonly TempDirectory _tempDir = new("migr-per-version");

    public static TheoryData<int> Versions()
    {
        var data = new TheoryData<int>();
        for (var v = 2; v <= 13; v++)
            data.Add(v);
        data.Add(23);
        data.Add(24);
        return data;
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Migration_FromPreviousVersion_AppliesItsOwnChangeAndKeepsExistingRows(int version)
    {
        var dbPath = Path.Combine(_tempDir.Path, $"from-v{version - 1}.db");
        await MigrationCharacterizationTests.SeedDatabaseAtVersionAsync(dbPath, version - 1);
        Assert.Equal(version - 1L, Scalar(dbPath, "PRAGMA user_version;"));

        await using (var db = new DatabaseService(dbPath))
            await db.InitializeAsync();

        Assert.Equal(DatabaseService.LatestSchemaVersion, (int)Scalar(dbPath, "PRAGMA user_version;"));
        Assert.True(File.Exists(dbPath + ".bak"));
        using var conn = Open(dbPath);
        Exec(conn, "PRAGMA foreign_keys = ON;");

        // Dane sprzed migracji nietknięte.
        Assert.Equal("steam|light|pl|/mods",
            Text(conn, "SELECT mode || '|' || theme || '|' || language || '|' || mods_install_path FROM user_settings WHERE id = 1;"));
        Assert.Equal("TOU|5.0.0", Text(conn, "SELECT ModName || '|' || ModVersion FROM mods WHERE Id = 42;"));

        VerifyMigrationEffect(conn, version);
    }

    [Theory]
    [MemberData(nameof(Versions))]
    public async Task Migration_AlreadyAppliedButVersionNotBumped_IsRepeatedWithoutErrorOrDataLoss(int version)
    {
        var dbPath = Path.Combine(_tempDir.Path, $"repeat-v{version}.db");
        await MigrationCharacterizationTests.SeedDatabaseAtVersionAsync(dbPath, version);
        // Skutki migracji N są w bazie, ale user_version wskazuje N-1 (np. przerwany zapis wersji).
        Exec(dbPath, $"PRAGMA user_version = {version - 1};");

        await using (var db = new DatabaseService(dbPath))
            await db.InitializeAsync();

        Assert.Equal(DatabaseService.LatestSchemaVersion, (int)Scalar(dbPath, "PRAGMA user_version;"));
        Assert.Equal(MigrationCharacterizationTests.Normalize(MigrationCharacterizationTests.ExpectedSchema),
            MigrationCharacterizationTests.Snapshot(dbPath));
        using var conn = Open(dbPath);
        Assert.Equal("steam|light|pl|/mods",
            Text(conn, "SELECT mode || '|' || theme || '|' || language || '|' || mods_install_path FROM user_settings WHERE id = 1;"));
        Assert.Equal("TOU|5.0.0", Text(conn, "SELECT ModName || '|' || ModVersion FROM mods WHERE Id = 42;"));
        // Instancje istnieją w seedzie dopiero od v5; powtórzenie v6 (wersja wejściowa <= 5) usuwa wpisy legacy,
        // to jedyna migracja zmieniająca dane.
        Assert.Equal(version >= 5 ? 1L : 0L, Scalar(conn, "SELECT COUNT(*) FROM mod_instances WHERE instance_id = 'inst-manual';"));
        Assert.Equal(version >= 7 ? 1L : 0L, Scalar(conn, "SELECT COUNT(*) FROM mod_instances WHERE instance_id = 'inst-legacy';"));
    }

    private static void VerifyMigrationEffect(SqliteConnection conn, int version)
    {
        switch (version)
        {
            case 2:
                Assert.Null(Value(conn, "SELECT active_sustats_guild_id FROM user_settings WHERE id = 1;"));
                Exec(conn, "INSERT INTO discord_auth (id, access_token_enc, refresh_token_enc, expires_at) VALUES (1, 'a', 'r', '2030-01-01');");
                Assert.Equal("Bearer", Text(conn, "SELECT token_type FROM discord_auth WHERE id = 1;"));
                Assert.ThrowsAny<SqliteException>(() => Exec(conn,
                    "INSERT INTO discord_auth (id, access_token_enc, refresh_token_enc, expires_at) VALUES (2, 'a', 'r', '2030-01-01');"));
                Exec(conn, "INSERT INTO sustats_credentials (guild_id, server_name, token_enc, secret_enc, endpoint) VALUES ('g', 'S', 't', 's', 'https://e');");
                Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM sustats_credentials;"));
                break;
            case 3:
                Assert.Null(Value(conn, "SELECT LobbyRegionBaseUrl FROM mods WHERE Id = 42;"));
                Assert.Equal(0L, Scalar(conn, "SELECT SupportsLobbySharing FROM mods WHERE Id = 42;"));
                break;
            case 4:
                Assert.Equal("1|0", Text(conn, "SELECT mod_packs_enabled || '|' || mod_packs_auto_install FROM user_settings WHERE id = 1;"));
                break;
            case 5:
                Exec(conn, """
                    INSERT INTO mod_instances (instance_id, display_name, base_mod_id, base_mod_name, install_path)
                    VALUES ('i1', 'N', 42, 'TOU', '/mods/n');
                    INSERT INTO mod_instance_dlls (instance_id, dll_name) VALUES ('i1', 'x.dll');
                    INSERT INTO mod_instance_configs (instance_id, config_type, config_json) VALUES ('i1', 'tou', '{}');
                    """);
                Assert.Equal("manual", Text(conn, "SELECT origin FROM mod_instances WHERE instance_id = 'i1';"));
                Exec(conn, "DELETE FROM mod_instances WHERE instance_id = 'i1';");
                Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM mod_instance_dlls;"));
                Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM mod_instance_configs;"));
                break;
            case 6:
                // Seed wersji 5 zawiera wpis legacy i ręczny; migracja usuwa tylko legacy.
                Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM mod_instances WHERE origin = 'legacy';"));
                Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM mod_instances WHERE instance_id = 'inst-manual';"));
                break;
            case 7:
                Assert.Equal(0L, Scalar(conn, "SELECT glass_reduce_transparency FROM user_settings WHERE id = 1;"));
                break;
            case 8:
                Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM sync_state;"));
                Exec(conn, "INSERT INTO sync_state (key) VALUES ('catalog');");
                Assert.Equal("0|0", Text(conn, "SELECT failure_count || '|' || schema_version FROM sync_state WHERE key = 'catalog';"));
                Assert.ThrowsAny<SqliteException>(() => Exec(conn,
                    "INSERT INTO compatibility_cache (full_mod_id, full_mod_version, dll_mod_id, dll_mod_version, status, fetched_at_utc) VALUES (1, '1', 2, '1', 'BAD', 'x');"));
                Exec(conn, "INSERT INTO compatibility_cache (full_mod_id, full_mod_version, dll_mod_id, dll_mod_version, status, fetched_at_utc) VALUES (1, '1', 2, '1', 'F', 'x');");
                Assert.Equal(1L, Scalar(conn, "SELECT is_exact_version FROM compatibility_cache;"));
                break;
            case 9:
                Assert.Equal(0L, Scalar(conn, "SELECT prefer_depot_downloader FROM user_settings WHERE id = 1;"));
                break;
            case 10:
                foreach (var column in new[] { "VtScanStatus", "VtPermalink", "VtLastCheckedAt", "VtStats", "VtAiReviewStatus", "VtAiReviewSummary" })
                    Assert.Null(Value(conn, $"SELECT {column} FROM mods WHERE Id = 42;"));
                break;
            case 11:
                Assert.Equal("|", Text(conn, "SELECT mod_pack_share_creator_name || '|' || mod_pack_share_discord_invite FROM user_settings WHERE id = 1;"));
                break;
            case 12:
                Assert.Equal(0L, Scalar(conn, "SELECT developer_mode FROM user_settings WHERE id = 1;"));
                break;
            case 13:
                Assert.Equal("", Text(conn, "SELECT support_banner_dismissed_at FROM user_settings WHERE id = 1;"));
                break;
            case 23:
                Assert.Equal(0L, Scalar(conn, "SELECT chat_anchored FROM user_settings WHERE id = 1;"));
                break;
            case 24:
                Assert.Null(Value(conn, "SELECT repair_paused_origin FROM mod_instances WHERE instance_id = 'inst-manual';"));
                Exec(conn, "UPDATE mod_instances SET repair_paused_origin = 'pack' WHERE instance_id = 'inst-manual';");
                Assert.Equal("pack", Text(conn, "SELECT repair_paused_origin FROM mod_instances WHERE instance_id = 'inst-manual';"));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(version));
        }
    }

    private static SqliteConnection Open(string dbPath)
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString());
        conn.Open();
        return conn;
    }

    private static void Exec(string dbPath, string sql)
    {
        using var conn = Open(dbPath);
        Exec(conn, sql);
    }

    private static void Exec(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static long Scalar(string dbPath, string sql)
    {
        using var conn = Open(dbPath);
        return Scalar(conn, sql);
    }

    private static long Scalar(SqliteConnection conn, string sql) => Convert.ToInt64(Value(conn, sql) ?? 0L);

    private static string Text(SqliteConnection conn, string sql) => Convert.ToString(Value(conn, sql)) ?? "";

    private static object? Value(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        var result = cmd.ExecuteScalar();
        return result is DBNull ? null : result;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _tempDir.Dispose();
    }
}
