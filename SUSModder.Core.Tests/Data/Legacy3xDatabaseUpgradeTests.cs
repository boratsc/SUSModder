using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Data;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Data;

/// <summary>
/// Aktualizacja bazy z wydań 3.x do najnowszego schematu (SM-SET-151). Bazy 3.x nie są w repozytorium,
/// więc fixtury budujemy w teście ze schematu odtworzonego z historii git
/// (<c>git show v3.0.0-alpha1:SUSModder.Core/Data/DatabaseService.cs</c>, schemat v2, oraz
/// <c>v3.1.5-release</c>, schemat v18) i wypełniamy przykładowymi danymi użytkownika.
/// Po migracji dane muszą być widoczne zarówno w SQL, jak i przez produkcyjne repozytoria.
/// </summary>
public sealed class Legacy3xDatabaseUpgradeTests : IDisposable
{
    private readonly TempDirectory _tempDir = new("legacy-3x");

    // ---- v3.0.0-alpha1: user_version 2, bez instancji, ulubionych, synchronizacji ----
    private const string Alpha1Schema = """
        CREATE TABLE mods (
            Id INTEGER PRIMARY KEY, ModName TEXT NOT NULL, PngFileName TEXT NOT NULL, InstallPath TEXT,
            GitHubRepoOrLink TEXT NOT NULL DEFAULT '', EpicGitHubRepoOrLink TEXT,
            ModType TEXT NOT NULL CHECK (ModType IN ('full', 'dll', 'Vanilla')), DllInstallPath TEXT,
            ModVersion TEXT NOT NULL DEFAULT '', AmongVersion TEXT NOT NULL DEFAULT '', LastUpdated TEXT,
            Description TEXT NOT NULL DEFAULT '', HasRoles INTEGER,
            CreatedAt TEXT NOT NULL DEFAULT (datetime('now')), UpdatedAt TEXT NOT NULL DEFAULT (datetime('now')));
        CREATE INDEX idx_mods_type ON mods(ModType);
        CREATE INDEX idx_mods_name ON mods(ModName);
        CREATE TABLE user_settings (
            id INTEGER PRIMARY KEY CHECK (id = 1), mode TEXT NOT NULL DEFAULT '', last_launch_id INTEGER NOT NULL DEFAULT 0,
            theme TEXT NOT NULL DEFAULT 'dark', language TEXT NOT NULL DEFAULT '', telemetry_enabled INTEGER NOT NULL DEFAULT 1,
            mods_install_path TEXT NOT NULL DEFAULT '', license_accepted INTEGER NOT NULL DEFAULT 0,
            first_run_date TEXT NOT NULL DEFAULT '', update_channel TEXT NOT NULL DEFAULT 'release',
            vanilla_install_path TEXT NOT NULL DEFAULT '', av_warning_sig TEXT NOT NULL DEFAULT '',
            last_seen_version TEXT NOT NULL DEFAULT '', minimize_to_tray INTEGER NOT NULL DEFAULT 1,
            show_quick_launch_tray INTEGER NOT NULL DEFAULT 1, tray_first_minimize_shown INTEGER NOT NULL DEFAULT 0,
            settings_version INTEGER NOT NULL DEFAULT 0, active_sustats_guild_id TEXT DEFAULT NULL);
        INSERT OR IGNORE INTO user_settings (id) VALUES (1);
        CREATE TABLE tou_configs (id INTEGER PRIMARY KEY AUTOINCREMENT, hash TEXT NOT NULL, created_at TEXT NOT NULL DEFAULT (datetime('now')));
        CREATE INDEX idx_tou_configs_hash ON tou_configs(hash);
        CREATE TABLE discord_auth (
            id INTEGER PRIMARY KEY CHECK (id = 1), access_token_enc TEXT NOT NULL, refresh_token_enc TEXT NOT NULL,
            token_type TEXT NOT NULL DEFAULT 'Bearer', expires_at TEXT NOT NULL, discord_user_id TEXT, discord_username TEXT,
            created_at TEXT NOT NULL DEFAULT (datetime('now')), updated_at TEXT NOT NULL DEFAULT (datetime('now')));
        CREATE TABLE sustats_credentials (
            guild_id TEXT PRIMARY KEY, server_name TEXT NOT NULL, token_enc TEXT NOT NULL, secret_enc TEXT NOT NULL,
            endpoint TEXT NOT NULL, created_at TEXT NOT NULL DEFAULT (datetime('now')), updated_at TEXT NOT NULL DEFAULT (datetime('now')));
        PRAGMA user_version = 2;
        """;

    private const string Alpha1Data = """
        UPDATE user_settings SET mode = 'epic', last_launch_id = 17, theme = 'light', language = 'pl', telemetry_enabled = 0,
            mods_install_path = 'D:\Among Us - Mody', license_accepted = 1, first_run_date = '2025-09-01',
            update_channel = 'beta', vanilla_install_path = 'D:\Games\AmongUs', av_warning_sig = 'sig-abc',
            last_seen_version = '3.0.0-alpha1', minimize_to_tray = 0, show_quick_launch_tray = 0,
            tray_first_minimize_shown = 1, settings_version = 3, active_sustats_guild_id = 'guild-1' WHERE id = 1;
        INSERT INTO mods (Id, ModName, PngFileName, InstallPath, GitHubRepoOrLink, ModType, ModVersion, AmongVersion, Description, HasRoles)
            VALUES (1, 'Town Of Us', 'tou.png', 'D:\Among Us - Mody\TOU', 'https://github.com/x/tou', 'full', '5.1.0', '2025.3.25', 'roles', 1);
        INSERT INTO mods (Id, ModName, PngFileName, DllInstallPath, ModType, ModVersion)
            VALUES (2, 'Submerged', 'sub.png', 'D:\Among Us - Mody\TOU\BepInEx\plugins\Submerged.dll', 'dll', '2.0.0');
        INSERT INTO mods (Id, ModName, PngFileName, ModType) VALUES (3, 'AmongUs', 'au.png', 'Vanilla');
        INSERT INTO tou_configs (hash) VALUES ('hash-one'), ('hash-two');
        INSERT INTO discord_auth (id, access_token_enc, refresh_token_enc, expires_at, discord_user_id, discord_username)
            VALUES (1, 'enc-access', 'enc-refresh', '2030-01-01T00:00:00Z', '123', 'gracz');
        INSERT INTO sustats_credentials (guild_id, server_name, token_enc, secret_enc, endpoint)
            VALUES ('guild-1', 'Moj serwer', 'tok', 'sec', 'https://sustats.example/api');
        """;

    // ---- v3.1.5-release: user_version 18, mod_pack_history (usunięta z bieżącego schematu) ----
    private const string Release315Schema = """
        CREATE TABLE mods (
            Id INTEGER PRIMARY KEY, ModName TEXT NOT NULL, PngFileName TEXT NOT NULL, InstallPath TEXT,
            GitHubRepoOrLink TEXT NOT NULL DEFAULT '', EpicGitHubRepoOrLink TEXT,
            ModType TEXT NOT NULL CHECK (ModType IN ('full', 'dll', 'Vanilla')), DllInstallPath TEXT,
            ModVersion TEXT NOT NULL DEFAULT '', AmongVersion TEXT NOT NULL DEFAULT '', LastUpdated TEXT,
            Description TEXT NOT NULL DEFAULT '', HasRoles INTEGER, LobbyRegionBaseUrl TEXT,
            SupportsLobbySharing INTEGER NOT NULL DEFAULT 0, IsBeta INTEGER NOT NULL DEFAULT 0,
            LatestStableVersion TEXT, LatestBetaVersion TEXT, AvailableReleases TEXT NOT NULL DEFAULT '[]',
            VtScanStatus TEXT, VtPermalink TEXT, VtLastCheckedAt TEXT, VtStats TEXT, VtAiReviewStatus TEXT, VtAiReviewSummary TEXT,
            CreatedAt TEXT NOT NULL DEFAULT (datetime('now')), UpdatedAt TEXT NOT NULL DEFAULT (datetime('now')));
        CREATE INDEX idx_mods_type ON mods(ModType);
        CREATE INDEX idx_mods_name ON mods(ModName);
        CREATE TABLE user_settings (
            id INTEGER PRIMARY KEY CHECK (id = 1), mode TEXT NOT NULL DEFAULT '', last_launch_id INTEGER NOT NULL DEFAULT 0,
            theme TEXT NOT NULL DEFAULT 'dark', language TEXT NOT NULL DEFAULT '', telemetry_enabled INTEGER NOT NULL DEFAULT 1,
            mods_install_path TEXT NOT NULL DEFAULT '', license_accepted INTEGER NOT NULL DEFAULT 0,
            first_run_date TEXT NOT NULL DEFAULT '', update_channel TEXT NOT NULL DEFAULT 'release',
            vanilla_install_path TEXT NOT NULL DEFAULT '', av_warning_sig TEXT NOT NULL DEFAULT '',
            last_seen_version TEXT NOT NULL DEFAULT '', minimize_to_tray INTEGER NOT NULL DEFAULT 1,
            show_quick_launch_tray INTEGER NOT NULL DEFAULT 1, tray_first_minimize_shown INTEGER NOT NULL DEFAULT 0,
            settings_version INTEGER NOT NULL DEFAULT 0, active_sustats_guild_id TEXT DEFAULT NULL,
            mod_packs_enabled INTEGER NOT NULL DEFAULT 1, mod_packs_auto_install INTEGER NOT NULL DEFAULT 0,
            mod_pack_share_creator_name TEXT NOT NULL DEFAULT '', mod_pack_share_discord_invite TEXT NOT NULL DEFAULT '',
            glass_reduce_transparency INTEGER NOT NULL DEFAULT 0, prefer_depot_downloader INTEGER NOT NULL DEFAULT 0,
            developer_mode INTEGER NOT NULL DEFAULT 0, support_banner_dismissed_at TEXT NOT NULL DEFAULT '',
            chat_rules_acknowledged_version INTEGER NOT NULL DEFAULT 0, legendary_use_pinned INTEGER NOT NULL DEFAULT 1,
            legendary_release_source TEXT NOT NULL DEFAULT '', legendary_release_tag TEXT NOT NULL DEFAULT '',
            legendary_release_asset TEXT NOT NULL DEFAULT '', legendary_release_sha256 TEXT NOT NULL DEFAULT '');
        INSERT OR IGNORE INTO user_settings (id) VALUES (1);
        CREATE TABLE mod_pack_history (
            id INTEGER PRIMARY KEY AUTOINCREMENT, pack_id TEXT NOT NULL, name TEXT NOT NULL, creator_name TEXT,
            installed_at TEXT NOT NULL DEFAULT (datetime('now')), mods_installed TEXT NOT NULL DEFAULT '[]');
        CREATE INDEX idx_mod_pack_history_pack ON mod_pack_history(pack_id);
        CREATE TABLE tou_configs (id INTEGER PRIMARY KEY AUTOINCREMENT, hash TEXT NOT NULL, created_at TEXT NOT NULL DEFAULT (datetime('now')));
        CREATE INDEX idx_tou_configs_hash ON tou_configs(hash);
        CREATE TABLE discord_auth (
            id INTEGER PRIMARY KEY CHECK (id = 1), access_token_enc TEXT NOT NULL, refresh_token_enc TEXT NOT NULL,
            token_type TEXT NOT NULL DEFAULT 'Bearer', expires_at TEXT NOT NULL, discord_user_id TEXT, discord_username TEXT,
            created_at TEXT NOT NULL DEFAULT (datetime('now')), updated_at TEXT NOT NULL DEFAULT (datetime('now')));
        CREATE TABLE sustats_credentials (
            guild_id TEXT PRIMARY KEY, server_name TEXT NOT NULL, token_enc TEXT NOT NULL, secret_enc TEXT NOT NULL,
            endpoint TEXT NOT NULL, created_at TEXT NOT NULL DEFAULT (datetime('now')), updated_at TEXT NOT NULL DEFAULT (datetime('now')));
        CREATE TABLE mod_instances (
            instance_id TEXT PRIMARY KEY, display_name TEXT NOT NULL, base_mod_id INTEGER NOT NULL, base_mod_name TEXT NOT NULL,
            full_mod_version TEXT NOT NULL DEFAULT '', among_version TEXT NOT NULL DEFAULT '', platform TEXT NOT NULL DEFAULT '',
            install_path TEXT NOT NULL, origin TEXT NOT NULL DEFAULT 'manual', source_pack_code TEXT, pinned_version TEXT,
            auto_update_enabled INTEGER NOT NULL DEFAULT 0, notes TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL DEFAULT (datetime('now')), updated_at TEXT NOT NULL DEFAULT (datetime('now')), last_launched_at TEXT);
        CREATE TABLE mod_instance_dlls (
            id INTEGER PRIMARY KEY AUTOINCREMENT, instance_id TEXT NOT NULL, dll_mod_id INTEGER, dll_name TEXT NOT NULL,
            dll_version TEXT NOT NULL DEFAULT '', source TEXT NOT NULL DEFAULT 'catalog', sha256 TEXT,
            vt_status TEXT NOT NULL DEFAULT 'unknown', installed_path TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL DEFAULT (datetime('now')),
            FOREIGN KEY(instance_id) REFERENCES mod_instances(instance_id) ON DELETE CASCADE);
        CREATE TABLE mod_instance_configs (
            id INTEGER PRIMARY KEY AUTOINCREMENT, instance_id TEXT NOT NULL, config_type TEXT NOT NULL,
            config_name TEXT NOT NULL DEFAULT '', config_json TEXT NOT NULL,
            created_at TEXT NOT NULL DEFAULT (datetime('now')), updated_at TEXT NOT NULL DEFAULT (datetime('now')),
            FOREIGN KEY(instance_id) REFERENCES mod_instances(instance_id) ON DELETE CASCADE);
        CREATE INDEX idx_mod_instances_base_mod_id ON mod_instances(base_mod_id);
        CREATE INDEX idx_mod_instances_install_path ON mod_instances(install_path);
        CREATE INDEX idx_mod_instance_dlls_instance ON mod_instance_dlls(instance_id);
        CREATE INDEX idx_mod_instance_configs_instance ON mod_instance_configs(instance_id);
        CREATE TABLE sync_state (
            key TEXT PRIMARY KEY, etag TEXT NULL, last_modified TEXT NULL, last_success_utc TEXT NULL, last_attempt_utc TEXT NULL,
            last_error_code TEXT NULL, failure_count INTEGER NOT NULL DEFAULT 0, next_allowed_attempt_utc TEXT NULL,
            schema_version INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE compatibility_cache (
            full_mod_id INTEGER NOT NULL, full_mod_version TEXT NOT NULL, dll_mod_id INTEGER NOT NULL, dll_mod_version TEXT NOT NULL,
            status TEXT NOT NULL CHECK(status IN ('F','W','NT','NW')), is_exact_version INTEGER NOT NULL DEFAULT 1,
            warning TEXT NULL, source_updated_at TEXT NULL, fetched_at_utc TEXT NOT NULL,
            PRIMARY KEY (full_mod_id, full_mod_version, dll_mod_id, dll_mod_version));
        CREATE INDEX idx_compat_cache_full ON compatibility_cache(full_mod_id, full_mod_version);
        CREATE INDEX idx_compat_cache_dll ON compatibility_cache(dll_mod_id, dll_mod_version);
        CREATE TABLE favorite_mods (mod_id INTEGER PRIMARY KEY NOT NULL, created_at TEXT NOT NULL DEFAULT (datetime('now')));
        CREATE TABLE icon_assignments (
            assignment_key TEXT PRIMARY KEY NOT NULL, is_removed INTEGER NOT NULL DEFAULT 0, asset_id TEXT NOT NULL DEFAULT '',
            url TEXT NOT NULL DEFAULT '', sha256 TEXT NOT NULL DEFAULT '', content_type TEXT NOT NULL DEFAULT '',
            size_bytes INTEGER NOT NULL DEFAULT 0, schema_version INTEGER NOT NULL DEFAULT 0,
            updated_at TEXT NOT NULL DEFAULT (datetime('now')));
        PRAGMA user_version = 18;
        """;

    private const string Release315Data = """
        UPDATE user_settings SET mode = 'steam', last_launch_id = 240, theme = 'dark', language = 'en', telemetry_enabled = 1,
            mods_install_path = 'E:\Mody', license_accepted = 1, first_run_date = '2025-08-12', update_channel = 'release',
            vanilla_install_path = 'E:\Vanilla', av_warning_sig = 'sig-xyz', last_seen_version = '3.1.5',
            minimize_to_tray = 1, show_quick_launch_tray = 0, tray_first_minimize_shown = 1, settings_version = 5,
            active_sustats_guild_id = 'guild-9', mod_packs_enabled = 1, mod_packs_auto_install = 1,
            mod_pack_share_creator_name = 'Autor', mod_pack_share_discord_invite = 'https://discord.gg/abc',
            glass_reduce_transparency = 1, prefer_depot_downloader = 1, developer_mode = 1,
            support_banner_dismissed_at = '2026-01-02', chat_rules_acknowledged_version = 2, legendary_use_pinned = 0,
            legendary_release_source = 'github', legendary_release_tag = 'v0.20.35', legendary_release_asset = 'legendary.exe',
            legendary_release_sha256 = 'deadbeef' WHERE id = 1;
        INSERT INTO mods (Id, ModName, PngFileName, InstallPath, GitHubRepoOrLink, ModType, ModVersion, AmongVersion, HasRoles,
                          LobbyRegionBaseUrl, SupportsLobbySharing, IsBeta, LatestStableVersion, LatestBetaVersion, AvailableReleases,
                          VtScanStatus, VtPermalink, VtStats)
            VALUES (1, 'Town Of Us', 'tou.png', 'E:\Mody\TOU', 'https://github.com/x/tou', 'full', '6.0.0', '2025.9.9', 1,
                    'https://lobby.example', 1, 0, '6.0.0', '6.1.0-beta', '[{"v":"6.0.0"}]', 'clean', 'https://vt/x', '{"m":0}');
        INSERT INTO mods (Id, ModName, PngFileName, DllInstallPath, ModType, ModVersion, IsBeta)
            VALUES (2, 'Submerged', 'sub.png', 'E:\Mody\TOU\BepInEx\plugins\Submerged.dll', 'dll', '2.0.0', 1);
        INSERT INTO mods (Id, ModName, PngFileName, ModType) VALUES (3, 'AmongUs', 'au.png', 'Vanilla');
        INSERT INTO tou_configs (hash) VALUES ('hash-one');
        INSERT INTO discord_auth (id, access_token_enc, refresh_token_enc, expires_at, discord_user_id, discord_username)
            VALUES (1, 'enc-access', 'enc-refresh', '2030-01-01T00:00:00Z', '123', 'gracz');
        INSERT INTO sustats_credentials (guild_id, server_name, token_enc, secret_enc, endpoint)
            VALUES ('guild-9', 'Serwer', 'tok', 'sec', 'https://sustats.example/api');
        INSERT INTO mod_pack_history (pack_id, name, creator_name, mods_installed) VALUES ('PACK-1', 'Moja paczka', 'Autor', '[1,2]');
        INSERT INTO mod_instances (instance_id, display_name, base_mod_id, base_mod_name, full_mod_version, among_version, platform,
                                   install_path, origin, source_pack_code, pinned_version, auto_update_enabled, notes)
            VALUES ('inst-pack', 'Paczka z kodu', 1, 'TOU', '6.0.0', '2025.9.9', 'steam', 'E:\Mody\Paczka', 'pack', 'ABC123', '6.0.0', 1, 'notatka'),
                   ('inst-manual', 'Reczny', 1, 'TOU', '6.0.0', '2025.9.9', 'epic', 'E:\Mody\Reczny', 'manual', NULL, NULL, 0, '');
        INSERT INTO mod_instance_dlls (instance_id, dll_mod_id, dll_name, dll_version, source, sha256, vt_status, installed_path)
            VALUES ('inst-pack', 2, 'Submerged.dll', '2.0.0', 'catalog', 'aa11', 'clean', 'E:\Mody\Paczka\BepInEx\plugins\Submerged.dll');
        INSERT INTO mod_instance_configs (instance_id, config_type, config_name, config_json)
            VALUES ('inst-pack', 'tou', 'default', '{"roles":3}');
        INSERT INTO favorite_mods (mod_id) VALUES (1), (2);
        INSERT INTO icon_assignments (assignment_key, asset_id, url, sha256, content_type, size_bytes, schema_version)
            VALUES ('mod:1', 'asset-1', 'https://cdn/x.png', 'cc33', 'image/png', 1234, 1);
        INSERT INTO sync_state (key, etag, failure_count, schema_version) VALUES ('catalog', 'W/"abc"', 2, 1);
        INSERT INTO compatibility_cache (full_mod_id, full_mod_version, dll_mod_id, dll_mod_version, status, warning, fetched_at_utc)
            VALUES (1, '6.0.0', 2, '2.0.0', 'W', 'uwaga', '2026-01-01T00:00:00Z');
        """;

    private string BuildFixture(string name, string schema, string data)
    {
        var dbPath = Path.Combine(_tempDir.Path, name + ".db");
        using (var conn = Open(dbPath))
        {
            Exec(conn, schema);
            Exec(conn, data);
        }
        SqliteConnection.ClearAllPools();
        return dbPath;
    }

    // ---------------------------------------------------------------- v3.0.0-alpha1 (v2)

    [Fact]
    public async Task Alpha1Database_IsUpgradedToLatestSchema_WithBackup_AndUserDataIntact()
    {
        var dbPath = BuildFixture("alpha1", Alpha1Schema, Alpha1Data);

        await using (var db = new DatabaseService(dbPath))
            await db.InitializeAsync();

        Assert.Equal(DatabaseService.LatestSchemaVersion, ReadVersion(dbPath));
        Assert.True(File.Exists(dbPath + ".bak"));
        // Po migracji schemat jest dokładnie bieżący (bez żadnej tabeli z alpha1, której nie ma w nowym schemacie).
        Assert.Equal(MigrationCharacterizationTests.Normalize(MigrationCharacterizationTests.ExpectedSchema),
            MigrationCharacterizationTests.Snapshot(dbPath));

        using var conn = Open(dbPath);
        Assert.Equal("epic|17|light|pl|0|D:\\Among Us - Mody|1|2025-09-01|beta|D:\\Games\\AmongUs|sig-abc|3.0.0-alpha1|0|0|1|3|guild-1",
            Text(conn, """
                SELECT mode || '|' || last_launch_id || '|' || theme || '|' || language || '|' || telemetry_enabled || '|' ||
                       mods_install_path || '|' || license_accepted || '|' || first_run_date || '|' || update_channel || '|' ||
                       vanilla_install_path || '|' || av_warning_sig || '|' || last_seen_version || '|' || minimize_to_tray || '|' ||
                       show_quick_launch_tray || '|' || tray_first_minimize_shown || '|' || settings_version || '|' ||
                       active_sustats_guild_id FROM user_settings WHERE id = 1;
                """));
        Assert.Equal(3L, Scalar(conn, "SELECT COUNT(*) FROM mods;"));
        Assert.Equal("Town Of Us|D:\\Among Us - Mody\\TOU|5.1.0|2025.3.25|1",
            Text(conn, "SELECT ModName || '|' || InstallPath || '|' || ModVersion || '|' || AmongVersion || '|' || HasRoles FROM mods WHERE Id = 1;"));
        Assert.Equal("D:\\Among Us - Mody\\TOU\\BepInEx\\plugins\\Submerged.dll",
            Text(conn, "SELECT DllInstallPath FROM mods WHERE Id = 2;"));
        Assert.Equal("hash-one,hash-two", Text(conn, "SELECT group_concat(hash) FROM (SELECT hash FROM tou_configs ORDER BY id);"));
        Assert.Equal("enc-access|enc-refresh|gracz", Text(conn, "SELECT access_token_enc || '|' || refresh_token_enc || '|' || discord_username FROM discord_auth;"));
        Assert.Equal("Moj serwer|tok|sec", Text(conn, "SELECT server_name || '|' || token_enc || '|' || secret_enc FROM sustats_credentials WHERE guild_id = 'guild-1';"));
        // Kolumny dodane później mają wartości domyślne na istniejących wierszach.
        Assert.Equal("0|[]|0", Text(conn, "SELECT popularity_30d || '|' || AvailableReleases || '|' || IsBeta FROM mods WHERE Id = 1;"));
        Assert.Equal("1|0|PopularityDesc|0|1", Text(conn,
            "SELECT mod_packs_enabled || '|' || developer_mode || '|' || mod_list_sort || '|' || chat_anchored || '|' || legendary_use_pinned FROM user_settings WHERE id = 1;"));
    }

    // ---------------------------------------------------------------- v3.1.5-release (v18)

    [Fact]
    public async Task Release315Database_IsUpgradedToLatestSchema_AndKeepsOrphanedLegacyTable()
    {
        var dbPath = BuildFixture("r315", Release315Schema, Release315Data);

        await using (var db = new DatabaseService(dbPath))
            await db.InitializeAsync();

        Assert.Equal(DatabaseService.LatestSchemaVersion, ReadVersion(dbPath));
        Assert.True(File.Exists(dbPath + ".bak"), "Aktualizacja z 3.x musi zostawić kopię sprzed migracji.");

        // Schemat = bieżący + tabela mod_pack_history, której 4.x już nie tworzy, ale nie kasuje (dane użytkownika).
        var snapshot = MigrationCharacterizationTests.Snapshot(dbPath);
        Assert.Contains("table mod_pack_history", snapshot);
        var withoutLegacy = Regex.Replace(snapshot, @"table mod_pack_history\n(?:  .*\n)+", "");
        withoutLegacy = Regex.Replace(withoutLegacy, @"index idx_mod_pack_history_pack .*\n", "");
        Assert.Equal(MigrationCharacterizationTests.Normalize(MigrationCharacterizationTests.ExpectedSchema), withoutLegacy);

        using var conn = Open(dbPath);
        Assert.Equal("PACK-1|Moja paczka|Autor|[1,2]",
            Text(conn, "SELECT pack_id || '|' || name || '|' || creator_name || '|' || mods_installed FROM mod_pack_history;"));
    }

    [Fact]
    public async Task Release315Database_AfterUpgrade_UserSettingsAreReadableByRepository()
    {
        var dbPath = BuildFixture("r315-settings", Release315Schema, Release315Data);
        await using var db = new DatabaseService(dbPath);
        await db.InitializeAsync();

        var settings = new UserSettingsRepository(db).LoadSettings();

        Assert.Equal("steam", settings.Mode);
        Assert.Equal(240, settings.LastLaunchId);
        Assert.Equal("dark", settings.Theme);
        Assert.Equal("en", settings.Language);
        Assert.True(settings.TelemetryEnabled);
        Assert.Equal(@"E:\Mody", settings.ModsInstallPath);
        Assert.True(settings.LicenseAccepted);
        Assert.Equal("2025-08-12", settings.FirstRunDate);
        Assert.Equal("release", settings.UpdateChannel);
        Assert.Equal(@"E:\Vanilla", settings.VanillaInstallPath);
        Assert.Equal("sig-xyz", settings.AntivirusWarningAcknowledgedSignature);
        Assert.Equal("3.1.5", settings.LastSeenVersion);
        Assert.True(settings.MinimizeToTray);
        Assert.False(settings.ShowQuickLaunchInTray);
        Assert.True(settings.TrayFirstMinimizeShown);
        Assert.Equal(5, settings.SettingsVersion);
        Assert.Equal("guild-9", settings.ActiveSustatsGuildId);
        Assert.True(settings.ModPacksEnabled);
        Assert.True(settings.ModPacksAutoInstall);
        Assert.Equal("Autor", settings.ModPackShareCreatorName);
        Assert.Equal("https://discord.gg/abc", settings.ModPackShareDiscordInvite);
        Assert.True(settings.GlassReduceTransparency);
        Assert.True(settings.PreferDepotDownloader);
        Assert.True(settings.DeveloperMode);
        Assert.Equal("2026-01-02", settings.SupportBannerDismissedAt);
        Assert.Equal(2, settings.ChatRulesAcknowledgedVersion);
        Assert.False(settings.LegendaryUsePinned);
        Assert.Equal("github", settings.LegendaryReleaseSource);
        Assert.Equal("v0.20.35", settings.LegendaryReleaseTag);
        Assert.Equal("legendary.exe", settings.LegendaryReleaseAsset);
        Assert.Equal("deadbeef", settings.LegendaryReleaseSha256);
        // Ustawienia dodane po 3.1.5 dostają wartości domyślne.
        Assert.Equal(0, settings.EnvironmentCheckPromptVersion);
        Assert.Equal(0L, settings.ChatReadWatermarkUnixMs);
        Assert.Equal("PopularityDesc", settings.ModListSort);
        Assert.False(settings.ChatAnchored);
    }

    [Fact]
    public async Task Release315Database_AfterUpgrade_ModsInstancesAndFavoritesAreVisibleThroughRepositories()
    {
        var dbPath = BuildFixture("r315-repos", Release315Schema, Release315Data);
        await using var db = new DatabaseService(dbPath);
        await db.InitializeAsync();

        var mods = new ModRepository(db, new Mock<ISUSModderApiClient>().Object).GetAllMods();
        var tou = Assert.Single(mods, m => m.Id == 1);
        Assert.Equal("Town Of Us", tou.ModName);
        Assert.Equal(@"E:\Mody\TOU", tou.InstallPath);
        Assert.Equal("6.0.0", tou.ModVersion);
        Assert.Equal("full", tou.ModType);
        Assert.Equal(0, tou.Popularity30d);
        Assert.Equal(3, mods.Count);
        Assert.Equal(@"E:\Mody\TOU\BepInEx\plugins\Submerged.dll", mods.Single(m => m.Id == 2).DllInstallPath);

        var instances = new ModInstanceRepository(db);
        var pack = Assert.IsType<SUSModder.Core.Models.ModInstance>(instances.GetInstance("inst-pack"));
        Assert.Equal("Paczka z kodu", pack.DisplayName);
        Assert.Equal(@"E:\Mody\Paczka", pack.InstallPath);
        Assert.Equal("pack", pack.Origin);
        Assert.Equal("ABC123", pack.SourcePackCode);
        Assert.Equal("6.0.0", pack.PinnedVersion);
        Assert.True(pack.AutoUpdateEnabled);
        Assert.Equal("notatka", pack.Notes);
        Assert.Null(pack.RepairPausedOrigin);
        Assert.Equal(2, instances.GetAllInstances().Count);
        var dll = Assert.Single(instances.GetDlls("inst-pack"));
        Assert.Equal("Submerged.dll", dll.DllName);
        Assert.Equal("aa11", dll.Sha256);
        var config = Assert.Single(instances.GetConfigs("inst-pack"));
        Assert.Equal("{\"roles\":3}", config.ConfigJson);

        Assert.Equal([1, 2], new FavoriteModsRepository(db).GetFavoriteModIds().OrderBy(i => i));
    }

    [Fact]
    public async Task Release315Database_AfterUpgrade_ForeignKeyCascadeStillWorks()
    {
        var dbPath = BuildFixture("r315-fk", Release315Schema, Release315Data);
        await using var db = new DatabaseService(dbPath);
        await db.InitializeAsync();

        Exec(db.GetConnection(), "DELETE FROM mod_instances WHERE instance_id = 'inst-pack';");

        using var conn = Open(dbPath);
        Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM mod_instance_dlls;"));
        Assert.Equal(0L, Scalar(conn, "SELECT COUNT(*) FROM mod_instance_configs;"));
        Assert.Equal(1L, Scalar(conn, "SELECT COUNT(*) FROM mod_instances WHERE instance_id = 'inst-manual';"));
    }

    [Fact]
    public async Task Release315Database_BackupHoldsStateBeforeMigration()
    {
        var dbPath = BuildFixture("r315-bak", Release315Schema, Release315Data);

        await using (var db = new DatabaseService(dbPath))
            await db.InitializeAsync();

        var backupPath = dbPath + ".bak";
        using var backup = Open(backupPath);
        Assert.Equal(1L, Scalar(backup, "SELECT COUNT(*) FROM mods WHERE Id = 1;"));
        Assert.Equal("E:\\Mody", Text(backup, "SELECT mods_install_path FROM user_settings WHERE id = 1;"));
        // Kopia powstaje przed każdą migracją, ale kopiowany jest sam plik .db (bez -wal), więc w praktyce
        // zawiera stan sprzed całej serii migracji (v18), nie sprzed ostatniej. Test dopuszcza oba warianty,
        // wymaga tylko prawidłowej bazy z danymi użytkownika sprzed aktualizacji.
        var backupVersion = Scalar(backup, "PRAGMA user_version;");
        Assert.InRange(backupVersion, 18, DatabaseService.LatestSchemaVersion - 1);
    }

    // ---------------------------------------------------------------- SM-SET-156..159 (kopia, integralność, PRAGMA)

    [Fact]
    public async Task SecondMigrationRun_OverwritesBackupWithStateJustBeforeIt()
    {
        var dbPath = BuildFixture("bak-overwrite", Release315Schema, Release315Data);
        await using (var db = new DatabaseService(dbPath))
            await db.InitializeAsync();
        // Zamknięcie połączenia z puli scala WAL z plikiem bazy (tak wygląda czysty zamknięty start aplikacji).
        SqliteConnection.ClearAllPools();
        Exec(dbPath, "INSERT INTO favorite_mods (mod_id) VALUES (999); PRAGMA user_version = 23;");
        SqliteConnection.ClearAllPools();

        await using (var db = new DatabaseService(dbPath))
            await db.InitializeAsync();

        using var backup = Open(dbPath + ".bak");
        Assert.Equal(1L, Scalar(backup, "SELECT COUNT(*) FROM favorite_mods WHERE mod_id = 999;"));
        Assert.Equal(23L, Scalar(backup, "PRAGMA user_version;"));
    }

    [Fact]
    public async Task Backup_IsCopyOfDatabaseFileOnly_ChangesStillSittingInWalAreNotInIt()
    {
        // BUG?: BackupDatabase robi File.Copy samego pliku .db, bez -wal i bez checkpointu. Po awarii/zabiciu
        // procesu zatwierdzone zmiany mogą być tylko w -wal, więc .bak jest starszym stanem niż baza użytkownika
        // (tu: bez ostatniego wpisu i z poprzednim numerem wersji). Test opisuje obecne zachowanie.
        var dbPath = BuildFixture("bak-wal", Release315Schema, Release315Data);
        await using var previousProcess = new DatabaseService(dbPath);
        await previousProcess.InitializeAsync();
        SqliteConnection.ClearAllPools();
        // Połączenie "poprzedniego procesu" nie jest zamykane: zmiany zostają w -wal.
        var live = new DatabaseService(dbPath);
        var liveConn = live.GetConnection();
        Exec(liveConn, "INSERT INTO favorite_mods (mod_id) VALUES (999); PRAGMA user_version = 23;");
        Assert.True(File.Exists(dbPath + "-wal"));

        await using (var next = new DatabaseService(dbPath))
            await next.InitializeAsync();

        using var backup = Open(dbPath + ".bak");
        Assert.Equal(0L, Scalar(backup, "SELECT COUNT(*) FROM favorite_mods WHERE mod_id = 999;"));
        Assert.Equal(24L, Scalar(backup, "PRAGMA user_version;"));
        live.Dispose();
    }

    [Fact]
    public async Task Initialize_OpensConnectionInWalModeWithForeignKeysAndFiveSecondBusyTimeout()
    {
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, "pragmas.db"));
        await db.InitializeAsync();
        var conn = db.GetConnection();

        Assert.Equal("wal", Text(conn, "PRAGMA journal_mode;"));
        Assert.Equal(1L, Scalar(conn, "PRAGMA foreign_keys;"));
        Assert.Equal(5000L, Scalar(conn, "PRAGMA busy_timeout;"));
    }

    [Fact]
    public async Task Initialize_FileThatIsNotASqliteDatabase_FailsWithoutOverwritingIt()
    {
        var dbPath = Path.Combine(_tempDir.Path, "garbage.db");
        var garbage = "to na pewno nie jest baza SQLite, ale ma ponad sto bajtow zeby nie wygladac na pusty plik. "u8.ToArray();
        await File.WriteAllBytesAsync(dbPath, garbage, TestContext.Current.CancellationToken);

        await using (var db = new DatabaseService(dbPath))
            await Assert.ThrowsAnyAsync<SqliteException>(() => db.InitializeAsync());

        SqliteConnection.ClearAllPools();
        Assert.Equal(garbage, await File.ReadAllBytesAsync(dbPath, TestContext.Current.CancellationToken));
    }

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
