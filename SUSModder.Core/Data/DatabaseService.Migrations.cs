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
        /// Migracja schematu o numerze <paramref name="Version"/>. <paramref name="Description"/> = null
        /// oznacza migrację bez logu (v20+): bez opisu, bez logu sukcesu i błędu (zachowanie sprzed SUS-40).
        /// </summary>
        private sealed record Migration(
            int Version,
            string? Description,
            Action<SqliteConnection, SqliteTransaction, SqliteCommand> Body);

        /// <summary>Migracja dodająca wyłącznie brakujące kolumny (<see cref="EnsureColumn(SqliteCommand, string)"/>).</summary>
        private static Migration AddColumns(int version, string? description, params string[] alterSql)
            => new(version, description, (_, _, cmd) =>
            {
                foreach (var sql in alterSql)
                    EnsureColumn(cmd, sql);
            });

        // Kolejność wykonania = kolejność w tablicy (rosnące numery 2..LatestSchemaVersion, bez luk).
        private static readonly Migration[] Migrations =
        [
            new(2, "Discord OAuth2", (conn, tx, cmd) =>
            {
                // Debug.WriteLine jest [Conditional]: efekt uboczny EnsureColumn musi być poza jego argumentami.
                var added = EnsureColumn(cmd, "ALTER TABLE user_settings ADD COLUMN active_sustats_guild_id TEXT DEFAULT NULL;");
                System.Diagnostics.Debug.WriteLine(added
                    ? "[DatabaseService] Dodano kolumnę active_sustats_guild_id."
                    : "[DatabaseService] Kolumna active_sustats_guild_id już istnieje - pomijam.");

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
            }),
            new(3, "lobby board columns", (conn, tx, cmd) =>
            {
                if (EnsureColumn(cmd, "ALTER TABLE mods ADD COLUMN LobbyRegionBaseUrl TEXT;"))
                    System.Diagnostics.Debug.WriteLine("[DatabaseService] Dodano kolumnę LobbyRegionBaseUrl.");
                if (EnsureColumn(cmd, "ALTER TABLE mods ADD COLUMN SupportsLobbySharing INTEGER NOT NULL DEFAULT 0;"))
                    System.Diagnostics.Debug.WriteLine("[DatabaseService] Dodano kolumnę SupportsLobbySharing.");
            }),
            AddColumns(4, "mod pack sharing",
                "ALTER TABLE user_settings ADD COLUMN mod_packs_enabled INTEGER NOT NULL DEFAULT 1;",
                "ALTER TABLE user_settings ADD COLUMN mod_packs_auto_install INTEGER NOT NULL DEFAULT 0;"),
            new(5, "local modpack instances", (conn, tx, _) => CreateModInstanceTables(conn, tx)),
            new(6, "usuwanie legacy mod_instances (katalog ≠ zestawy)", (conn, tx, _) => RemoveLegacyCatalogInstances(conn, tx)),
            AddColumns(7, "glass_reduce_transparency",
                "ALTER TABLE user_settings ADD COLUMN glass_reduce_transparency INTEGER NOT NULL DEFAULT 0;"),
            new(8, "sync_state + compatibility_cache", (conn, tx, _) => CreateSyncTables(conn, tx)),
            AddColumns(9, "prefer_depot_downloader",
                "ALTER TABLE user_settings ADD COLUMN prefer_depot_downloader INTEGER NOT NULL DEFAULT 0;"),
            AddColumns(10, "VirusTotal columns",
                "ALTER TABLE mods ADD COLUMN VtScanStatus TEXT;",
                "ALTER TABLE mods ADD COLUMN VtPermalink TEXT;",
                "ALTER TABLE mods ADD COLUMN VtLastCheckedAt TEXT;",
                "ALTER TABLE mods ADD COLUMN VtStats TEXT;",
                "ALTER TABLE mods ADD COLUMN VtAiReviewStatus TEXT;",
                "ALTER TABLE mods ADD COLUMN VtAiReviewSummary TEXT;"),
            AddColumns(11, "modpack share profile",
                "ALTER TABLE user_settings ADD COLUMN mod_pack_share_creator_name TEXT NOT NULL DEFAULT '';",
                "ALTER TABLE user_settings ADD COLUMN mod_pack_share_discord_invite TEXT NOT NULL DEFAULT '';"),
            AddColumns(12, "developer_mode w user_settings",
                "ALTER TABLE user_settings ADD COLUMN developer_mode INTEGER NOT NULL DEFAULT 0;"),
            AddColumns(13, "support_banner_dismissed_at",
                "ALTER TABLE user_settings ADD COLUMN support_banner_dismissed_at TEXT NOT NULL DEFAULT '';"),
            // Osobna tabela ulubionych bez klucza obcego do `mods`: preferencja przetrwa odświeżenie
            // katalogu, instalację, aktualizację i usunięcie moda (Id nieznanego katalogu zostaje).
            new(14, "favorite_mods (ulubione mody)", (conn, tx, _) => CreateFavoriteModsTable(conn, tx)),
            // sync_state.schema_version: potwierdzona wersja kontraktu ikon, potrzebna do interpretacji
            // odpowiedzi 304 metadanych po restarcie (tryb legacy vs. wersjonowany).
            new(15, "icon_assignments + sync_state.schema_version", (conn, tx, cmd) =>
            {
                EnsureColumn(cmd, "ALTER TABLE sync_state ADD COLUMN schema_version INTEGER NOT NULL DEFAULT 0;");
                CreateIconAssignmentsTable(conn, tx);
            }),
            AddColumns(16, "wersje beta w katalogu (3.1-11)",
                "ALTER TABLE mods ADD COLUMN IsBeta INTEGER NOT NULL DEFAULT 0;",
                "ALTER TABLE mods ADD COLUMN LatestStableVersion TEXT;",
                "ALTER TABLE mods ADD COLUMN LatestBetaVersion TEXT;",
                "ALTER TABLE mods ADD COLUMN AvailableReleases TEXT NOT NULL DEFAULT '[]';"),
            AddColumns(17, "chat_rules_acknowledged_version",
                "ALTER TABLE user_settings ADD COLUMN chat_rules_acknowledged_version INTEGER NOT NULL DEFAULT 0;"),
            AddColumns(18, "wybór wersji legendary",
                "ALTER TABLE user_settings ADD COLUMN legendary_use_pinned INTEGER NOT NULL DEFAULT 1;",
                "ALTER TABLE user_settings ADD COLUMN legendary_release_source TEXT NOT NULL DEFAULT '';",
                "ALTER TABLE user_settings ADD COLUMN legendary_release_tag TEXT NOT NULL DEFAULT '';",
                "ALTER TABLE user_settings ADD COLUMN legendary_release_asset TEXT NOT NULL DEFAULT '';",
                "ALTER TABLE user_settings ADD COLUMN legendary_release_sha256 TEXT NOT NULL DEFAULT '';"),
            AddColumns(19, "chat_read_watermark_unix_ms",
                "ALTER TABLE user_settings ADD COLUMN chat_read_watermark_unix_ms INTEGER NOT NULL DEFAULT 0;"),
            AddColumns(20, null,
                "ALTER TABLE user_settings ADD COLUMN environment_check_prompt_version INTEGER NOT NULL DEFAULT 0;"),
            AddColumns(21, null,
                "ALTER TABLE mods ADD COLUMN popularity_30d INTEGER NOT NULL DEFAULT 0;"),
            AddColumns(22, null,
                "ALTER TABLE user_settings ADD COLUMN mod_list_sort TEXT NOT NULL DEFAULT 'PopularityDesc';"),
            AddColumns(23, null,
                "ALTER TABLE user_settings ADD COLUMN chat_anchored INTEGER NOT NULL DEFAULT 0;"),
            // Oryginalne źródło zestawu zachowane podczas wstrzymanej naprawy (origin trzyma wtedy stan naprawy).
            AddColumns(24, null,
                "ALTER TABLE mod_instances ADD COLUMN repair_paused_origin TEXT;"),
        ];
    }
}
