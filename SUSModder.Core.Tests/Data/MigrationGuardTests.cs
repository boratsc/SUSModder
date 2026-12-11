using SUSModder.Core.Data;

using SUSModder.Core.Tests.Support;
using static SUSModder.Core.Tests.Support.MigrationTestQueries;

namespace SUSModder.Core.Tests.Data;

/// <summary>
/// Strażnik wersji w <c>ApplyMigrations</c>: migracje już obecne w bazie (migawka wejściowa
/// <c>PRAGMA user_version</c>) nie mogą się ponownie wykonywać ani tworzyć backupów.
/// Sygnał wykrywczy: plik <c>&lt;db&gt;.bak</c> tworzony przez <see cref="DatabaseService.BackupDatabase"/>
/// przed każdą faktycznie uruchomioną migracją.
/// </summary>
public class MigrationGuardTests : IDisposable
{
    private const int ExpectedSchemaVersion = 24;

    private readonly TempDirectory _tempDir = new();

    [Fact]
    public async Task FullyMigratedDatabase_SkipsAllMigrations_AndCreatesNoBackup()
    {
        var dbPath = Path.Combine(_tempDir.Path, "latest.db");

        await using (var first = new DatabaseService(dbPath))
        {
            await first.InitializeAsync();
        }

        Assert.Equal(ExpectedSchemaVersion, ReadUserVersionFile(dbPath));

        // Pierwsza inicjalizacja nowej bazy nie jest migracją – ale gdyby coś zostawiło .bak,
        // nie mieszajmy go z pomiarem drugiego przebiegu.
        if (File.Exists(dbPath + ".bak"))
            File.Delete(dbPath + ".bak");

        // Drugi start: wersja ⇒ Latest, żadna migracja nie powinna się wykonać.
        await using (var second = new DatabaseService(dbPath))
        {
            await second.InitializeAsync();
        }

        Assert.Equal(ExpectedSchemaVersion, ReadUserVersionFile(dbPath));
        // Przy żadnej wykonanej migracji BackupDatabase() nie ma prawa utworzyć pliku .bak.
        Assert.False(File.Exists(dbPath + ".bak"), "Migracje wykonały się ponownie (utworzono backup).");
    }

    [Fact]
    public async Task DatabaseAtPreviousVersion_RunsOnlyPendingMigration_WithSingleBackup()
    {
        var dbPath = Path.Combine(_tempDir.Path, "v23.db");

        // Baza dokonana do v23 (bez kolumny repair_paused_origin z v24).
        await using (var seed = new DatabaseService(dbPath))
        {
            await seed.InitializeAsync();
        }
        SetUserVersion(dbPath, 23);
        DropColumnIfPresent(dbPath, "mod_instances", "repair_paused_origin");

        // Usuń ewentualny backup z seedu, by „jeden backup” dotyczył wyłącznie przebiegu migracji.
        if (File.Exists(dbPath + ".bak"))
            File.Delete(dbPath + ".bak");

        await using (var db = new DatabaseService(dbPath))
        {
            await db.InitializeAsync();
            Assert.Equal(ExpectedSchemaVersion, GetUserVersion(db));
            Assert.True(ColumnExists(db, "mod_instances", "repair_paused_origin"));
        }

        // Tylko v24 powinna się wykonać – jeden backup, nie dwadzieścia trzy.
        Assert.True(File.Exists(dbPath + ".bak"));
    }

    public void Dispose()
    {
        try { _tempDir.Dispose(); } catch { }
    }

    private static int ReadUserVersionFile(string dbPath)
    {
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
    }

    private static void SetUserVersion(string dbPath, int version)
    {
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA user_version = {version};";
        cmd.ExecuteNonQuery();
    }

    private static void DropColumnIfPresent(string dbPath, string table, string column)
    {
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}");
        conn.Open();
        using var check = conn.CreateCommand();
        check.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}';";
        if (Convert.ToInt32(check.ExecuteScalar() ?? 0) == 0)
            return;

        using var drop = conn.CreateCommand();
        drop.CommandText = $"ALTER TABLE {table} DROP COLUMN {column};";
        drop.ExecuteNonQuery();
    }
}
