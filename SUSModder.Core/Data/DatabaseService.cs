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
    /// <summary>
    /// Stałe, bezpieczne do logowania kody statusu migracji schematu (SUS-40). Wyłącznie stały tekst
    /// i numer wersji – nigdy komunikaty wyjątków, ścieżki ani dane użytkownika. Protokół jest
    /// publiczny, by adapter UI mógł wyznaczyć poziom z prefiksu, a nie z heurystyki tłumaczenia.
    /// </summary>
    public static class MigrationDiagnosticCodes
    {
        // Prefiks stały i niezależny od języka: adapter UI rozpoznaje po nim wyłącznie poziom
        // (błąd/sukces) i usuwa go sprzed lokalizowanej treści. Treść (PL/EN) pochodzi z zasobów
        // lokalizacji aplikacji (klucze DatabaseUpdate.*), nie z kodu Core.

        /// <summary>Prefiks statusu błędu – publiczny dla adaptera UI (poziom Error).</summary>
        public const string ErrorPrefix = "[DatabaseService/Error] ";

        /// <summary>Prefiks statusu informacyjnego – publiczny dla adaptera UI (poziom Info).</summary>
        public const string InfoPrefix = "[DatabaseService] ";

        /// <summary>Start stosowania numerowanych migracji (tylko gdy baza jest starsza niż Latest).</summary>
        public const string MigrationStarted = InfoPrefix + "Start";

        /// <summary>Nie udało się przygotować schematu (bootstrap) – bez numeru wersji.</summary>
        public const string BootstrapFailed = ErrorPrefix + "BootstrapFailed:";

        /// <summary>Migracja zakończona: commit i zapis wersji już wykonane.</summary>
        public static string Succeeded(int version) => InfoPrefix + "Migrated:" + version;

        /// <summary>Migracja nieudana – wersja bez szczegółów wyjątku.</summary>
        public static string Failed(int version) => ErrorPrefix + "Failed:" + version;
    }

    /// <summary>
    /// Zarządza połączeniem z bazą SQLite, migracjami schematu i inicjalizacją.
    /// Baza: %APPDATA%/SUSModder/susmodder.db
    /// </summary>
    public partial class DatabaseService : IDisposable, IAsyncDisposable
    {
        private readonly string _dbPath;
        private SqliteConnection? _connection;
        private readonly object _lock = new();

        // Bezpieczna diagnostyka statusu migracji (SUS-40): dostaje WYŁĄCZNIE stały kod protokołu
        // i numer wersji – bez komunikatów wyjątków, ścieżek ani danych użytkownika. Ustawiane per start
        // przez InitializeAsync(adapter): adapter ma już wtedy język, więc kolejność jest jednoznaczna.
        private IDiagnosticsOutput? _migrationDiagnostics;

        // Wewnętrzny szew diagnostyczny migracji (SUS-38/40): pozwala testom obserwować log
        // sukcesu/błędu i wymusić wyjątek po ustawieniu wersji (kontrola, że sukces dopiero po wersji).
        // Produkcyjnie zostaje Debug (brak fikcyjnego trwałego logowania).
        internal Action<string>? DiagnosticSink { get; set; }
        internal Action<int>? AfterVersionWritten { get; set; }
        // Szew na sam krok SetUserVersion: test może podstawić delegat rzucający, by sprawdzić
        // awarię samego zapisu wersji po udanym commicie. Produkcyjnie null → SetUserVersion.
        internal Action<SqliteConnection, int>? SetUserVersionOverride { get; set; }

        // Test-only: podmiana odbiornika statusu migracji (szew produkcyjny pozostaje readonly –
        // testy nie tworzą fałszywej bazy w %APPDATA%).
        internal void SetMigrationDiagnosticsForTests(IDiagnosticsOutput? sink) => _migrationDiagnostics = sink;

        // Aktualna wersja schematu bazy danych.
        // Zwiększaj przy każdej zmianie schematu (CREATE TABLE, ALTER TABLE, etc.).
        // v14 – favorite_mods (ulubione mody, 3.1-05).
        // v15 – icon_assignments + sync_state.schema_version (3.1-04).
        // v16 – mods.IsBeta/Latest*Version/AvailableReleases (3.1-11).
        // v17 – user_settings.chat_rules_acknowledged_version.
        // v18 – user_settings: wybór wersji legendary (pinned / ręczny).
        // v19 – user_settings.chat_read_watermark_unix_ms.
        // v20 – user_settings.environment_check_prompt_version.
        // v23 – user_settings.chat_anchored.
        internal const int LatestSchemaVersion = 24;

        public DatabaseService()
            : this(databasePath: null, sink: null)
        {
        }

        internal DatabaseService(string databasePath)
            : this(databasePath, sink: null)
        {
        }

        internal DatabaseService(string? databasePath, IDiagnosticsOutput? sink)
        {
            _migrationDiagnostics = sink;

            if (databasePath == null)
            {
                var appData = SUSModder.Core.Services.UserSettingsService.GetAppDataFolder();
                Directory.CreateDirectory(appData);
                _dbPath = Path.Combine(appData, "susmodder.db");
                return;
            }

            if (string.IsNullOrWhiteSpace(databasePath))
                throw new ArgumentException("Database path cannot be empty.", nameof(databasePath));

            var directory = Path.GetDirectoryName(databasePath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);

            _dbPath = databasePath;
        }

        public string DatabasePath => _dbPath;

        /// <summary>
        /// Zwraca współdzieloną koneksję do bazy.
        /// Tworzy ją przy pierwszym wywołaniu.
        /// </summary>
        public SqliteConnection GetConnection()
        {
            if (_connection != null)
                return _connection;

            lock (_lock)
            {
                if (_connection != null)
                    return _connection;

                var connectionString = new SqliteConnectionStringBuilder
                {
                    DataSource = _dbPath,
                    Mode = SqliteOpenMode.ReadWriteCreate
                }.ToString();

                _connection = new SqliteConnection(connectionString);
                _connection.Open();

                ConfigurePragmas(_connection);

                return _connection;
            }
        }

        /// <summary>
        /// Inicjalizuje bazę danych: tworzy tabele i wykonuje migracje schematu.
        /// <paramref name="migrationStatus"/> (opcjonalny) otrzymuje wyłącznie bezpieczne statusy migracji
        /// (stały kod + numer wersji). Start aplikacji podaje adapter, który zna już język użytkownika;
        /// brak adaptera = brak statusu.
        /// </summary>
        public async Task InitializeAsync(IDiagnosticsOutput? migrationStatus = null)
        {
            _migrationDiagnostics = migrationStatus;

            await Task.Run(() =>
            {
                var conn = GetConnection();
                var isNewDatabase = !File.Exists(_dbPath) || new FileInfo(_dbPath).Length == 0;

                if (isNewDatabase)
                {
                    WriteDiagnostic("[DatabaseService] Rozpoczęto przygotowanie nowej bazy schematu.");
                    try
                    {
                        CreateAllTables(conn);
                        SetUserVersion(conn, LatestSchemaVersion);
                    }
                    catch (Exception ex)
                    {
                        // Bootstrap nowej bazy – nie jest numerowaną migracją, więc bez numeru wersji.
                        MigrationFailureInfo.MarkBootstrap(ex);
                        WriteBootstrapStatus();
                        throw;
                    }
                    System.Diagnostics.Debug.WriteLine("[DatabaseService] Nowa baza utworzona (v{0}).", LatestSchemaVersion);
                }
                else
                {
                    // Sprawdź i aplikuj pending migracje
                    ApplyMigrations(conn);
                }

                // Walidacja integralności
                ValidateIntegrity(conn);

                // WAL checkpoint – flush danych z WAL do głównego pliku DB
                CheckpointWal(conn);
            });
        }

        /// <summary>
        /// Konfiguruje PRAGMA dla optymalnej wydajności.
        /// </summary>
        private void ConfigurePragmas(SqliteConnection conn)
        {
            using var cmd = conn.CreateCommand();

            // WAL mode - pozwala na współbieżne odczyty podczas zapisu
            cmd.CommandText = "PRAGMA journal_mode=WAL;";
            cmd.ExecuteNonQuery();

            // NORMAL synchronous - dobry balans wydajności i bezpieczeństwa
            cmd.CommandText = "PRAGMA synchronous=NORMAL;";
            cmd.ExecuteNonQuery();

            // FOREIGN KEYS - włączamy dla integralności referencyjnej
            cmd.CommandText = "PRAGMA foreign_keys=ON;";
            cmd.ExecuteNonQuery();

            // busy_timeout - czekaj do 5s gdy baza jest zablokowana
            cmd.CommandText = "PRAGMA busy_timeout=5000;";
            cmd.ExecuteNonQuery();

            System.Diagnostics.Debug.WriteLine("[DatabaseService] PRAGMA skonfigurowane (WAL, NORMAL, FK, busy_timeout=5000)");
        }

        public void Dispose()
        {
            _connection?.Close();
            _connection?.Dispose();
            _connection = null;
        }

        public async ValueTask DisposeAsync()
        {
            if (_connection != null)
            {
                await _connection.CloseAsync();
                await _connection.DisposeAsync();
                _connection = null;
            }
        }
    }
}
