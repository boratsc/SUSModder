using Microsoft.Data.Sqlite;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Tests.Support;
using static SUSModder.Core.Tests.Support.MigrationTestQueries;

namespace SUSModder.Core.Tests.Data;

/// <summary>
/// Komunikat sukcesu migracji („Migracja do vN zakończona pomyślnie”) wolno zgłosić wyłącznie
/// po udanym commicie i ustawieniu wersji (SUS-38/40). Testy używają wyłącznie tymczasowych baz.
/// </summary>
public class MigrationSuccessLoggingTests : IDisposable
{
    private readonly TempDirectory _tempDir = new();

    [Fact]
    public async Task SuccessLog_IsEmittedAfterCommitAndVersionWrite_ForEachVersion2To19()
    {
        var dbPath = Path.Combine(_tempDir.Path, "v1.db");
        SeedAtVersion(dbPath, 1);

        await using var db = new DatabaseService(dbPath);
        var success = new List<int>();
        var versionSeenAtLog = new Dictionary<int, int>();
        db.DiagnosticSink = line => ObserveSuccess(db, line, success, versionSeenAtLog);

        await db.InitializeAsync();

        // Dokładnie jedna linia sukcesu na każdą migrację v2–v19, w kolejności wykonania.
        Assert.Equal(Enumerable.Range(2, 18), success);
        // W chwili logu wersja w bazie była już ustawiona i równa wersji z komunikatu.
        Assert.Equal(18, versionSeenAtLog.Count);
        foreach (var (reported, observed) in versionSeenAtLog)
            Assert.Equal(reported, observed);

        Assert.Equal(24, GetUserVersion(db));
    }

    [Fact]
    public async Task SuccessLog_IsNotEmitted_ForVersion20To24()
    {
        var dbPath = Path.Combine(_tempDir.Path, "v19.db");
        SeedAtVersion(dbPath, 19);

        await using var db = new DatabaseService(dbPath);
        var lines = new List<string>();
        db.DiagnosticSink = lines.Add;

        await db.InitializeAsync();

        Assert.Empty(lines.Select(ParseSuccessVersion).Where(v => v is not null)); // v20–v24 milczą
        Assert.Equal(24, GetUserVersion(db));
        Assert.True(ColumnExists(db, "mod_instances", "repair_paused_origin"));
    }

    [Fact]
    public async Task FailingBody_RollsBack_AndEmitsNoSuccess()
    {
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, "body.db"));
        await db.InitializeAsync();
        var versionBefore = GetUserVersion(db);

        var lines = new List<string>();
        db.DiagnosticSink = lines.Add;

        var ex = Assert.Throws<InvalidOperationException>(() =>
            RunProbeMigration(db,
                (conn, tx, cmd) =>
                {
                    cmd.CommandText = "ALTER TABLE user_settings ADD COLUMN migration_probe TEXT;";
                    cmd.ExecuteNonQuery();
                    throw new InvalidOperationException("body failure");
                },
                logFailure: true));

        Assert.Equal("body failure", ex.Message);
        Assert.Contains(lines, l => l.Contains("BŁĄD migracji do v25", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => ParseSuccessVersion(l) is not null);
        Assert.Equal(versionBefore, GetUserVersion(db));
        Assert.False(ColumnExists(db, "user_settings", "migration_probe")); // rollback zachował stan

        // Numer migracji w metadanych (SUS-40); ten sam obiekt i typ wyjątku, bez czytania go z logu.
        Assert.False(MigrationFailureInfo.TryGetVersion(ex, out _)); // v25 poza udokumentowanym zakresem
    }

    [Fact]
    public async Task FailingBodyWithinRange_MarksExceptionDataWithVersion()
    {
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, "body-v10.db"));
        await db.InitializeAsync();
        var versionBefore = GetUserVersion(db);
        db.DiagnosticSink = _ => { };

        var ex = Assert.Throws<InvalidOperationException>(() =>
            db.RunMigrationForTests(db.GetConnection(), version: 10, entryVersion: 0,
                (_, _, _) => throw new InvalidOperationException("body v10")));

        Assert.Equal("body v10", ex.Message); // oryginalny wyjątek/typ zachowany
        Assert.True(MigrationFailureInfo.TryGetVersion(ex, out var marked));
        Assert.Equal(10, marked);
        Assert.Equal(versionBefore, GetUserVersion(db));
    }

    [Fact]
    public async Task FailingBodyForVersion20To24_MarksExceptionDataWithVersion()
    {
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, "body-v23.db"));
        await db.InitializeAsync();
        var lines = new List<string>();
        db.DiagnosticSink = lines.Add;

        var ex = Assert.Throws<InvalidOperationException>(() =>
            db.RunMigrationForTests(db.GetConnection(), version: 23, entryVersion: 0,
                (_, _, _) => throw new InvalidOperationException("body v23"),
                logFailure: false));

        // Blok v20+ (bez logu) nadal przekazuje numer – tylko jako metadana.
        Assert.Equal("body v23", ex.Message);
        Assert.True(MigrationFailureInfo.TryGetVersion(ex, out var marked));
        Assert.Equal(23, marked);
        Assert.Empty(lines);
    }

    [Fact]
    public async Task DeferredForeignKeyViolation_FailsCommit_RollsBackWithoutSuccessLog()
    {
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, "commit-failure.db"));
        await db.InitializeAsync();
        var conn = db.GetConnection();
        using (var setup = conn.CreateCommand())
        {
            setup.CommandText = "PRAGMA foreign_keys=ON; CREATE TABLE probe_parent(id INTEGER PRIMARY KEY); CREATE TABLE probe_child(parent_id INTEGER REFERENCES probe_parent(id) DEFERRABLE INITIALLY DEFERRED);";
            setup.ExecuteNonQuery();
        }
        var versionBefore = GetUserVersion(db);
        var lines = new List<string>();
        db.DiagnosticSink = lines.Add;
        var bodyCompleted = false;

        Assert.Throws<SqliteException>(() => RunProbeMigration(db, (_, _, cmd) =>
        {
            cmd.CommandText = "INSERT INTO probe_child(parent_id) VALUES (123);";
            cmd.ExecuteNonQuery();
            bodyCompleted = true;
        }));

        Assert.True(bodyCompleted);
        Assert.DoesNotContain(lines, l => ParseSuccessVersion(l) is not null);
        Assert.Equal(versionBefore, GetUserVersion(db));
        using var check = conn.CreateCommand();
        check.CommandText = "SELECT COUNT(*) FROM probe_child;";
        Assert.Equal(0L, (long)check.ExecuteScalar()!);
    }

    [Fact]
    public async Task DeferredForeignKeyViolation_UsesDocumentedKeyAndKnownRange()
    {
        // Ten sam scenariusz co wyżej, ale na wersji w udokumentowanym zakresie – weryfikacja
        // klucza/int w Exception.Data oraz tego, że commit FK nadal rzuca SqliteException (bez opakowań).
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, "commit-v12.db"));
        await db.InitializeAsync();
        var conn = db.GetConnection();
        using (var setup = conn.CreateCommand())
        {
            setup.CommandText = "PRAGMA foreign_keys=ON; CREATE TABLE probe_parent(id INTEGER PRIMARY KEY); CREATE TABLE probe_child(parent_id INTEGER REFERENCES probe_parent(id) DEFERRABLE INITIALLY DEFERRED);";
            setup.ExecuteNonQuery();
        }
        db.DiagnosticSink = _ => { };

        SqliteException? captured = null;
        try
        {
            db.RunMigrationForTests(conn, version: 12, entryVersion: 0, (_, _, cmd) =>
            {
                cmd.CommandText = "INSERT INTO probe_child(parent_id) VALUES (123);";
                cmd.ExecuteNonQuery();
            });
        }
        catch (SqliteException e) { captured = e; }

        Assert.NotNull(captured);
        Assert.True(MigrationFailureInfo.TryGetVersion(captured, out var marked));
        Assert.Equal(12, marked);
        Assert.Equal(12, (int)captured!.Data[MigrationFailureInfo.ExceptionDataKey]!);
    }

    [Fact]
    public async Task FailureAfterVersionWrite_EmitsNoSuccess()
    {
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, "postversion.db"));
        await db.InitializeAsync();

        var success = new List<int>();
        db.DiagnosticSink = line => ObserveSuccess(db, line, success, null);
        db.AfterVersionWritten = _ => throw new InvalidOperationException("failure after version write");

        var ex = Assert.Throws<InvalidOperationException>(() =>
            RunProbeMigration(db, (conn, tx, cmd) =>
            {
                cmd.CommandText = "SELECT 1;";
                cmd.ExecuteScalar();
            }));

        // Awaria już po ustawieniu wersji: komunikat sukcesu nie może się pojawić
        // (zgodnie z oryginalną kolejnością: wersja → log sukcesu, bez wcześniejszego logu).
        Assert.Equal("failure after version write", ex.Message);
        Assert.Empty(success);
    }

    [Fact]
    public async Task SetUserVersionStepFailure_AfterCommittedBody_PropagatesWithoutSuccess()
    {
        // Uwaga: to szew symulujący błąd samego kroku SetUserVersion (delegat rzucający),
        // a nie rzeczywistą awarię systemu plików. Body i commit zachodzą naprawdę;
        // weryfikujemy, że trwały wiersz przetrwał, a wersja pozostała poprzednia.
        var dbPath = Path.Combine(_tempDir.Path, "setversion-failure.db");
        using (var seed = new SqliteConnection($"Data Source={dbPath}"))
        {
            seed.Open();
            using var cmd = seed.CreateCommand();
            cmd.CommandText = @"
                CREATE TABLE probe_items (id INTEGER PRIMARY KEY, name TEXT NOT NULL);
                PRAGMA user_version=3;";
            cmd.ExecuteNonQuery();
        }

        await using var db = new DatabaseService(dbPath);
        var versionBefore = GetUserVersion(db); // odczyt tuż przed migracją
        Assert.Equal(3, versionBefore);

        var success = new List<int>();
        db.DiagnosticSink = line => ObserveSuccess(db, line, success, null);
        db.SetUserVersionOverride = (_, _) => throw new InvalidOperationException("set user_version failure");
        var bodyCompleted = false;

        var ex = Assert.Throws<InvalidOperationException>(() =>
            RunProbeMigration(db, (_, _, cmd) =>
            {
                cmd.CommandText = "INSERT INTO probe_items (id, name) VALUES (1, 'kept');";
                cmd.ExecuteNonQuery();
                bodyCompleted = true;
            }));

        // Body i commit faktycznie zaszły – wiersz jest widoczny po wyjątku.
        Assert.True(bodyCompleted);
        using (var check = db.GetConnection().CreateCommand())
        {
            check.CommandText = "SELECT name FROM probe_items WHERE id = 1;";
            Assert.Equal("kept", (string?)check.ExecuteScalar());
        }

        // Wersja pozostała poprzednia (SetUserVersion nie zadziałał), wyjątek propagowany, brak sukcesu.
        Assert.Equal("set user_version failure", ex.Message);
        Assert.Equal(versionBefore, GetUserVersion(db));
        Assert.Empty(success);

        await db.DisposeAsync();
        using var reopened = new SqliteConnection($"Data Source={dbPath}");
        reopened.Open();
        using var persisted = reopened.CreateCommand();
        persisted.CommandText = "SELECT name FROM probe_items WHERE id = 1;";
        Assert.Equal("kept", (string?)persisted.ExecuteScalar());
        persisted.CommandText = "PRAGMA user_version;";
        Assert.Equal((long)versionBefore, (long)persisted.ExecuteScalar()!);
    }

    [Fact]
    public async Task FailingBody_WithSilencedFailureLog_StillEmitsNoSuccess()
    {
        var dbPath = Path.Combine(_tempDir.Path, "v19-failing.db");
        SeedAtVersion(dbPath, 19);
        await using var db = new DatabaseService(dbPath);
        await db.InitializeAsync();
        var versionBefore = GetUserVersion(db);

        var lines = new List<string>();
        db.DiagnosticSink = lines.Add;

        Assert.Throws<InvalidOperationException>(() =>
            RunProbeMigration(db,
                (conn, tx, cmd) => throw new InvalidOperationException("silent failure"),
                logFailure: false));

        // logFailure:false (jak bloki v20+) wycisza też sukces – brak jakiejkolwiek linii migracji.
        Assert.Empty(lines);
        Assert.Equal(versionBefore, GetUserVersion(db));
    }

    [Fact]
    public async Task ThrowingSink_OnBodyFailure_KeepsOriginalExceptionRollsBackAndVersion()
    {
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, "sink-error.db"));
        await db.InitializeAsync();
        var versionBefore = GetUserVersion(db);

        db.DiagnosticSink = _ => throw new InvalidOperationException("sink failure");

        var ex = Assert.Throws<InvalidOperationException>(() =>
            RunProbeMigration(db,
                (conn, tx, cmd) =>
                {
                    cmd.CommandText = "ALTER TABLE user_settings ADD COLUMN migration_probe TEXT;";
                    cmd.ExecuteNonQuery();
                    throw new InvalidOperationException("body failure");
                },
                logFailure: true));

        // Wyjątek odbiorcy diagnostyki nie maskuje pierwotnego wyjątku body; rollback wykonany.
        Assert.Equal("body failure", ex.Message);
        Assert.Equal(versionBefore, GetUserVersion(db));
        Assert.False(ColumnExists(db, "user_settings", "migration_probe"));
    }

    [Fact]
    public async Task ThrowingSink_OnSuccess_DoesNotFailMigration_DataAndVersionCommitted()
    {
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, "sink-success.db"));
        await db.InitializeAsync();

        db.DiagnosticSink = _ => throw new InvalidOperationException("sink failure");

        // Brak wyjątku: wyjątek odbiorcy diagnostyki po commicie nie zmienia wyniku migracji.
        RunProbeMigration(db, (conn, tx, cmd) =>
        {
            cmd.CommandText = "CREATE TABLE migration_probe (id INTEGER PRIMARY KEY);";
            cmd.ExecuteNonQuery();
        });

        Assert.Equal(25, GetUserVersion(db));
        Assert.True(TableExists(db, "migration_probe"));
    }

    [Fact]
    public async Task BootstrapCollision_MarksBootstrapWithoutNumberedMigration()
    {
        // Istniejąca (nie nowa) baza z obiektem `mods` o tej samej nazwie, ale innym typie
        // (widok zamiast tabeli). CreateAllTables robi CREATE ... IF NOT EXISTS i nie nadpisze
        // istniejącego obiektu, ale `CREATE INDEX ... ON mods(...)` runie -> prawdziwa awaria
        // bootstrapu schematu (SUS-40), a nie migracji numerowanej.
        var dbPath = Path.Combine(_tempDir.Path, "bootstrap-collision.db");
        SeedAtVersion(dbPath, 1);
        using (var seed = new SqliteConnection($"Data Source={dbPath}"))
        {
            seed.Open();
            using var cmd = seed.CreateCommand();
            cmd.CommandText = "CREATE VIEW mods AS SELECT 1 AS Id;";
            cmd.ExecuteNonQuery();
        }

        await using var db = new DatabaseService(dbPath);
        var lines = new List<string>();
        db.DiagnosticSink = lines.Add;

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => db.InitializeAsync());

        Assert.True(MigrationFailureInfo.IsBootstrapFailure(ex));
        Assert.False(MigrationFailureInfo.TryGetVersion(ex, out _)); // bez mylącego numeru v1
        Assert.DoesNotContain(lines, l => ParseSuccessVersion(l) is not null);
    }

    [Fact]
    public async Task RealSink_ReceivesExactlySuccessStatusPerMigration_AfterVersionCommitted()
    {
        var dbPath = Path.Combine(_tempDir.Path, "v1-sink.db");
        SeedAtVersion(dbPath, 1);

        var sink = new RecordingDiagnosticsOutput();
        await using var db = new DatabaseService(dbPath);

        await db.InitializeAsync(sink);

        // Start + po jednej bezpiecznej linii sukcesu na migrację v2–v24; wersja ustawiona w chwili logu.
        Assert.Equal(MigrationDiagnosticCodes.MigrationStarted, sink.Lines[0]);
        Assert.Equal(Enumerable.Range(2, 23).Select(MigrationDiagnosticCodes.Succeeded), sink.Lines.Skip(1));
        Assert.Equal(24, GetUserVersion(db));
    }

    [Fact]
    public async Task RealSink_FailureLineHasCodeAndBoundedVersion_WithoutSecretOrPath()
    {
        var dbPath = Path.Combine(_tempDir.Path, "v1-sink-failure.db");
        SeedAtVersion(dbPath, 1);

        var captured = new List<string>();
        var captureSink = new CaptureDiagnosticsOutput(captured);
        await using var db = new DatabaseService(dbPath);
        await db.InitializeAsync(captureSink);
        captured.Clear(); // start mógł już coś zgłosić; liczy się sam wywołany krok migracji

        var inheritedLines = new List<string>();
        db.DiagnosticSink = inheritedLines.Add;
        db.SetUserVersionOverride = (_, _) => throw new InvalidOperationException(
            @"secret-token-123 forbidden path C:\Users\priv\appdata");

        var ex = Assert.Throws<InvalidOperationException>(() =>
            db.RunMigrationForTests(db.GetConnection(), version: 10, entryVersion: 0, (_, _, _) => { }));

        Assert.True(MigrationFailureInfo.TryGetVersion(ex, out var marked));
        Assert.Equal(10, marked);
        var status = Assert.Single(captured);
        Assert.Equal(MigrationDiagnosticCodes.Failed(10), status);
        Assert.StartsWith(MigrationDiagnosticCodes.ErrorPrefix, status); // poziom błędu dla adaptera
        Assert.DoesNotContain("secret-token-123", status, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("priv", status, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("appdata", status, StringComparison.OrdinalIgnoreCase);
        // Istniejący (dziedziczony) log błędu nadal niesie szczegóły – to nie zmiana, tylko kontrola nośnika.
        Assert.Contains(inheritedLines, l => l.Contains("secret-token-123", StringComparison.Ordinal));
    }

    // Neutralny tekst błędu (SUS-40): rollback jest best-effort, a SetUserVersion może zawieść już po
    // trwałym commicie body. Komunikat nie może obiecywać przywrócenia stanu ani dostępności error.log.
    // Teksty pochodzą z zasobów aplikacji (pl/en.json), nie z kodu Core.
    [Theory]
    [InlineData("pl")]
    [InlineData("en")]
    public void FailedText_IsNeutral_NoRollbackOrErrorLogPromise(string culture)
    {
        var text = string.Format(LocalizedValues.Get(culture, "DatabaseUpdate.Failed"), 12);

        // Numer wersji pozostaje na stałe w komunikacie.
        Assert.Contains(culture == "en" ? "version 12" : "wersji 12", text);
        AssertNeutral(text);
    }

    [Theory]
    [InlineData("pl")]
    [InlineData("en")]
    public void BootstrapFailedText_IsNeutral_NoRollbackOrErrorLogPromise(string culture)
        => AssertNeutral(LocalizedValues.Get(culture, "DatabaseUpdate.BootstrapFailed"));

    [Fact]
    public async Task NewDatabasePath_SetUserVersionOverride_IsNotConsulted_ReportsNoFailureStatus()
    {
        // Rzeczywisty przepływ InitializeAsync (kolejność z HEAD, bez narzucania innej): GetConnection
        // jest pierwszy, a ReadWriteCreate tworzy plik, więc kontrola "nowa baza" widzi istniejący
        // (pusty) plik i wybiera gałąź bootstrapu nowej bazy. Ta gałąź woła prywatne SetUserVersion
        // bezpośrednio – szew SetUserVersionOverride (używany przez RunMigration) NIE jest tu wołany.
        // Test opisuje to zachowanie i chroni kontrakt statusu: brak fałszywego statusu przy sukcesie.
        var dbPath = Path.Combine(_tempDir.Path, "bootstrap-fail.db");
        var sink = new RecordingDiagnosticsOutput();
        await using var db = new DatabaseService(dbPath);
        db.SetUserVersionOverride = (_, _) => throw new InvalidOperationException("set user_version failure");

        await db.InitializeAsync(sink);

        // Nowa baza ma pełny schemat i wersję Latest – bez linii błędu (statusu błędu nie ma).
        Assert.Equal(24, GetUserVersion(db));
        Assert.True(TableExists(db, "user_settings"));
        Assert.DoesNotContain(sink.Lines,
            l => l.StartsWith(MigrationDiagnosticCodes.ErrorPrefix, StringComparison.Ordinal));

        // Neutralność komunikatów błędu niezależnie od języka – bez obietnic rollbacku / error.log.
        AssertNeutral(LocalizedValues.Get("pl", "DatabaseUpdate.BootstrapFailed"));
        AssertNeutral(LocalizedValues.Get("en", "DatabaseUpdate.BootstrapFailed"));
    }

    [Theory]
    [InlineData(20)]
    [InlineData(23)]
    [InlineData(24)]
    public async Task RealSink_EarlyReturnRange_StillReportsVersionedSuccess(int version)
    {
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, $"sink-v{version}.db"));
        await db.InitializeAsync();
        var sink = new RecordingDiagnosticsOutput();
        db.SetMigrationDiagnosticsForTests(sink);

        RunProbeMigration(db, version, (_, _, cmd) =>
        {
            cmd.CommandText = "SELECT 1;";
            cmd.ExecuteScalar();
        }, logFailure: false);

        Assert.Equal(MigrationDiagnosticCodes.Succeeded(version), Assert.Single(sink.Lines));
    }

    [Fact]
    public async Task RealSink_ThrowingSinkDoesNotMaskBodyFailure_OrBlockRollback()
    {
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, "sink-throws.db"));
        await db.InitializeAsync();
        var versionBefore = GetUserVersion(db);
        db.SetMigrationDiagnosticsForTests(new ThrowingDiagnosticsOutput());
        db.DiagnosticSink = _ => throw new InvalidOperationException("legacy sink failure");

        var ex = Assert.Throws<InvalidOperationException>(() =>
            RunProbeMigration(db, 10, (_, _, cmd) =>
            {
                cmd.CommandText = "ALTER TABLE user_settings ADD COLUMN migration_probe TEXT;";
                cmd.ExecuteNonQuery();
                throw new InvalidOperationException("body failure");
            }));

        Assert.Equal("body failure", ex.Message); // oryginał, nie wyjątek sinka
        Assert.Equal(versionBefore, GetUserVersion(db));
        Assert.False(ColumnExists(db, "user_settings", "migration_probe")); // rollback wykonany
    }

    [Fact]
    public async Task RealSink_ThrowingSinkOnSuccess_DoesNotFailMigration_DataCommitted()
    {
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, "sink-throws-ok.db"));
        await db.InitializeAsync();
        db.SetMigrationDiagnosticsForTests(new ThrowingDiagnosticsOutput());

        RunProbeMigration(db, version: 10, (_, _, cmd) =>
        {
            cmd.CommandText = "CREATE TABLE migration_probe (id INTEGER PRIMARY KEY);";
            cmd.ExecuteNonQuery();
        });

        Assert.Equal(10, GetUserVersion(db));
        Assert.True(TableExists(db, "migration_probe"));
    }

    [Fact]
    public void RealSink_Construction_KeepsPublicParameterlessAndTestSeams()
    {
        // Bez wywołania konstruktora bezparametrowego: robi on folder w %APPDATA% (test nie może
        // tworzyć produkcyjnej bazy). Sprawdzamy samo istnienie publicznego podpisu.
        Assert.NotNull(typeof(DatabaseService).GetConstructor(Type.EmptyTypes));
        using var db = new DatabaseService(Path.Combine(_tempDir.Path, "ctor.db"), sink: null);
        Assert.IsType<DatabaseService>(db);
    }

    [Fact]
    public async Task CurrentDatabase_EmitsNoMigrationStatus_ForCurrentVersion()
    {
        // W2: baza już w Latest nie ma nic do zmigrowania – żadnego statusu (start/OK/BŁĄD).
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, "current.db"));
        await db.InitializeAsync();
        Assert.Equal(24, GetUserVersion(db));

        var sink = new RecordingDiagnosticsOutput();
        db.SetMigrationDiagnosticsForTests(sink);
        await db.InitializeAsync(); // druga inicjalizacja bieżącej bazy

        Assert.Empty(sink.Lines);
    }

    [Fact]
    public async Task PendingMigration_EmitsStartThenVersionedSuccess_ForOutdatedDatabase()
    {
        var dbPath = Path.Combine(_tempDir.Path, "v23-start.db");
        SeedAtVersion(dbPath, 23);
        var sink = new RecordingDiagnosticsOutput();
        await using var db = new DatabaseService(dbPath);

        await db.InitializeAsync(sink);

        Assert.Equal(24, GetUserVersion(db));
        // Start (bez wersji) + dokładnie jedna linia sukcesu v24 – protokół stały, niezależny od języka.
        Assert.Equal(2, sink.Lines.Count);
        Assert.StartsWith(MigrationDiagnosticCodes.InfoPrefix, sink.Lines[0]);
        Assert.DoesNotContain(":", sink.Lines[0]); // start nie niesie wersji
        Assert.Equal(MigrationDiagnosticCodes.Succeeded(24), sink.Lines[1]);
    }

    private sealed class ThrowingDiagnosticsOutput : IDiagnosticsOutput
    {
        public void Write(string line) => throw new InvalidOperationException("diagnostics failure");
    }

    private sealed class CaptureDiagnosticsOutput : IDiagnosticsOutput
    {
        private readonly List<string> _lines;
        public CaptureDiagnosticsOutput(List<string> lines) => _lines = lines;
        public void Write(string line) => _lines.Add(line);
    }

    public void Dispose() => _tempDir.Dispose();

    private static void RunProbeMigration(
        DatabaseService db,
        int version,
        Action<SqliteConnection, SqliteTransaction, SqliteCommand> body,
        bool logFailure = true)
        => db.RunMigrationForTests(db.GetConnection(), version, entryVersion: 0, body, logFailure);

    private static void RunProbeMigration(
        DatabaseService db,
        Action<SqliteConnection, SqliteTransaction, SqliteCommand> body,
        bool logFailure = true)
        => RunProbeMigration(db, version: 25, body, logFailure);

    private static void AssertNeutral(string text)
    {
        foreach (var forbidden in new[]
                 {
                     "error.log", "przywrócono", "restored", "Przywrócono",
                     "Rollback", "rollback", "rolled back", "wycofano", "cofnięto", "Undone"
                 })
            Assert.DoesNotContain(forbidden, text);
    }

    private static void ObserveSuccess(
        DatabaseService db,
        string line,
        List<int> success,
        Dictionary<int, int>? versionSeenAtLog)
    {
        if (ParseSuccessVersion(line) is not int reported)
            return;
        success.Add(reported);
        versionSeenAtLog?.Add(reported, GetUserVersion(db)); // odczyt tuż po logu
    }

    private static int? ParseSuccessVersion(string line)
    {
        const string prefix = "[DatabaseService] Migracja do v";
        const string suffix = " zakończona pomyślnie.";
        if (!line.StartsWith(prefix, StringComparison.Ordinal) || !line.EndsWith(suffix, StringComparison.Ordinal))
            return null;
        return int.TryParse(line[prefix.Length..^suffix.Length], out var v) ? v : null;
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
}
