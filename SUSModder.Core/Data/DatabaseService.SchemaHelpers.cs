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
        /// Tworzy tabelę oczekiwanych referencji ikon (3.1-04).
        /// Przechowuje wyłącznie metadane zasobu — bajty obrazu pozostają w cache plikowym.
        /// Brak klucza obcego do `mods`: przypisanie przeżywa odświeżenie katalogu,
        /// instalację, aktualizację i usunięcie moda.
        /// </summary>
        private static void CreateIconAssignmentsTable(SqliteConnection conn, SqliteTransaction? tx = null)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS icon_assignments (
                    assignment_key TEXT    PRIMARY KEY NOT NULL,
                    is_removed     INTEGER NOT NULL DEFAULT 0,
                    asset_id       TEXT    NOT NULL DEFAULT '',
                    url            TEXT    NOT NULL DEFAULT '',
                    sha256         TEXT    NOT NULL DEFAULT '',
                    content_type   TEXT    NOT NULL DEFAULT '',
                    size_bytes     INTEGER NOT NULL DEFAULT 0,
                    schema_version INTEGER NOT NULL DEFAULT 0,
                    updated_at     TEXT    NOT NULL DEFAULT (datetime('now'))
                );";
            cmd.ExecuteNonQuery();
        }

        /// <summary>
        /// Tworzy tabelę ulubionych modów (3.1-05).
        /// Przechowuje wyłącznie katalogowe Id moda – bez odwołania do `mods`,
        /// aby zapis przetrwał zmianę lub usunięcie wpisu w katalogu.
        /// </summary>
        private static void CreateFavoriteModsTable(SqliteConnection conn, SqliteTransaction? tx = null)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS favorite_mods (
                    mod_id     INTEGER PRIMARY KEY NOT NULL,
                    created_at TEXT NOT NULL DEFAULT (datetime('now'))
                );";
            cmd.ExecuteNonQuery();
        }

        private static void CreateSyncTables(SqliteConnection conn, SqliteTransaction? tx = null)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;

            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS sync_state (
                    key TEXT PRIMARY KEY,
                    etag TEXT NULL,
                    last_modified TEXT NULL,
                    last_success_utc TEXT NULL,
                    last_attempt_utc TEXT NULL,
                    last_error_code TEXT NULL,
                    failure_count INTEGER NOT NULL DEFAULT 0,
                    next_allowed_attempt_utc TEXT NULL,
                    schema_version INTEGER NOT NULL DEFAULT 0
                );";
            cmd.ExecuteNonQuery();

            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS compatibility_cache (
                    full_mod_id INTEGER NOT NULL,
                    full_mod_version TEXT NOT NULL,
                    dll_mod_id INTEGER NOT NULL,
                    dll_mod_version TEXT NOT NULL,
                    status TEXT NOT NULL CHECK(status IN ('F','W','NT','NW')),
                    is_exact_version INTEGER NOT NULL DEFAULT 1,
                    warning TEXT NULL,
                    source_updated_at TEXT NULL,
                    fetched_at_utc TEXT NOT NULL,
                    PRIMARY KEY (full_mod_id, full_mod_version, dll_mod_id, dll_mod_version)
                );";
            cmd.ExecuteNonQuery();

            cmd.CommandText = "CREATE INDEX IF NOT EXISTS idx_compat_cache_full ON compatibility_cache(full_mod_id, full_mod_version);";
            cmd.ExecuteNonQuery();

            cmd.CommandText = "CREATE INDEX IF NOT EXISTS idx_compat_cache_dll ON compatibility_cache(dll_mod_id, dll_mod_version);";
            cmd.ExecuteNonQuery();
        }

        private static void RemoveLegacyCatalogInstances(SqliteConnection conn, SqliteTransaction? tx)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM mod_instances WHERE origin = 'legacy';";
            var deleted = cmd.ExecuteNonQuery();
            if (deleted > 0)
                System.Diagnostics.Debug.WriteLine($"[DatabaseService] Usunięto {deleted} wpisów legacy z mod_instances.");
        }

        private static void CreateModInstanceTables(SqliteConnection conn, SqliteTransaction? tx = null)
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;

            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS mod_instances (
                    instance_id TEXT PRIMARY KEY,
                    display_name TEXT NOT NULL,
                    base_mod_id INTEGER NOT NULL,
                    base_mod_name TEXT NOT NULL,
                    full_mod_version TEXT NOT NULL DEFAULT '',
                    among_version TEXT NOT NULL DEFAULT '',
                    platform TEXT NOT NULL DEFAULT '',
                    install_path TEXT NOT NULL,
                    origin TEXT NOT NULL DEFAULT 'manual',
                    source_pack_code TEXT,
                    pinned_version TEXT,
                    auto_update_enabled INTEGER NOT NULL DEFAULT 0,
                    notes TEXT NOT NULL DEFAULT '',
                    created_at TEXT NOT NULL DEFAULT (datetime('now')),
                    updated_at TEXT NOT NULL DEFAULT (datetime('now')),
                    last_launched_at TEXT,
                    repair_paused_origin TEXT
                );";
            cmd.ExecuteNonQuery();

            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS mod_instance_dlls (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    instance_id TEXT NOT NULL,
                    dll_mod_id INTEGER,
                    dll_name TEXT NOT NULL,
                    dll_version TEXT NOT NULL DEFAULT '',
                    source TEXT NOT NULL DEFAULT 'catalog',
                    sha256 TEXT,
                    vt_status TEXT NOT NULL DEFAULT 'unknown',
                    installed_path TEXT NOT NULL DEFAULT '',
                    created_at TEXT NOT NULL DEFAULT (datetime('now')),
                    FOREIGN KEY(instance_id) REFERENCES mod_instances(instance_id) ON DELETE CASCADE
                );";
            cmd.ExecuteNonQuery();

            cmd.CommandText = @"
                CREATE TABLE IF NOT EXISTS mod_instance_configs (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    instance_id TEXT NOT NULL,
                    config_type TEXT NOT NULL,
                    config_name TEXT NOT NULL DEFAULT '',
                    config_json TEXT NOT NULL,
                    created_at TEXT NOT NULL DEFAULT (datetime('now')),
                    updated_at TEXT NOT NULL DEFAULT (datetime('now')),
                    FOREIGN KEY(instance_id) REFERENCES mod_instances(instance_id) ON DELETE CASCADE
                );";
            cmd.ExecuteNonQuery();

            cmd.CommandText = "CREATE INDEX IF NOT EXISTS idx_mod_instances_base_mod_id ON mod_instances(base_mod_id);";
            cmd.ExecuteNonQuery();
            cmd.CommandText = "CREATE INDEX IF NOT EXISTS idx_mod_instances_install_path ON mod_instances(install_path);";
            cmd.ExecuteNonQuery();
            cmd.CommandText = "CREATE INDEX IF NOT EXISTS idx_mod_instance_dlls_instance ON mod_instance_dlls(instance_id);";
            cmd.ExecuteNonQuery();
            cmd.CommandText = "CREATE INDEX IF NOT EXISTS idx_mod_instance_configs_instance ON mod_instance_configs(instance_id);";
            cmd.ExecuteNonQuery();
        }

        private static readonly System.Text.RegularExpressions.Regex AddColumnSql =
            new(@"^ALTER TABLE (\w+) ADD COLUMN (\w+) ");

        /// <summary>Wykonuje <paramref name="alterSql"/> (ALTER TABLE t ADD COLUMN c ...), jeśli kolumny jeszcze nie ma.</summary>
        private static bool EnsureColumn(SqliteCommand cmd, string alterSql)
        {
            var match = AddColumnSql.Match(alterSql);
            if (!match.Success)
                throw new ArgumentException("Oczekiwano ALTER TABLE <tabela> ADD COLUMN <kolumna> ...", nameof(alterSql));
            return EnsureColumn(cmd, match.Groups[1].Value, match.Groups[2].Value, alterSql);
        }

        /// <returns>true, jeśli kolumnę dodano; false, jeśli już istniała.</returns>
        private static bool EnsureColumn(SqliteCommand cmd, string table, string column, string alterSql)
        {
            cmd.CommandText = $@"
                SELECT COUNT(*) FROM pragma_table_info('{table}')
                WHERE name = '{column}';";
            var exists = (long)(cmd.ExecuteScalar() ?? 0) > 0;
            if (!exists)
            {
                cmd.CommandText = alterSql;
                cmd.ExecuteNonQuery();
            }
            return !exists;
        }

        /// <summary>
        /// Pobiera wersję schematu z PRAGMA user_version.
        /// </summary>
        private int GetUserVersion(SqliteConnection conn)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA user_version;";
            var result = cmd.ExecuteScalar();
            return result != null ? Convert.ToInt32(result) : 0;
        }

        /// <summary>
        /// Ustawia wersję schematu przez PRAGMA user_version.
        /// </summary>
        private void SetUserVersion(SqliteConnection conn, int version)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"PRAGMA user_version = {version};";
            cmd.ExecuteNonQuery();
            System.Diagnostics.Debug.WriteLine($"[DatabaseService] Ustawiono user_version = {version}");
        }

        /// <summary>
        /// Wykonuje WAL checkpoint – flush danych z WAL do głównego pliku .db
        /// </summary>
        private void CheckpointWal(SqliteConnection conn)
        {
            try
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                var result = cmd.ExecuteScalar();
                System.Diagnostics.Debug.WriteLine($"[DatabaseService] WAL checkpoint result: {result}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DatabaseService] WAL checkpoint error: {ex.Message}");
            }
        }

        /// <summary>
        /// Sprawdza integralność bazy danych.
        /// </summary>
        private void ValidateIntegrity(SqliteConnection conn)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA integrity_check;";
            var result = cmd.ExecuteScalar()?.ToString();

            if (result != "ok")
            {
                System.Diagnostics.Debug.WriteLine($"[DatabaseService] OSTRZEŻENIE - integrity_check: {result}");
            }
            else
            {
                System.Diagnostics.Debug.WriteLine("[DatabaseService] integrity_check: OK");
            }
        }

        /// <summary>
        /// Tworzy kopię zapasową bazy przed migracją.
        /// </summary>
        public void BackupDatabase()
        {
            try
            {
                if (File.Exists(_dbPath))
                {
                    var backupPath = _dbPath + ".bak";
                    // Kopia przez API backupu SQLite obejmuje zmiany z -wal (File.Copy samego .db je gubił).
                    File.Delete(backupPath);
                    using var dest = new SqliteConnection(new SqliteConnectionStringBuilder
                    {
                        DataSource = backupPath,
                        Mode = SqliteOpenMode.ReadWriteCreate,
                        Pooling = false
                    }.ToString());
                    dest.Open();
                    GetConnection().BackupDatabase(dest);
                    System.Diagnostics.Debug.WriteLine($"[DatabaseService] Backup utworzony: {backupPath}");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[DatabaseService] Błąd tworzenia backupu: {ex.Message}");
            }
        }
    }
}
