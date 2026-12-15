using SUSModder.Core.Diagnostics;
using System;
using Microsoft.Data.Sqlite;
using SUSModder.Core.Configuration;

namespace SUSModder.Core.Data
{
    /// <summary>
    /// Repozytorium dla ustawień użytkownika (tabela user_settings).
    /// Singleton (CHECK id = 1), cache w pamięci.
    /// </summary>
    public class UserSettingsRepository : IUserSettingsRepository
    {
        private readonly DatabaseService _db;
        private UserSettings? _cachedSettings;
        private readonly object _cacheLock = new();

        public UserSettingsRepository(DatabaseService db)
        {
            _db = db ?? throw new ArgumentNullException(nameof(db));
        }

        /// <inheritdoc/>
        public UserSettings LoadSettings()
        {
            lock (_cacheLock)
            {
                if (_cachedSettings != null)
                    return _cachedSettings.Copy();

                var conn = _db.GetConnection();
                // SqliteConnection nie jest wątkowo-bezpieczny (lista komend), więc cały cykl
                // komenda/reader jest pod lockiem połączenia (SUS-76).
                lock (conn)
                {
                    using (var ensureRow = conn.CreateCommand())
                    {
                        ensureRow.CommandText = "INSERT OR IGNORE INTO user_settings (id) VALUES (1);";
                        ensureRow.ExecuteNonQuery();
                    }
                    using var cmd = conn.CreateCommand();
                    cmd.CommandText = "SELECT * FROM user_settings WHERE id = 1;";

                    using var reader = cmd.ExecuteReader();
                    if (!reader.Read())
                        throw new InvalidOperationException("User settings row is missing.");

                    var settings = MapFromReader(reader);
                    settings.SqliteBaseline = Capture(settings);
                    settings.SqliteRawBaseline = Fields.ToDictionary(field => field.Column, field => ReadRaw(reader, field.Column));
                    _cachedSettings = settings;
                    return settings.Copy();
                }
            }
        }

        // This fixed mapping is also the whitelist for dynamically generated SQL.
        private static readonly (string Column, Func<UserSettings, object?> Value)[] Fields =
        {
            ("mode", s => s.Mode ?? string.Empty),
            ("last_launch_id", s => s.LastLaunchId),
            ("theme", s => s.Theme ?? "dark"),
            ("language", s => s.Language ?? string.Empty),
            ("telemetry_enabled", s => s.TelemetryEnabled),
            ("mods_install_path", s => s.ModsInstallPath ?? string.Empty),
            ("license_accepted", s => s.LicenseAccepted),
            ("first_run_date", s => s.FirstRunDate ?? string.Empty),
            ("update_channel", s => s.UpdateChannel ?? "release"),
            ("vanilla_install_path", s => s.VanillaInstallPath ?? string.Empty),
            ("av_warning_sig", s => s.AntivirusWarningAcknowledgedSignature ?? string.Empty),
            ("last_seen_version", s => s.LastSeenVersion ?? string.Empty),
            ("minimize_to_tray", s => s.MinimizeToTray),
            ("show_quick_launch_tray", s => s.ShowQuickLaunchInTray),
            ("tray_first_minimize_shown", s => s.TrayFirstMinimizeShown),
            ("settings_version", s => s.SettingsVersion),
            ("active_sustats_guild_id", s => s.ActiveSustatsGuildId),
            ("mod_packs_enabled", s => s.ModPacksEnabled),
            ("mod_packs_auto_install", s => s.ModPacksAutoInstall),
            ("mod_pack_share_creator_name", s => s.ModPackShareCreatorName ?? string.Empty),
            ("mod_pack_share_discord_invite", s => s.ModPackShareDiscordInvite ?? string.Empty),
            ("glass_reduce_transparency", s => s.GlassReduceTransparency),
            ("prefer_depot_downloader", s => s.PreferDepotDownloader),
            ("developer_mode", s => s.DeveloperMode),
            ("support_banner_dismissed_at", s => s.SupportBannerDismissedAt ?? string.Empty),
            ("chat_rules_acknowledged_version", s => s.ChatRulesAcknowledgedVersion),
            ("environment_check_prompt_version", s => s.EnvironmentCheckPromptVersion),
            ("chat_read_watermark_unix_ms", s => s.ChatReadWatermarkUnixMs),
            ("legendary_use_pinned", s => s.LegendaryUsePinned),
            ("legendary_release_source", s => s.LegendaryReleaseSource ?? string.Empty),
            ("legendary_release_tag", s => s.LegendaryReleaseTag ?? string.Empty),
            ("legendary_release_asset", s => s.LegendaryReleaseAsset ?? string.Empty),
            ("legendary_release_sha256", s => s.LegendaryReleaseSha256 ?? string.Empty),
            ("mod_list_sort", s => string.IsNullOrWhiteSpace(s.ModListSort) ? "PopularityDesc" : s.ModListSort),
            ("chat_anchored", s => s.ChatAnchored),
        };

        private static Dictionary<string, object?> Capture(UserSettings settings) =>
            Fields.ToDictionary(field => field.Column, field => field.Value(settings));

        private static object? ReadRaw(SqliteDataReader reader, string column)
        {
            try
            {
                var value = reader[column];
                return value is DBNull ? null : value;
            }
            catch (IndexOutOfRangeException)
            {
                return null;
            }
        }

        /// <summary>
        /// Zestawy kolumn zapisywane jako jedna całość. Wybór wersji Legendary jest zapisywany razem
        /// (pięć pól), więc zmiana któregokolwiek z nich musi wymagać niezmienionego stanu pozostałych —
        /// inaczej dwie równoległe zmiany różnych pól tego samego wyboru przeszłyby obie i powstałaby
        /// mieszanka dwóch wersji (np. tag z jednej, suma kontrolna z drugiej).
        /// </summary>
        private static readonly string[][] AtomicColumnGroups =
        {
            new[]
            {
                "legendary_use_pinned", "legendary_release_source", "legendary_release_tag",
                "legendary_release_asset", "legendary_release_sha256",
            },
        };

        /// <summary>Rozszerza zmienione kolumny o resztę ich grupy atomowej (kolejność zgodna z <see cref="Fields"/>).</summary>
        private static (string Column, Func<UserSettings, object?> Value)[] ExpandAtomicGroups(
            (string Column, Func<UserSettings, object?> Value)[] changed)
        {
            var columns = new HashSet<string>(changed.Select(field => field.Column), StringComparer.Ordinal);
            foreach (var group in AtomicColumnGroups)
            {
                if (!group.Any(columns.Contains))
                    continue;
                foreach (var column in group)
                    columns.Add(column);
            }

            return columns.Count == changed.Length
                ? changed
                : Fields.Where(field => columns.Contains(field.Column)).ToArray();
        }

        /// <inheritdoc/>
        public void SaveSettings(UserSettings settings)
        {
            ArgumentNullException.ThrowIfNull(settings);
            var baseline = settings.SqliteBaseline
                ?? throw new InvalidOperationException("Cannot save settings without a SQLite baseline.");
            var raw = settings.SqliteRawBaseline ?? baseline;
            var current = Capture(settings);
            var changed = Fields.Where(field => !Equals(current[field.Column], baseline[field.Column])).ToArray();
            var affected = ExpandAtomicGroups(changed);
            if (affected.Length == 0)
            {
                lock (_cacheLock)
                    _cachedSettings = null;
                return;
            }

            var conn = _db.GetConnection();
            int changedRows;
            // Wspólne połączenie: Microsoft.Data.Sqlite liczy zmienione wiersze różnicą sqlite3_total_changes,
            // więc równoległy UPDATE z innego wątku zafałszowałby wynik i dał fałszywy konflikt. Także lista komend
            // połączenia nie jest wątkowo-bezpieczna, więc tworzenie i zwalnianie komendy też jest pod lockiem.
            lock (conn)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "UPDATE user_settings SET " +
                    string.Join(", ", affected.Select((field, i) => $"{field.Column} = @value{i}")) +
                    " WHERE id = 1 AND " +
                    string.Join(" AND ", affected.Select((field, i) => $"{field.Column} IS @baseline{i}"));
                for (int i = 0; i < affected.Length; i++)
                {
                    var column = affected[i].Column;
                    cmd.Parameters.AddWithValue($"@value{i}", current[column] ?? DBNull.Value);
                    cmd.Parameters.AddWithValue($"@baseline{i}", raw[column] ?? DBNull.Value);
                }
                changedRows = cmd.ExecuteNonQuery();
            }
            if (changedRows != 1)
                throw new UserSettingsConflictException();

            foreach (var field in affected)
            {
                baseline[field.Column] = current[field.Column];
                raw[field.Column] = current[field.Column];
            }
            lock (_cacheLock)
                _cachedSettings = null;
        }

        /// <inheritdoc/>
        public void UpdateSetting(string columnName, object value)
        {
            // Walidacja nazwy kolumny przed interpolacją (bezpieczeństwo)
            if (!Fields.Any(field => string.Equals(field.Column, columnName, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException($"Nieprawidłowa nazwa kolumny: {columnName}", nameof(columnName));

            var conn = _db.GetConnection();
            lock (conn)
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = $"UPDATE user_settings SET {columnName} = @value WHERE id = 1;";
                cmd.Parameters.AddWithValue("@value", value);
                cmd.ExecuteNonQuery();
            }

            // Unieważnij cache
            lock (_cacheLock)
            {
                _cachedSettings = null;
            }

            AppDiagnostics.Write($"[UserSettingsRepository] Zaktualizowano {columnName} = {value}");
        }

        /// <inheritdoc/>
        public void UpdateSingleField(string column, object? value)
        {
            // Deleguje do istniejącej metody UpdateSetting (obsługuje whitelist kolumn)
            UpdateSetting(column, value ?? string.Empty);
        }

        /// <inheritdoc/>
        public void ClearCache()
        {
            lock (_cacheLock)
            {
                _cachedSettings = null;
            }
            AppDiagnostics.Write("[UserSettingsRepository] Cache wyczyszczony.");
        }

        /// <summary>
        /// Mapuje wiersz z SqliteDataReader na obiekt UserSettings.
        /// </summary>
        private static UserSettings MapFromReader(SqliteDataReader reader)
        {
            return new UserSettings
            {
                Mode = reader.GetString(reader.GetOrdinal("mode")),
                LastLaunchId = reader.GetInt32(reader.GetOrdinal("last_launch_id")),
                Theme = reader.GetString(reader.GetOrdinal("theme")),
                Language = reader.GetString(reader.GetOrdinal("language")),
                TelemetryEnabled = reader.GetInt32(reader.GetOrdinal("telemetry_enabled")) != 0,
                ModsInstallPath = reader.GetString(reader.GetOrdinal("mods_install_path")),
                LicenseAccepted = reader.GetInt32(reader.GetOrdinal("license_accepted")) != 0,
                FirstRunDate = reader.GetString(reader.GetOrdinal("first_run_date")),
                UpdateChannel = reader.GetString(reader.GetOrdinal("update_channel")),
                VanillaInstallPath = reader.GetString(reader.GetOrdinal("vanilla_install_path")),
                AntivirusWarningAcknowledgedSignature = reader.GetString(reader.GetOrdinal("av_warning_sig")),
                LastSeenVersion = reader.GetString(reader.GetOrdinal("last_seen_version")),
                MinimizeToTray = reader.GetInt32(reader.GetOrdinal("minimize_to_tray")) != 0,
                ShowQuickLaunchInTray = reader.GetInt32(reader.GetOrdinal("show_quick_launch_tray")) != 0,
                TrayFirstMinimizeShown = reader.GetInt32(reader.GetOrdinal("tray_first_minimize_shown")) != 0,
                SettingsVersion = reader.GetInt32(reader.GetOrdinal("settings_version")),
                ActiveSustatsGuildId = reader.IsDBNull(reader.GetOrdinal("active_sustats_guild_id"))
                    ? null
                    : reader.GetString(reader.GetOrdinal("active_sustats_guild_id")),
                ModPacksEnabled = TryGetBool(reader, "mod_packs_enabled", true),
                ModPacksAutoInstall = TryGetBool(reader, "mod_packs_auto_install", false),
                ModPackShareCreatorName = TryGetString(reader, "mod_pack_share_creator_name", string.Empty),
                ModPackShareDiscordInvite = TryGetString(reader, "mod_pack_share_discord_invite", string.Empty),
                GlassReduceTransparency = TryGetBool(reader, "glass_reduce_transparency", false),
                PreferDepotDownloader = TryGetBool(reader, "prefer_depot_downloader", false),
                DeveloperMode = TryGetBool(reader, "developer_mode", false),
                SupportBannerDismissedAt = TryGetString(reader, "support_banner_dismissed_at", string.Empty),
                ChatRulesAcknowledgedVersion = TryGetInt(reader, "chat_rules_acknowledged_version", 0),
                EnvironmentCheckPromptVersion = TryGetInt(reader, "environment_check_prompt_version", 0),
                ChatReadWatermarkUnixMs = TryGetLong(reader, "chat_read_watermark_unix_ms", 0),
                LegendaryUsePinned = TryGetBool(reader, "legendary_use_pinned", true),
                LegendaryReleaseSource = TryGetString(reader, "legendary_release_source", string.Empty),
                LegendaryReleaseTag = TryGetString(reader, "legendary_release_tag", string.Empty),
                LegendaryReleaseAsset = TryGetString(reader, "legendary_release_asset", string.Empty),
                LegendaryReleaseSha256 = TryGetString(reader, "legendary_release_sha256", string.Empty),
                 ModListSort = TryGetString(reader, "mod_list_sort", "PopularityDesc"),
                 ChatAnchored = TryGetBool(reader, "chat_anchored", false)
            };
        }

        private static int TryGetInt(SqliteDataReader reader, string column, int defaultValue)
        {
            try
            {
                var ordinal = reader.GetOrdinal(column);
                return reader.IsDBNull(ordinal) ? defaultValue : reader.GetInt32(ordinal);
            }
            catch
            {
                return defaultValue;
            }
        }

        private static long TryGetLong(SqliteDataReader reader, string column, long defaultValue)
        {
            try
            {
                var ordinal = reader.GetOrdinal(column);
                return reader.IsDBNull(ordinal) ? defaultValue : reader.GetInt64(ordinal);
            }
            catch
            {
                return defaultValue;
            }
        }

        private static string TryGetString(SqliteDataReader reader, string column, string defaultValue)
        {
            try
            {
                var ordinal = reader.GetOrdinal(column);
                return reader.IsDBNull(ordinal) ? defaultValue : reader.GetString(ordinal);
            }
            catch
            {
                return defaultValue;
            }
        }

        private static bool TryGetBool(SqliteDataReader reader, string column, bool defaultValue)
        {
            try
            {
                var ordinal = reader.GetOrdinal(column);
                return reader.IsDBNull(ordinal) ? defaultValue : reader.GetInt32(ordinal) != 0;
            }
            catch
            {
                return defaultValue;
            }
        }
    }
}
