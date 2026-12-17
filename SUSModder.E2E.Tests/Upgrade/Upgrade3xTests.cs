using Microsoft.Data.Sqlite;
using SUSModder.Core.Data;
using SUSModder.Core.Services;

namespace SUSModder.E2E.Tests.Upgrade;

/// <summary>
/// SUS-48: aktualizacja z 3.x. Baza w Fixtures/susmodder-3.1.5.db została zapisana przez prawdziwy kod Core z
/// wydania v3.1.5 (schemat v18, generator: SKRYPTY/Test/gen-3x-fixture), z ustawieniami, modami, dwiema instancjami
/// (ręczna i z paczki), DLL, konfiguracją i ulubionymi. Test uruchamia na niej PRAWDZIWĄ inicjalizację 4.x
/// (migracje v18 -> bieżąca) i sprawdza, że żadne dane użytkownika nie giną.
/// Na izolowanej VM (SUSMODDER_E2E_ISOLATED_VM=1) baza ląduje w prawdziwym %APPDATA%\SUSModder przez domyślny
/// konstruktor DatabaseService, tak jak robi to aplikacja; poza VM tylko w katalogu tymczasowym.
/// </summary>
public sealed class Upgrade3xTests : IDisposable
{
    private const string FirstId = "11111111-1111-1111-1111-111111111111";
    private const string PackId = "22222222-2222-2222-2222-222222222222";

    private static readonly bool Isolated = Environment.GetEnvironmentVariable("SUSMODDER_E2E_ISOLATED_VM") == "1";

    private readonly string _dir = Isolated
        ? UserSettingsService.GetAppDataFolder()
        : Path.Combine(Path.GetTempPath(), "susmodder-upgrade3x-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (!Isolated)
        {
            if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
            return;
        }
        // Prawdziwy %APPDATA% izolowanej VM: sprzątamy tylko pliki bazy, które sami tu położyliśmy.
        foreach (var name in new[] { "susmodder.db", "susmodder.db-wal", "susmodder.db-shm", "susmodder.db.bak", ".sqlite-migrated" })
            File.Delete(Path.Combine(_dir, name));
    }

    private string PlaceFixture()
    {
        var dbPath = Path.Combine(_dir, "susmodder.db");
        Directory.CreateDirectory(_dir);
        // Na VM nie nadpisujemy cudzych danych: oczekujemy czystego profilu (po rollbacku do clean-baseline).
        Assert.False(File.Exists(dbPath), $"Profil nie jest czysty, odmowa nadpisania: {dbPath}");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Upgrade", "Fixtures", "susmodder-3.1.5.db"), dbPath);
        return dbPath;
    }

    private DatabaseService Open(string dbPath) => Isolated ? new DatabaseService() : new DatabaseService(dbPath);

    private static long UserVersion(DatabaseService db)
    {
        using var cmd = db.GetConnection().CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return (long)cmd.ExecuteScalar()!;
    }

    [Fact]
    public async Task Fixture_IsReallyV18()
    {
        var dbPath = PlaceFixture();
        using var conn = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        Assert.Equal(18L, (long)cmd.ExecuteScalar()!);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Upgrade_V18To4x_MigratesAndKeepsAllUserData()
    {
        var dbPath = PlaceFixture();
        var status = new E2EDiagnosticsOutput();

        await using (var db = Open(dbPath))
        {
            await db.InitializeAsync(status);
            Assert.Equal((long)DatabaseService.LatestSchemaVersion, UserVersion(db));
            Assert.DoesNotContain(status.Lines, l => l.StartsWith(MigrationDiagnosticCodes.ErrorPrefix, StringComparison.Ordinal));
            Assert.Contains(status.Lines, l => l == MigrationDiagnosticCodes.Succeeded(DatabaseService.LatestSchemaVersion));

            using var check = db.GetConnection().CreateCommand();
            check.CommandText = "PRAGMA integrity_check;";
            Assert.Equal("ok", (string)check.ExecuteScalar()!);

            AssertUserData(db);
        }

        // Drugi start (już zmigrowana baza): bez ponownej migracji, dane bez zmian.
        var second = new E2EDiagnosticsOutput();
        await using (var db = Open(dbPath))
        {
            await db.InitializeAsync(second);
            Assert.Equal((long)DatabaseService.LatestSchemaVersion, UserVersion(db));
            Assert.DoesNotContain(second.Lines, l => l.StartsWith(MigrationDiagnosticCodes.ErrorPrefix, StringComparison.Ordinal));
            AssertUserData(db);
        }
    }

    private static void AssertUserData(DatabaseService db)
    {
        var s = new UserSettingsRepository(db).LoadSettings();
        Assert.Equal("steam", s.Mode);
        Assert.Equal("pink", s.Theme);
        Assert.Equal("pl", s.Language);
        Assert.False(s.TelemetryEnabled);
        Assert.Equal(@"D:\Gry\Mody AU", s.ModsInstallPath);
        Assert.True(s.LicenseAccepted);
        Assert.Equal("beta", s.UpdateChannel);
        Assert.Equal(@"C:\Program Files (x86)\Steam\steamapps\common\Among Us", s.VanillaInstallPath);
        Assert.False(s.MinimizeToTray);
        Assert.Equal("Tester 3x", s.ModPackShareCreatorName);
        Assert.False(s.LegendaryUsePinned);
        Assert.Equal("0.20.0", s.LegendaryReleaseTag);

        var instances = new ModInstanceRepository(db);
        var all = instances.GetAllInstances();
        Assert.Equal(2, all.Count);
        var manual = Assert.Single(all, i => i.InstanceId == FirstId);
        Assert.Equal("Moje ToU", manual.DisplayName);
        Assert.Equal(1, manual.BaseModId);
        Assert.Equal("5.1.0", manual.FullModVersion);
        Assert.Equal(@"D:\Gry\Mody AU\Town of Us", manual.InstallPath);
        Assert.True(manual.AutoUpdateEnabled);
        Assert.Equal("notatka 3.x", manual.Notes);
        var pack = Assert.Single(all, i => i.InstanceId == PackId);
        Assert.Equal("pack", pack.Origin);
        Assert.Equal("PACK-ABC", pack.SourcePackCode);
        Assert.Equal("5.0.0", pack.PinnedVersion);
        Assert.NotNull(pack.LastLaunchedAt);

        var dll = Assert.Single(instances.GetDlls(FirstId));
        Assert.Equal("CrowdedMod.dll", dll.DllName);
        Assert.Equal("2.11.0", dll.DllVersion);
        Assert.Equal(new string('a', 64), dll.Sha256);
        Assert.Equal(10, dll.DllModId);
        var cfg = Assert.Single(instances.GetConfigs(FirstId));
        Assert.Equal("mój preset", cfg.ConfigName);
        Assert.Equal("{\"a\":1}", cfg.ConfigJson);

        Assert.Equal(new[] { 1, 10 }, new FavoriteModsRepository(db).GetFavoriteModIds().OrderBy(x => x));

        using var cmd = db.GetConnection().CreateCommand();
        cmd.CommandText = "SELECT ModVersion, InstallPath FROM mods WHERE Id = 1";
        using var r = cmd.ExecuteReader();
        Assert.True(r.Read(), "Mod 1 zniknął po migracji");
        Assert.Equal("5.1.0", r.GetString(0));
        Assert.Equal(@"D:\Gry\Mody AU\Town of Us", r.GetString(1));
    }
}
