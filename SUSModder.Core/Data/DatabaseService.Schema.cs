using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;

namespace SUSModder.Core.Data
{
    public partial class DatabaseService
    {
        /// <summary>
        /// Tworzy wszystkie tabele w nowej bazie.
        /// </summary>
        private void CreateAllTables(SqliteConnection conn)
        {
            using var cmd = conn.CreateCommand();

            // Tabela mods
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS mods (
                    Id              INTEGER PRIMARY KEY,
                    ModName         TEXT    NOT NULL,
                    PngFileName     TEXT    NOT NULL,
                    InstallPath     TEXT,
                    GitHubRepoOrLink TEXT   NOT NULL DEFAULT '',
                    EpicGitHubRepoOrLink TEXT,
                    ModType         TEXT    NOT NULL CHECK (ModType IN ('full', 'dll', 'Vanilla')),
                    DllInstallPath  TEXT,
                    ModVersion      TEXT    NOT NULL DEFAULT '',
                    AmongVersion    TEXT    NOT NULL DEFAULT '',
                    LastUpdated     TEXT,
                    Description     TEXT    NOT NULL DEFAULT '',
                    HasRoles        INTEGER,
                    LobbyRegionBaseUrl TEXT,
                    SupportsLobbySharing INTEGER NOT NULL DEFAULT 0,
                    IsBeta          INTEGER NOT NULL DEFAULT 0,
                    LatestStableVersion TEXT,
                    LatestBetaVersion TEXT,
                    AvailableReleases TEXT NOT NULL DEFAULT '[]',
                    popularity_30d INTEGER NOT NULL DEFAULT 0,
                    VtScanStatus    TEXT,
                    VtPermalink     TEXT,
                    VtLastCheckedAt TEXT,
                    VtStats         TEXT,
                    VtAiReviewStatus TEXT,
                    VtAiReviewSummary TEXT,
                    CreatedAt       TEXT    NOT NULL DEFAULT (datetime('now')),
                    UpdatedAt       TEXT    NOT NULL DEFAULT (datetime('now'))
                );";
            cmd.ExecuteNonQuery();

            // Indeksy dla mods
            cmd.CommandText = "CREATE INDEX IF NOT EXISTS idx_mods_type ON mods(ModType);";
            cmd.ExecuteNonQuery();

            cmd.CommandText = "CREATE INDEX IF NOT EXISTS idx_mods_name ON mods(ModName);";
            cmd.ExecuteNonQuery();

            // Tabela user_settings (singleton, 16 kolumn + active_sustats_guild_id)
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS user_settings (
                    id                  INTEGER PRIMARY KEY CHECK (id = 1),
                    mode                TEXT    NOT NULL DEFAULT '',
                    last_launch_id      INTEGER NOT NULL DEFAULT 0,
                    theme               TEXT    NOT NULL DEFAULT 'dark',
                    language            TEXT    NOT NULL DEFAULT '',
                    telemetry_enabled   INTEGER NOT NULL DEFAULT 1,
                    mods_install_path   TEXT    NOT NULL DEFAULT '',
                    license_accepted    INTEGER NOT NULL DEFAULT 0,
                    first_run_date      TEXT    NOT NULL DEFAULT '',
                    update_channel      TEXT    NOT NULL DEFAULT 'release',
                    vanilla_install_path TEXT   NOT NULL DEFAULT '',
                    av_warning_sig      TEXT    NOT NULL DEFAULT '',
                    last_seen_version   TEXT    NOT NULL DEFAULT '',
                    minimize_to_tray    INTEGER NOT NULL DEFAULT 1,
                    show_quick_launch_tray INTEGER NOT NULL DEFAULT 1,
                    tray_first_minimize_shown INTEGER NOT NULL DEFAULT 0,
                    settings_version    INTEGER NOT NULL DEFAULT 0,
                    active_sustats_guild_id TEXT DEFAULT NULL,
                    mod_packs_enabled     INTEGER NOT NULL DEFAULT 1,
                    mod_packs_auto_install INTEGER NOT NULL DEFAULT 0,
                    mod_pack_share_creator_name TEXT NOT NULL DEFAULT '',
                    mod_pack_share_discord_invite TEXT NOT NULL DEFAULT '',
                    glass_reduce_transparency INTEGER NOT NULL DEFAULT 0,
                    prefer_depot_downloader INTEGER NOT NULL DEFAULT 0,
                    developer_mode      INTEGER NOT NULL DEFAULT 0,
                    support_banner_dismissed_at TEXT NOT NULL DEFAULT '',
                    chat_rules_acknowledged_version INTEGER NOT NULL DEFAULT 0,
                    environment_check_prompt_version INTEGER NOT NULL DEFAULT 0,
                    chat_read_watermark_unix_ms INTEGER NOT NULL DEFAULT 0,
                    legendary_use_pinned INTEGER NOT NULL DEFAULT 1,
                    legendary_release_source TEXT NOT NULL DEFAULT '',
                    legendary_release_tag TEXT NOT NULL DEFAULT '',
                    legendary_release_asset TEXT NOT NULL DEFAULT '',
                    legendary_release_sha256 TEXT NOT NULL DEFAULT '',
                    mod_list_sort TEXT NOT NULL DEFAULT 'PopularityDesc',
                    chat_anchored INTEGER NOT NULL DEFAULT 0
                );";
            cmd.ExecuteNonQuery();

            // Wstaw domyślny wiersz singleton
            cmd.CommandText = @"
                INSERT OR IGNORE INTO user_settings (id) VALUES (1);";
            cmd.ExecuteNonQuery();

            // Tabela tou_configs
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS tou_configs (
                    id              INTEGER PRIMARY KEY AUTOINCREMENT,
                    hash            TEXT    NOT NULL,
                    created_at      TEXT    NOT NULL DEFAULT (datetime('now'))
                );";
            cmd.ExecuteNonQuery();

            cmd.CommandText = "CREATE INDEX IF NOT EXISTS idx_tou_configs_hash ON tou_configs(hash);";
            cmd.ExecuteNonQuery();

            // Tabela discord_auth (singleton, przechowuje zaszyfrowane tokeny Discord OAuth2)
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS discord_auth (
                    id                  INTEGER PRIMARY KEY CHECK (id = 1),
                    access_token_enc    TEXT NOT NULL,
                    refresh_token_enc   TEXT NOT NULL,
                    token_type          TEXT NOT NULL DEFAULT 'Bearer',
                    expires_at          TEXT NOT NULL,
                    discord_user_id     TEXT,
                    discord_username    TEXT,
                    created_at          TEXT NOT NULL DEFAULT (datetime('now')),
                    updated_at          TEXT NOT NULL DEFAULT (datetime('now'))
                );";
            cmd.ExecuteNonQuery();

            // Tabela sustats_credentials (przechowuje token+secret SUSTATS dla serwerów Discord)
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS sustats_credentials (
                    guild_id            TEXT PRIMARY KEY,
                    server_name         TEXT NOT NULL,
                    token_enc           TEXT NOT NULL,
                    secret_enc          TEXT NOT NULL,
                    endpoint            TEXT NOT NULL,
                    created_at          TEXT NOT NULL DEFAULT (datetime('now')),
                    updated_at          TEXT NOT NULL DEFAULT (datetime('now'))
                );";
            cmd.ExecuteNonQuery();

            CreateModInstanceTables(conn);
            CreateSyncTables(conn);
            CreateFavoriteModsTable(conn);
            CreateIconAssignmentsTable(conn);

            System.Diagnostics.Debug.WriteLine("[DatabaseService] Wszystkie tabele utworzone (v15 – icon_assignments).");
        }

        /// <summary>
        /// Aplikuje migracje schematu na podstawie PRAGMA user_version.
        /// </summary>
        private void ApplyMigrations(SqliteConnection conn)
        {
            var currentVersion = GetUserVersion(conn);
            System.Diagnostics.Debug.WriteLine($"[DatabaseService] Aktualna wersja schematu: {currentVersion}");
            // Start tylko przy realnej pracy: bieżąca baza (current >= Latest) nie emituje statusu.
            if (currentVersion < LatestSchemaVersion)
                WriteMigrationDiagnosticsStart();

            // Defensive bootstrap for partial/corrupt legacy databases used by older builds or tests.
            // Versioned migrations below assume core tables exist; CREATE IF NOT EXISTS preserves data.
            try
            {
                CreateAllTables(conn);

                if (currentVersion < 1)
                {
                    // Pierwsza migracja: utwórz tabele jeśli nie istnieją
                    // CreateAllTables tworzy wszystkie tabele do LatestSchemaVersion
                    BackupDatabase();
                    CreateAllTables(conn);
                    SetUserVersion(conn, LatestSchemaVersion);
                }
            }
            catch (Exception ex)
            {
                // Bootstrap schematu działa dla dowolnej wersji wejściowej i nie jest migracją v1 –
                // oznaczamy go bez numeru, by nie mylić go z RunMigration.
                MigrationFailureInfo.MarkBootstrap(ex);
                WriteBootstrapStatus();
                throw;
            }

            foreach (var migration in Migrations)
            {
                var description = migration.Description;
                RunMigration(conn, migration.Version, currentVersion, logFailure: description != null,
                    body: (conn, tx, cmd) =>
                    {
                        if (description != null)
                            System.Diagnostics.Debug.WriteLine($"[DatabaseService] Migracja do v{migration.Version} - {description}...");
                        migration.Body(conn, tx, cmd);
                    });
            }
        }
    }
}
