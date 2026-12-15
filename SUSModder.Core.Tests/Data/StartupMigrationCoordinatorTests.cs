using Microsoft.Data.Sqlite;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Services;
using SUSModder.Core.Services.Localization;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Data;

/// <summary>
/// Faktyczna kolejność startu (SUS-40) przez <see cref="StartupMigrationCoordinator"/> – nie ręczne
/// wywołanie adaptera. Liczy się sekwencja: migracja bazy → przypięcie repozytorium → odczyt języka
/// → flush w tym języku. Testy nie dotykają %APPDATA%, sieci ani prawdziwego profilu; repozytorium
/// i serwis lokalizacji są atrapami, a bazy żyją w katalogu tymczasowym.
/// </summary>
public class StartupMigrationCoordinatorTests : IDisposable
{
    private const int Latest = DatabaseService.LatestSchemaVersion;
    private readonly TempDirectory _tempDir = new();

    public void Dispose()
    {
        UserSettingsService.ResetDefaultRepositoryForTests();
        // Windows: pula połączeń trzyma uchwyt pliku, a TempDirectory.Dispose połyka IOException.
        // Czyścimy pule wszystkich baz testu (DatabaseService i osobne połączenia SeedAtVersion).
        SqliteConnection.ClearAllPools();
        _tempDir.Dispose();
    }

    [Fact]
    public async Task Sequence_DatabaseWrites_ThenRepositoryPin_ThenLanguage_ThenFlush()
    {
        var dbPath = Path.Combine(_tempDir.Path, "v1.db");
        SeedAtVersion(dbPath, 1);
        await using var db = new DatabaseService(dbPath);

        var events = new List<string>();
        var status = new RecordingStatusLog(events);
        var localization = new RecordingLocalization("en");
        var repository = new SeededSettingsRepository(language: "en"); // EN zapisany wcześniej w profilu

        await StartupMigrationCoordinator.RunAsync(
            db,
            status,
            repository,
            getLanguage: () =>
            {
                events.Add("language");
                // EN odczyta tylko serwis korzystający z przypiętego repozytorium – dowód przypięcia.
                return new UserSettingsService().LoadUserSettings().Language;
            },
            prepareLocalization: language =>
            {
                events.Add("prepare:" + (language ?? "<null>"));
                return localization;
            },
            languageForFallback: null,
            onLocalizationReady: service => Assert.Same(localization, service));

        // Kolejność: wszystkie statusy migracji, potem język, potem flush – i nic po flushu.
        var lastWrite = events.FindLastIndex(e => e.StartsWith("write:", StringComparison.Ordinal));
        var language = events.IndexOf("language");
        var flush = events.IndexOf("flush");

        Assert.True(lastWrite >= 0, "brak statusów migracji: " + string.Join(" | ", events));
        Assert.True(language > lastWrite, "język czytany przed końcem migracji: " + string.Join(" | ", events));
        Assert.True(flush > language, "flush przed odczytem języka: " + string.Join(" | ", events));
        Assert.DoesNotContain(events.Skip(flush + 1), e => e.StartsWith("write:", StringComparison.Ordinal));

        // EN z repo po migracji (przypięte repozytorium), nie język systemu ani domyślny polski.
        Assert.Contains("prepare:en", events);
        Assert.Equal("en", localization.CurrentCulture);
        Assert.Equal(MigrationDiagnosticCodes.MigrationStarted, status.Lines[0]);
        Assert.Contains(MigrationDiagnosticCodes.Succeeded(Latest), status.Lines);
    }

    [Fact]
    public async Task DatabaseFailure_ReadsNoSettings_WritesNothing_AndRethrowsSameExceptionAndStack()
    {
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, "any.db"));
        // Stos jest oryginalny, jeśli wyjątek powstaje w metodzie LoadSettings() samego repozytorium.
        var repository = new ThrowingSettingsRepository(_tempDir.Path);

        var events = new List<string>();
        var status = new RecordingStatusLog(events);
        var caught = await CaptureAsync(() =>
            StartupMigrationCoordinator.RunAsyncForTests(
                db,
                status,
                () => Task.Run(repository.LoadSettings),
                getLanguage: () => { events.Add("language"); return "en"; },
                prepareLocalization: language =>
                {
                    events.Add("prepare:" + (language ?? "<null>"));
                    return new RecordingLocalization(language ?? "pl");
                },
                languageForFallback: "en",
                onLocalizationReady: _ => { },
                settingsRepository: repository));

        // Ten sam obiekt, oryginalny stack (metoda, która rzuciła), bez opakowania.
        Assert.IsType<InvalidOperationException>(caught);
        Assert.Equal("baza nie do naprawienia", caught.Message);
        Assert.Empty(caught.Data); // bez zmian w metadanych
        Assert.Contains(nameof(ThrowingSettingsRepository.LoadSettings), caught.StackTrace);

        // Repozytorium nie jest przypięte, więc jego wywołania to wyłącznie podstawiony krok bazy;
        // żaden odczyt profilu tego startu nie jest liczony (po przypięciu byłby drugi).
        Assert.True(repository.LoadCalls <= 1, $"odczytów: {repository.LoadCalls}");
        Assert.Equal(0, repository.SaveCalls);
        Assert.False(repository.LoadedAfterPublish,
            "repozytorium czytane przez UserSettingsService po przypięciu – przypięcie nie może zajść");
        // Przypięcie i odczyt języka nie zaszły – jest tylko przygotowanie fallbacku i flush.
        Assert.Equal("prepare:en", events[0]);
        Assert.DoesNotContain("language", events); // profil nie jest czytany

        // Nowa instancja bezparametrowa też nie trafia w probe: przypięcia nie było.
        var calls = repository.LoadCalls;
        _ = new UserSettingsService().LoadUserSettings();
        Assert.Equal(calls, repository.LoadCalls);

        // Status płynie w języku znanym przy wejściu (fallback) – flush następuje po przygotowaniu.
        Assert.Contains("flush", events);
    }

    [Fact]
    public async Task DatabaseFailure_WithNoKnownLanguage_FlushesInPolishFallback()
    {
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, "any-pl.db"));
        var thrown = new InvalidOperationException("baza bez języka");
        string? prepared = "nie wywołano"; // odróżnia wywołanie z null od braku wywołania
        var status = new RecordingStatusLog(new List<string>());

        var ex = await CaptureAsync(() =>
            StartupMigrationCoordinator.RunAsyncForTests(
                db,
                status,
                () => Throw(thrown),
                getLanguage: () => throw new InvalidOperationException("profil nie istnieje"),
                prepareLocalization: language =>
                {
                    prepared = language;
                    return new RecordingLocalization(language ?? "pl");
                },
                languageForFallback: null,
                onLocalizationReady: _ => { },
                settingsRepository: null));

        Assert.Same(thrown, ex);
        Assert.Null(prepared); // brak języka → serwis zostaje w domyślnym polskim
        Assert.Equal(new[] { "pl" }, status.FlushCultures); // flush dokładnie raz, po polsku
    }

    [Fact]
    public async Task ThrowingPrepare_DuringDatabaseFailure_DoesNotMaskDatabaseException()
    {
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, "any-prepare.db"));
        var thrown = new InvalidOperationException("baza padła pierwsza");

        var ex = await CaptureAsync(() =>
            StartupMigrationCoordinator.RunAsyncForTests(
                db,
                new RecordingStatusLog(new List<string>()),
                () => Throw(thrown),
                getLanguage: () => null,
                prepareLocalization: _ => throw new InvalidOperationException("lokalizacja padła"),
                languageForFallback: null,
                onLocalizationReady: _ => { },
                settingsRepository: null));

        Assert.Same(thrown, ex); // błąd bazy, nie lokalizacji
    }

    [Fact]
    public async Task ThrowingFlush_DuringDatabaseFailure_DoesNotMaskDatabaseException()
    {
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, "any-flush.db"));
        var thrown = new InvalidOperationException("baza padła pierwsza");
        var status = new ThrowingFlushStatusLog(new InvalidOperationException("flush padł"));

        var caught = await CaptureAsync(() =>
            StartupMigrationCoordinator.RunAsyncForTests(
                db,
                status,
                () => Throw(thrown),
                getLanguage: () => null,
                prepareLocalization: language => new RecordingLocalization(language ?? "pl"),
                languageForFallback: "pl",
                onLocalizationReady: _ => { },
                settingsRepository: null));

        Assert.Same(thrown, caught); // błąd bazy, nie flushu
        Assert.True(status.FlushAttempted, "flush musi się odbyć best-effort przy awarii bazy");
    }

    [Fact]
    public async Task ThrowingPrepare_AfterSuccessfulDatabase_DoesNotFailStart()
    {
        var dbPath = Path.Combine(_tempDir.Path, "v1-prepare-ok.db");
        SeedAtVersion(dbPath, 1);
        await using var db = new DatabaseService(dbPath);
        var notified = false;

        // Żaden wyjątek: udany start nie może zamienić się w porażkę z powodu lokalizacji.
        await StartupMigrationCoordinator.RunAsync(
            db,
            new RecordingStatusLog(new List<string>()),
            new InMemorySettingsRepository(),
            getLanguage: () => "en",
            prepareLocalization: _ => throw new InvalidOperationException("lokalizacja padła"),
            languageForFallback: null,
            onLocalizationReady: _ => notified = true);

        Assert.False(notified); // UI dostało błąd tylko w logu, bez połowicznego serwisu
        Assert.Equal(Latest, GetUserVersion(db));
    }

    [Fact]
    public async Task ThrowingFlush_AfterSuccessfulDatabase_DoesNotFailStart()
    {
        var dbPath = Path.Combine(_tempDir.Path, "v1-flush-ok.db");
        SeedAtVersion(dbPath, 1);
        await using var db = new DatabaseService(dbPath);
        var status = new ThrowingFlushStatusLog(new InvalidOperationException("flush padł"));
        ILocalizationService? shared = null;

        await StartupMigrationCoordinator.RunAsync(
            db,
            status,
            new InMemorySettingsRepository(),
            getLanguage: () => "en",
            prepareLocalization: language => new RecordingLocalization(language ?? "pl"),
            languageForFallback: null,
            onLocalizationReady: localization => shared = localization);

        Assert.Equal("en", shared!.CurrentCulture); // serwis przekazany UI mimo awarii flushu
        Assert.True(status.FlushAttempted);
        Assert.Equal(Latest, GetUserVersion(db));
    }

    [Fact]
    public async Task ThrowingGetLanguage_AfterSuccessfulDatabase_UsesPolishDefaultAndContinues()
    {
        var dbPath = Path.Combine(_tempDir.Path, "v1-language-broken.db");
        SeedAtVersion(dbPath, 1);
        await using var db = new DatabaseService(dbPath);
        string? prepared = "nie wywołano";

        await StartupMigrationCoordinator.RunAsync(
            db,
            new RecordingStatusLog(new List<string>()),
            new InMemorySettingsRepository(),
            getLanguage: () => throw new InvalidOperationException("czytać się nie da"),
            prepareLocalization: language => { prepared = language; return new RecordingLocalization("pl"); },
            languageForFallback: "en",
            onLocalizationReady: _ => { });

        // Baza jest zdrowa, więc nieudany odczyt języka to nie awaria startu: zostaje polski domyślny.
        Assert.Null(prepared);
    }

    [Fact]
    public async Task ConcurrentWrites_DuringStart_AreNotLostOrDuplicated()
    {
        var dbPath = Path.Combine(_tempDir.Path, "v1-concurrent.db");
        SeedAtVersion(dbPath, 1);
        await using var db = new DatabaseService(dbPath);

        // Pisarz z innego wątku w trakcie startu: nic nie ginie, nic się nie dubluje. Kody pisarza są
        // spoza realnych migracji, by odróżnić je od wpisów samego startu.
        var status = new ThreadSafeStatusLog();
        var writer = Task.Run(() =>
        {
            for (var i = 0; i < 20; i++)
                status.Write(MigrationDiagnosticCodes.InfoPrefix + "Probe:" + i);
        });

        await StartupMigrationCoordinator.RunAsync(
            db,
            status,
            new InMemorySettingsRepository(),
            getLanguage: () => "en",
            prepareLocalization: _ => new RecordingLocalization("en"),
            languageForFallback: null,
            onLocalizationReady: _ => { });

        await writer;

        Assert.Single(status.Lines, l => l == MigrationDiagnosticCodes.MigrationStarted);
        for (var version = 2; version <= Latest; version++)
            Assert.Single(status.Lines, l => l == MigrationDiagnosticCodes.Succeeded(version));
        for (var i = 0; i < 20; i++)
            Assert.Single(status.Lines, l => l == MigrationDiagnosticCodes.InfoPrefix + "Probe:" + i);
        Assert.Equal(Latest + 20, status.Lines.Count); // start + v2..v24 + 20 wpisów pisarza
    }

    // --- atrapy -----------------------------------------------------------------------------

    private sealed class SeededSettingsRepository : InMemorySettingsRepository
    {
        public SeededSettingsRepository(string language)
            => SaveSettings(new UserSettings { Language = language });
    }

    private class RecordingStatusLog(List<string> events) : IMigrationStatusLog
    {
        private readonly object _gate = new();
        public List<string> Lines { get; } = new();
        public List<string> FlushCultures { get; } = new();

        public virtual void Write(string line)
        {
            lock (_gate)
            {
                Lines.Add(line);
                events.Add("write:" + line);
            }
        }

        public virtual void Flush(ILocalizationService localization)
        {
            lock (_gate)
            {
                FlushCultures.Add(localization.CurrentCulture);
                events.Add("flush");
            }
        }
    }

    private sealed class ThreadSafeStatusLog() : RecordingStatusLog(new List<string>());

    private sealed class ThrowingFlushStatusLog(Exception failure) : RecordingStatusLog(new List<string>())
    {
        public bool FlushAttempted { get; private set; }

        public override void Flush(ILocalizationService localization)
        {
            FlushAttempted = true;
            throw failure;
        }
    }

    /// <summary>
    /// Repozytorium, które rzuca i liczy każde wywołanie. Każdy odczyt przez
    /// <see cref="UserSettingsService"/> może tu trafić tylko po przypięciu – nie ma innego wejścia.
    /// </summary>
    private sealed class ThrowingSettingsRepository(string directory) : IUserSettingsRepository
    {
        private readonly string _watchPath = Path.Combine(directory, "pinned-watch");
        private readonly InvalidOperationException _failure = new("baza nie do naprawienia");

        public int LoadCalls { get; private set; }
        public int SaveCalls { get; private set; }

        /// <summary>Reads while the test's "already published" marker exists (pin would have happened).</summary>
        public bool LoadedAfterPublish { get; private set; }

        public UserSettings LoadSettings()
        {
            LoadCalls++;
            LoadedAfterPublish |= File.Exists(_watchPath);
            throw _failure;
        }

        public void SaveSettings(UserSettings settings)
        {
            SaveCalls++;
            throw _failure;
        }

        public void UpdateSetting(string columnName, object value) => throw _failure;

        public void UpdateSingleField(string column, object? value) => throw _failure;

        public void ClearCache() { }
    }

    private static Task Throw(Exception failure) => Task.FromException(failure);

    private sealed class RecordingLocalization : ILocalizationService
    {
        public RecordingLocalization(string culture) => CurrentCulture = culture;

        public string CurrentCulture { get; private set; }

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

        public string Get(string key) => key;

        public string GetFormatted(string key, params object[] args) => key;

        public void ChangeCulture(string culture) => CurrentCulture = culture;

        public bool IsCultureAvailable(string culture) => culture is "pl" or "en";

        public IEnumerable<string> GetAvailableCultures() => new[] { "pl", "en" };
    }

    /// <summary>Baza, na której bootstrap/migracje muszą zawieść (widok `mods` zamiast tabeli).</summary>
    private DatabaseService BrokenDatabase(string fileName)
    {
        var dbPath = Path.Combine(_tempDir.Path, fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        using (var seed = new SqliteConnection($"Data Source={dbPath}"))
        {
            seed.Open();
            using var cmd = seed.CreateCommand();
            cmd.CommandText = "CREATE VIEW mods AS SELECT 1 AS Id; PRAGMA user_version=1;";
            cmd.ExecuteNonQuery();
        }

        return new DatabaseService(dbPath);
    }

    private static void SeedAtVersion(string dbPath, int version)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        using var conn = new SqliteConnection($"Data Source={dbPath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $@"
            CREATE TABLE user_settings (id INTEGER PRIMARY KEY CHECK(id=1), mode TEXT NOT NULL DEFAULT '');
            INSERT INTO user_settings (id, mode) VALUES (1, 'steam');
            PRAGMA user_version={version};";
        cmd.ExecuteNonQuery();
    }

    private static async Task<Exception> CaptureAsync(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { return ex; }
        throw new Xunit.Sdk.XunitException("oczekiwano wyjątku");
    }

    private static long GetUserVersion(DatabaseService db)
    {
        using var cmd = db.GetConnection().CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return (long)cmd.ExecuteScalar()!;
    }
}
