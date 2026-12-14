using SUSModder.Core.Data;
using SUSModder.Core.Tests.Support;
using Xunit;
using static SUSModder.Core.Tests.Support.MigrationTestQueries;

namespace SUSModder.Core.Tests.Data;

/// <summary>
/// Faktyczny strumień pierwszego startu i bazy v0 (SUS-40). Pierwszy start bierze gałąź bootstrapu
/// nowej bazy (GetConnection tworzy pusty plik przed kontrolą), więc RUN umiera tylko przy v0.
/// Migracje uruchamiają się, mimo że bootstrap ustawił Latest, bo decyzja używa wejściowego v0.
/// </summary>
public class FirstStartMigrationStreamTests : IDisposable
{
    private readonly TempDirectory _tempDir = new();

    [Fact]
    public async Task TrulyFirstStart_LeavesVersionLatest_AndEmitsNoErrorStatus()
    {
        var sink = new RecordingDiagnosticsOutput();
        await using var db = new DatabaseService(Path.Combine(_tempDir.Path, "first-start.db"), sink);

        // InitializeAsync() bez argumentu nadpisałby odbiornik z konstruktora wartością null.
        await db.InitializeAsync(sink);

        Assert.Equal(DatabaseService.LatestSchemaVersion, GetUserVersion(db));
        Assert.True(TableExists(db, "mod_instances"));
        // Uwaga: HEAD rzeczywiście emituje start + sukcesy (widać poniżej) – nie traktować jako błędów.
        Assert.DoesNotContain(sink.Lines, l => l.StartsWith(MigrationDiagnosticCodes.ErrorPrefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task VersionZero_PendingFromEntryVersion_RunsMigrationsDespiteBootstrapSettingLatest()
    {
        // Faktyczny stan po przerwaniu pierwszego startu: sprawdzone tabele i wersja v0.
        var dbPath = Path.Combine(_tempDir.Path, "v0.db");
        SeedAtVersion(dbPath, 0);
        var sink = new RecordingDiagnosticsOutput();
        await using var db = new DatabaseService(dbPath);

        await db.InitializeAsync(sink);

        // Bootstrap (current < 1) podnosi wersję do Latest i loguje sukces v24; migracje wciąż
        // wykonują się, bo RunMigration używa currentVersion odczytanej PRZED bootstrapem.
        Assert.Equal(DatabaseService.LatestSchemaVersion, GetUserVersion(db));
        Assert.True(ColumnExists(db, "mod_instances", "repair_paused_origin"));
        Assert.Equal(MigrationDiagnosticCodes.MigrationStarted, sink.Lines[0]);
        Assert.Equal(Enumerable.Range(2, 23).Select(MigrationDiagnosticCodes.Succeeded), sink.Lines.Skip(1));
    }

    public void Dispose() => _tempDir.Dispose();

    private static void SeedAtVersion(string dbPath, int version)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $@"
            CREATE TABLE user_settings (id INTEGER PRIMARY KEY CHECK(id=1), mode TEXT NOT NULL DEFAULT '');
            INSERT INTO user_settings (id, mode) VALUES (1, 'steam');
            PRAGMA user_version={version};";
        cmd.ExecuteNonQuery();
    }
}
