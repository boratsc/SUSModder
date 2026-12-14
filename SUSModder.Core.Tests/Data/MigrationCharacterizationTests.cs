using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using SUSModder.Core.Data;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Data;

/// <summary>
/// Testy charakteryzujące migracje schematu na prawdziwym SQLite (SUS-40, SM-SET-150/155).
/// Oczekiwany schemat <see cref="ExpectedSchema"/> zapisano z kodu sprzed refaktoru ApplyMigrations;
/// każda ścieżka (nowa baza, start z v0..v23, ponowny start, wznowienie po przerwanej migracji)
/// musi dać dokładnie ten schemat i zachować dane. Bazę vN budujemy z bieżącego schematu,
/// usuwając to, co dodały migracje &gt; N (historyczne pliki baz nie są w repozytorium).
/// </summary>
public class MigrationCharacterizationTests : IDisposable
{
    private readonly TempDirectory _tempDir = new("migr-char");

    // Kolumny porządkowane po nazwie: ALTER TABLE dopisuje kolumnę na końcu, więc kolejność
    // w bazie migrowanej różni się od świeżej, a typ/NOT NULL/DEFAULT/PK muszą być identyczne.
    internal const string ExpectedSchema = """
        table compatibility_cache
          dll_mod_id INTEGER NOT NULL PK3
          dll_mod_version TEXT NOT NULL PK4
          fetched_at_utc TEXT NOT NULL
          full_mod_id INTEGER NOT NULL PK1
          full_mod_version TEXT NOT NULL PK2
          is_exact_version INTEGER NOT NULL DEFAULT 1
          source_updated_at TEXT
          status TEXT NOT NULL
          warning TEXT
          check status IN ('F','W','NT','NW')
        table discord_auth
          access_token_enc TEXT NOT NULL
          created_at TEXT NOT NULL DEFAULT datetime('now')
          discord_user_id TEXT
          discord_username TEXT
          expires_at TEXT NOT NULL
          id INTEGER PK1
          refresh_token_enc TEXT NOT NULL
          token_type TEXT NOT NULL DEFAULT 'Bearer'
          updated_at TEXT NOT NULL DEFAULT datetime('now')
          check id = 1
        table favorite_mods
          created_at TEXT NOT NULL DEFAULT datetime('now')
          mod_id INTEGER NOT NULL PK1
        table icon_assignments
          asset_id TEXT NOT NULL DEFAULT ''
          assignment_key TEXT NOT NULL PK1
          content_type TEXT NOT NULL DEFAULT ''
          is_removed INTEGER NOT NULL DEFAULT 0
          schema_version INTEGER NOT NULL DEFAULT 0
          sha256 TEXT NOT NULL DEFAULT ''
          size_bytes INTEGER NOT NULL DEFAULT 0
          updated_at TEXT NOT NULL DEFAULT datetime('now')
          url TEXT NOT NULL DEFAULT ''
        table mod_instance_configs
          config_json TEXT NOT NULL
          config_name TEXT NOT NULL DEFAULT ''
          config_type TEXT NOT NULL
          created_at TEXT NOT NULL DEFAULT datetime('now')
          id INTEGER PK1
          instance_id TEXT NOT NULL
          updated_at TEXT NOT NULL DEFAULT datetime('now')
          fk instance_id -> mod_instances(instance_id) ON DELETE CASCADE ON UPDATE NO ACTION
        table mod_instance_dlls
          created_at TEXT NOT NULL DEFAULT datetime('now')
          dll_mod_id INTEGER
          dll_name TEXT NOT NULL
          dll_version TEXT NOT NULL DEFAULT ''
          id INTEGER PK1
          installed_path TEXT NOT NULL DEFAULT ''
          instance_id TEXT NOT NULL
          sha256 TEXT
          source TEXT NOT NULL DEFAULT 'catalog'
          vt_status TEXT NOT NULL DEFAULT 'unknown'
          fk instance_id -> mod_instances(instance_id) ON DELETE CASCADE ON UPDATE NO ACTION
        table mod_instances
          among_version TEXT NOT NULL DEFAULT ''
          auto_update_enabled INTEGER NOT NULL DEFAULT 0
          base_mod_id INTEGER NOT NULL
          base_mod_name TEXT NOT NULL
          created_at TEXT NOT NULL DEFAULT datetime('now')
          display_name TEXT NOT NULL
          full_mod_version TEXT NOT NULL DEFAULT ''
          install_path TEXT NOT NULL
          instance_id TEXT PK1
          last_launched_at TEXT
          notes TEXT NOT NULL DEFAULT ''
          origin TEXT NOT NULL DEFAULT 'manual'
          pinned_version TEXT
          platform TEXT NOT NULL DEFAULT ''
          repair_paused_origin TEXT
          source_pack_code TEXT
          updated_at TEXT NOT NULL DEFAULT datetime('now')
        table mods
          AmongVersion TEXT NOT NULL DEFAULT ''
          AvailableReleases TEXT NOT NULL DEFAULT '[]'
          CreatedAt TEXT NOT NULL DEFAULT datetime('now')
          Description TEXT NOT NULL DEFAULT ''
          DllInstallPath TEXT
          EpicGitHubRepoOrLink TEXT
          GitHubRepoOrLink TEXT NOT NULL DEFAULT ''
          HasRoles INTEGER
          Id INTEGER PK1
          InstallPath TEXT
          IsBeta INTEGER NOT NULL DEFAULT 0
          LastUpdated TEXT
          LatestBetaVersion TEXT
          LatestStableVersion TEXT
          LobbyRegionBaseUrl TEXT
          ModName TEXT NOT NULL
          ModType TEXT NOT NULL
          ModVersion TEXT NOT NULL DEFAULT ''
          PngFileName TEXT NOT NULL
          SupportsLobbySharing INTEGER NOT NULL DEFAULT 0
          UpdatedAt TEXT NOT NULL DEFAULT datetime('now')
          VtAiReviewStatus TEXT
          VtAiReviewSummary TEXT
          VtLastCheckedAt TEXT
          VtPermalink TEXT
          VtScanStatus TEXT
          VtStats TEXT
          popularity_30d INTEGER NOT NULL DEFAULT 0
          check ModType IN ('full', 'dll', 'Vanilla')
        table sustats_credentials
          created_at TEXT NOT NULL DEFAULT datetime('now')
          endpoint TEXT NOT NULL
          guild_id TEXT PK1
          secret_enc TEXT NOT NULL
          server_name TEXT NOT NULL
          token_enc TEXT NOT NULL
          updated_at TEXT NOT NULL DEFAULT datetime('now')
        table sync_state
          etag TEXT
          failure_count INTEGER NOT NULL DEFAULT 0
          key TEXT PK1
          last_attempt_utc TEXT
          last_error_code TEXT
          last_modified TEXT
          last_success_utc TEXT
          next_allowed_attempt_utc TEXT
          schema_version INTEGER NOT NULL DEFAULT 0
        table tou_configs
          created_at TEXT NOT NULL DEFAULT datetime('now')
          hash TEXT NOT NULL
          id INTEGER PK1
        table user_settings
          active_sustats_guild_id TEXT DEFAULT NULL
          av_warning_sig TEXT NOT NULL DEFAULT ''
          chat_anchored INTEGER NOT NULL DEFAULT 0
          chat_read_watermark_unix_ms INTEGER NOT NULL DEFAULT 0
          chat_rules_acknowledged_version INTEGER NOT NULL DEFAULT 0
          developer_mode INTEGER NOT NULL DEFAULT 0
          environment_check_prompt_version INTEGER NOT NULL DEFAULT 0
          first_run_date TEXT NOT NULL DEFAULT ''
          glass_reduce_transparency INTEGER NOT NULL DEFAULT 0
          id INTEGER PK1
          language TEXT NOT NULL DEFAULT ''
          last_launch_id INTEGER NOT NULL DEFAULT 0
          last_seen_version TEXT NOT NULL DEFAULT ''
          legendary_release_asset TEXT NOT NULL DEFAULT ''
          legendary_release_sha256 TEXT NOT NULL DEFAULT ''
          legendary_release_source TEXT NOT NULL DEFAULT ''
          legendary_release_tag TEXT NOT NULL DEFAULT ''
          legendary_use_pinned INTEGER NOT NULL DEFAULT 1
          license_accepted INTEGER NOT NULL DEFAULT 0
          minimize_to_tray INTEGER NOT NULL DEFAULT 1
          mod_list_sort TEXT NOT NULL DEFAULT 'PopularityDesc'
          mod_pack_share_creator_name TEXT NOT NULL DEFAULT ''
          mod_pack_share_discord_invite TEXT NOT NULL DEFAULT ''
          mod_packs_auto_install INTEGER NOT NULL DEFAULT 0
          mod_packs_enabled INTEGER NOT NULL DEFAULT 1
          mode TEXT NOT NULL DEFAULT ''
          mods_install_path TEXT NOT NULL DEFAULT ''
          prefer_depot_downloader INTEGER NOT NULL DEFAULT 0
          settings_version INTEGER NOT NULL DEFAULT 0
          show_quick_launch_tray INTEGER NOT NULL DEFAULT 1
          support_banner_dismissed_at TEXT NOT NULL DEFAULT ''
          telemetry_enabled INTEGER NOT NULL DEFAULT 1
          theme TEXT NOT NULL DEFAULT 'dark'
          tray_first_minimize_shown INTEGER NOT NULL DEFAULT 0
          update_channel TEXT NOT NULL DEFAULT 'release'
          vanilla_install_path TEXT NOT NULL DEFAULT ''
          check id = 1
        index idx_compat_cache_dll ON compatibility_cache: CREATE INDEX idx_compat_cache_dll ON compatibility_cache(dll_mod_id, dll_mod_version)
        index idx_compat_cache_full ON compatibility_cache: CREATE INDEX idx_compat_cache_full ON compatibility_cache(full_mod_id, full_mod_version)
        index idx_mod_instance_configs_instance ON mod_instance_configs: CREATE INDEX idx_mod_instance_configs_instance ON mod_instance_configs(instance_id)
        index idx_mod_instance_dlls_instance ON mod_instance_dlls: CREATE INDEX idx_mod_instance_dlls_instance ON mod_instance_dlls(instance_id)
        index idx_mod_instances_base_mod_id ON mod_instances: CREATE INDEX idx_mod_instances_base_mod_id ON mod_instances(base_mod_id)
        index idx_mod_instances_install_path ON mod_instances: CREATE INDEX idx_mod_instances_install_path ON mod_instances(install_path)
        index idx_mods_name ON mods: CREATE INDEX idx_mods_name ON mods(ModName)
        index idx_mods_type ON mods: CREATE INDEX idx_mods_type ON mods(ModType)
        index idx_tou_configs_hash ON tou_configs: CREATE INDEX idx_tou_configs_hash ON tou_configs(hash)
        index sqlite_autoindex_compatibility_cache_1 ON compatibility_cache
        index sqlite_autoindex_icon_assignments_1 ON icon_assignments
        index sqlite_autoindex_mod_instances_1 ON mod_instances
        index sqlite_autoindex_sustats_credentials_1 ON sustats_credentials
        index sqlite_autoindex_sync_state_1 ON sync_state
        user_version 24
        """;

    [Fact]
    public async Task EmptyDatabase_CreatesLatestSchema()
    {
        var dbPath = Path.Combine(_tempDir.Path, "new.db");

        await using (var db = new DatabaseService(dbPath))
            await db.InitializeAsync();

        Assert.Equal(DatabaseService.LatestSchemaVersion, ReadVersion(dbPath));
        Assert.Equal(Normalize(ExpectedSchema), Snapshot(dbPath));
    }

    public static TheoryData<int> StartVersions()
    {
        var data = new TheoryData<int>();
        for (var v = 0; v < DatabaseService.LatestSchemaVersion; v++)
            data.Add(v);
        return data;
    }

    [Theory]
    [MemberData(nameof(StartVersions))]
    public async Task DatabaseAtVersion_MigratesToLatestSchema_PreservingData(int startVersion)
    {
        var dbPath = Path.Combine(_tempDir.Path, $"v{startVersion}.db");
        await SeedDatabaseAtVersionAsync(dbPath, startVersion);

        await using (var db = new DatabaseService(dbPath))
            await db.InitializeAsync();

        Assert.Equal(DatabaseService.LatestSchemaVersion, ReadVersion(dbPath));
        Assert.Equal(Normalize(ExpectedSchema), Snapshot(dbPath));
        AssertSeedDataPreserved(dbPath, startVersion);
        Assert.True(File.Exists(dbPath + ".bak"), "Migracja z wersji starszej musi zostawić kopię .bak.");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(13)]
    [InlineData(23)]
    public async Task SecondInitialization_IsIdempotent(int startVersion)
    {
        var dbPath = Path.Combine(_tempDir.Path, $"idem-v{startVersion}.db");
        await SeedDatabaseAtVersionAsync(dbPath, startVersion);

        await using (var db = new DatabaseService(dbPath))
            await db.InitializeAsync();
        var afterFirst = Snapshot(dbPath);
        File.Delete(dbPath + ".bak");

        await using (var db = new DatabaseService(dbPath))
            await db.InitializeAsync();

        Assert.Equal(afterFirst, Snapshot(dbPath));
        Assert.Equal(DatabaseService.LatestSchemaVersion, ReadVersion(dbPath));
        AssertSeedDataPreserved(dbPath, startVersion);
        Assert.False(File.Exists(dbPath + ".bak"), "Ponowny start bieżącej bazy nie może uruchamiać migracji.");
    }

    [Fact]
    public async Task InterruptedMigration_StopsAtLastCommittedVersion_AndResumesOnNextStart()
    {
        // Wznowienie po awarii: v5 -> v6 usuwa wpisy legacy; wyzwalacz blokujący DELETE przerywa v6.
        // Atomowość (rollback wcześniejszych kroków) dowodzi FailedMigration_RollsBackEarlierChangesOfSameMigration.
        var dbPath = Path.Combine(_tempDir.Path, "interrupted.db");
        await SeedDatabaseAtVersionAsync(dbPath, 5);
        Exec(dbPath, """
            CREATE TRIGGER block_legacy_delete BEFORE DELETE ON mod_instances
            BEGIN SELECT RAISE(ABORT, 'blocked by test'); END;
            """);

        await using (var db = new DatabaseService(dbPath))
        {
            var ex = await Assert.ThrowsAnyAsync<SqliteException>(() => db.InitializeAsync());
            Assert.True(MigrationFailureInfo.TryGetVersion(ex, out var failed));
            Assert.Equal(6, failed);
        }

        // Nic z v6+ nie zostało zastosowane, wersja wskazuje ostatnią zatwierdzoną migrację.
        Assert.Equal(5, ReadVersion(dbPath));
        Assert.Equal(1L, Scalar(dbPath, "SELECT COUNT(*) FROM mod_instances WHERE origin = 'legacy';"));
        Assert.Equal(0L, Scalar(dbPath, "SELECT COUNT(*) FROM pragma_table_info('user_settings') WHERE name = 'glass_reduce_transparency';"));
        Assert.Equal(0L, Scalar(dbPath, "SELECT COUNT(*) FROM pragma_table_info('mods') WHERE name = 'VtScanStatus';"));
        // Brakujące tabele tworzy bootstrap (CREATE IF NOT EXISTS) przed migracjami numerowanymi.
        Assert.Equal(1L, Scalar(dbPath, "SELECT COUNT(*) FROM sqlite_master WHERE name = 'sync_state';"));
        Assert.True(File.Exists(dbPath + ".bak"), "Kopia zapasowa przed przerwaną migracją musi istnieć.");

        // Usunięcie przyczyny: następny start kończy migracje od v6 do najnowszej.
        Exec(dbPath, "DROP TRIGGER block_legacy_delete;");
        await using (var db = new DatabaseService(dbPath))
            await db.InitializeAsync();

        Assert.Equal(DatabaseService.LatestSchemaVersion, ReadVersion(dbPath));
        Assert.Equal(Normalize(ExpectedSchema), Snapshot(dbPath));
        AssertSeedDataPreserved(dbPath, 5);
    }

    [Fact]
    public async Task FailedMigration_RollsBackEarlierChangesOfSameMigration()
    {
        // Migracja z dwoma krokami: pierwszy się udaje, drugi rzuca. Bez transakcji pierwszy
        // krok zostałby w bazie (RAISE(ABORT) w jednej instrukcji tego nie udowadnia).
        var dbPath = Path.Combine(_tempDir.Path, "rollback.db");
        await using var db = new DatabaseService(dbPath);
        await db.InitializeAsync();
        var conn = db.GetConnection();
        db.DiagnosticSink = _ => { };

        Assert.Throws<InvalidOperationException>(() =>
            db.RunMigrationForTests(conn, version: 10, entryVersion: 0, (_, _, cmd) =>
            {
                cmd.CommandText = "INSERT INTO favorite_mods (mod_id) VALUES (777);";
                cmd.ExecuteNonQuery();
                cmd.CommandText = "ALTER TABLE user_settings ADD COLUMN rollback_probe TEXT;";
                cmd.ExecuteNonQuery();
                throw new InvalidOperationException("krok 2");
            }));

        Assert.Equal(0L, Scalar(dbPath, "SELECT COUNT(*) FROM favorite_mods WHERE mod_id = 777;"));
        Assert.Equal(0L, Scalar(dbPath, "SELECT COUNT(*) FROM pragma_table_info('user_settings') WHERE name = 'rollback_probe';"));
        Assert.Equal(DatabaseService.LatestSchemaVersion, ReadVersion(dbPath));
    }

    // ---- budowa bazy w wersji N ----

    // Co dodała każda migracja (tabele i kolumny); v6 zmienia tylko dane.
    private static readonly Dictionary<int, (string[] Tables, (string Table, string Column)[] Columns)> AddedBy = new()
    {
        [2] = (["discord_auth", "sustats_credentials"], [("user_settings", "active_sustats_guild_id")]),
        [3] = ([], [("mods", "LobbyRegionBaseUrl"), ("mods", "SupportsLobbySharing")]),
        [4] = ([], [("user_settings", "mod_packs_enabled"), ("user_settings", "mod_packs_auto_install")]),
        [5] = (["mod_instance_dlls", "mod_instance_configs", "mod_instances"], []),
        [7] = ([], [("user_settings", "glass_reduce_transparency")]),
        [8] = (["sync_state", "compatibility_cache"], []),
        [9] = ([], [("user_settings", "prefer_depot_downloader")]),
        [10] = ([], [("mods", "VtScanStatus"), ("mods", "VtPermalink"), ("mods", "VtLastCheckedAt"),
                     ("mods", "VtStats"), ("mods", "VtAiReviewStatus"), ("mods", "VtAiReviewSummary")]),
        [11] = ([], [("user_settings", "mod_pack_share_creator_name"), ("user_settings", "mod_pack_share_discord_invite")]),
        [12] = ([], [("user_settings", "developer_mode")]),
        [13] = ([], [("user_settings", "support_banner_dismissed_at")]),
        [14] = (["favorite_mods"], []),
        [15] = (["icon_assignments"], [("sync_state", "schema_version")]),
        [16] = ([], [("mods", "IsBeta"), ("mods", "LatestStableVersion"), ("mods", "LatestBetaVersion"), ("mods", "AvailableReleases")]),
        [17] = ([], [("user_settings", "chat_rules_acknowledged_version")]),
        [18] = ([], [("user_settings", "legendary_use_pinned"), ("user_settings", "legendary_release_source"),
                     ("user_settings", "legendary_release_tag"), ("user_settings", "legendary_release_asset"),
                     ("user_settings", "legendary_release_sha256")]),
        [19] = ([], [("user_settings", "chat_read_watermark_unix_ms")]),
        [20] = ([], [("user_settings", "environment_check_prompt_version")]),
        [21] = ([], [("mods", "popularity_30d")]),
        [22] = ([], [("user_settings", "mod_list_sort")]),
        [23] = ([], [("user_settings", "chat_anchored")]),
        [24] = ([], [("mod_instances", "repair_paused_origin")]),
    };

    internal static async Task SeedDatabaseAtVersionAsync(string dbPath, int version)
    {
        await using (var db = new DatabaseService(dbPath))
            await db.InitializeAsync();

        using var conn = Open(dbPath);
        for (var v = DatabaseService.LatestSchemaVersion; v > version; v--)
        {
            if (!AddedBy.TryGetValue(v, out var added))
                continue;
            foreach (var (table, column) in added.Columns)
            {
                if (Scalar(conn, $"SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = '{table}';") > 0)
                    Exec(conn, $"ALTER TABLE {table} DROP COLUMN {column};");
            }
            foreach (var table in added.Tables)
                Exec(conn, $"DROP TABLE IF EXISTS {table};");
        }

        Exec(conn, """
            UPDATE user_settings SET mode = 'steam', theme = 'light', language = 'pl', mods_install_path = '/mods' WHERE id = 1;
            INSERT INTO mods (Id, ModName, PngFileName, ModType, ModVersion) VALUES (42, 'TOU', 'tou.png', 'full', '5.0.0');
            """);
        if (version >= 5)
        {
            Exec(conn, """
                INSERT INTO mod_instances (instance_id, display_name, base_mod_id, base_mod_name, install_path, origin)
                VALUES ('inst-manual', 'Moj zestaw', 42, 'TOU', '/mods/a', 'manual'),
                       ('inst-legacy', 'Stary wpis', 42, 'TOU', '/mods/b', 'legacy');
                """);
        }
        if (version >= 14)
            Exec(conn, "INSERT INTO favorite_mods (mod_id) VALUES (42);");
        Exec(conn, $"PRAGMA user_version = {version};");
        conn.Close();
        SqliteConnection.ClearAllPools();

        File.Delete(dbPath + ".bak");
    }

    private static void AssertSeedDataPreserved(string dbPath, int startVersion)
    {
        using var conn = Open(dbPath);
        Assert.Equal("steam|light|pl|/mods", Text(conn, "SELECT mode || '|' || theme || '|' || language || '|' || mods_install_path FROM user_settings WHERE id = 1;"));
        // Domyślne wartości kolumn dodanych migracjami.
        Assert.Equal("1|0|1|PopularityDesc|0", Text(conn,
            "SELECT mod_packs_enabled || '|' || developer_mode || '|' || legendary_use_pinned || '|' || mod_list_sort || '|' || chat_anchored FROM user_settings WHERE id = 1;"));
        Assert.Equal("TOU|5.0.0|[]|0|0", Text(conn,
            "SELECT ModName || '|' || ModVersion || '|' || AvailableReleases || '|' || popularity_30d || '|' || SupportsLobbySharing FROM mods WHERE Id = 42;"));

        Assert.Equal(startVersion >= 5 ? 1L : 0L, Scalar(conn, "SELECT COUNT(*) FROM mod_instances WHERE instance_id = 'inst-manual';"));
        // v6 kasuje wpisy legacy tylko przy przejściu przez v6.
        Assert.Equal(startVersion == 5 ? 0L : startVersion >= 6 ? 1L : 0L,
            Scalar(conn, "SELECT COUNT(*) FROM mod_instances WHERE instance_id = 'inst-legacy';"));
        Assert.Equal(startVersion >= 14 ? 1L : 0L, Scalar(conn, "SELECT COUNT(*) FROM favorite_mods WHERE mod_id = 42;"));
    }

    // ---- migawka schematu ----

    internal static string Snapshot(string dbPath)
    {
        using var conn = Open(dbPath);
        var sb = new StringBuilder();
        var tables = new List<string>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%' ORDER BY name;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                tables.Add(r.GetString(0));
        }

        foreach (var table in tables)
        {
            sb.Append("table ").Append(table).Append('\n');
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT name, type, \"notnull\", dflt_value, pk FROM pragma_table_info('{table}') ORDER BY name;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                sb.Append("  ").Append(r.GetString(0)).Append(' ').Append(r.GetString(1))
                  .Append(r.GetInt64(2) == 1 ? " NOT NULL" : "")
                  .Append(r.IsDBNull(3) ? "" : " DEFAULT " + r.GetString(3))
                  .Append(r.GetInt64(4) > 0 ? " PK" + r.GetInt64(4) : "")
                  .Append('\n');
            }
            r.Close();

            // Klucze obce (w tym ON DELETE/UPDATE) i CHECK: ich utrata zmienia zachowanie bazy bez zmiany kolumn.
            cmd.CommandText = $"SELECT \"from\", \"table\", \"to\", on_update, on_delete FROM pragma_foreign_key_list('{table}') ORDER BY \"from\", \"table\", \"to\";";
            using (var fk = cmd.ExecuteReader())
                while (fk.Read())
                    sb.Append("  fk ").Append(fk.GetString(0)).Append(" -> ").Append(fk.GetString(1))
                      .Append('(').Append(fk.IsDBNull(2) ? "" : fk.GetString(2)).Append(')')
                      .Append(" ON DELETE ").Append(fk.GetString(4)).Append(" ON UPDATE ").Append(fk.GetString(3)).Append('\n');

            cmd.CommandText = $"SELECT sql FROM sqlite_master WHERE type = 'table' AND name = '{table}';";
            foreach (var check in ExtractChecks((string)cmd.ExecuteScalar()!).OrderBy(c => c, StringComparer.Ordinal))
                sb.Append("  check ").Append(check).Append('\n');
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT name, tbl_name, sql FROM sqlite_master WHERE type = 'index' ORDER BY name;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                sb.Append("index ").Append(r.GetString(0)).Append(" ON ").Append(r.GetString(1));
                if (!r.IsDBNull(2))
                    sb.Append(": ").Append(Regex.Replace(r.GetString(2), @"\s+", " "));
                sb.Append('\n');
            }
        }

        sb.Append("user_version ").Append(Scalar(conn, "PRAGMA user_version;")).Append('\n');
        return sb.ToString();
    }

    /// <summary>Wyrażenia CHECK(...) z CREATE TABLE (z zagnieżdżonymi nawiasami), z ujednoliconymi białymi znakami.</summary>
    private static IEnumerable<string> ExtractChecks(string createSql)
    {
        foreach (Match m in Regex.Matches(createSql, @"CHECK\s*\(", RegexOptions.IgnoreCase))
        {
            var depth = 1;
            var i = m.Index + m.Length;
            var start = i;
            for (; i < createSql.Length && depth > 0; i++)
                depth += createSql[i] == '(' ? 1 : createSql[i] == ')' ? -1 : 0;
            yield return Regex.Replace(createSql[start..(i - 1)], @"\s+", " ").Trim();
        }
    }

    internal static string Normalize(string s) => s.Replace("\r\n", "\n").TrimEnd('\n') + "\n";

    private static SqliteConnection Open(string dbPath)
    {
        var conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = dbPath, Pooling = false }.ToString());
        conn.Open();
        return conn;
    }

    private static int ReadVersion(string dbPath)
    {
        using var conn = Open(dbPath);
        return (int)Scalar(conn, "PRAGMA user_version;");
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

    private static long Scalar(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
    }

    private static string Text(SqliteConnection conn, string sql)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(cmd.ExecuteScalar()) ?? "";
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        _tempDir.Dispose();
    }
}
