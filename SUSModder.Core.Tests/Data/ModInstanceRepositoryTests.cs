using System.Text.Json;
using Microsoft.Data.Sqlite;
using SUSModder.Core.Data;
using SUSModder.Core.Models;

namespace SUSModder.Core.Tests.Data;

public class ModInstanceRepositoryTests : IDisposable
{
    private readonly string _tempDir;

    public ModInstanceRepositoryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task Repository_AllowsTwoInstancesForSameBaseMod()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);

        repo.AddInstance(CreateInstance("pack-a", "ToU - piątek", Path.Combine(_tempDir, "ToU-a")));
        repo.AddInstance(CreateInstance("pack-b", "ToU - test", Path.Combine(_tempDir, "ToU-b")));

        var instances = repo.GetInstancesForBaseMod(10);

        Assert.Equal(2, instances.Count);
        Assert.Contains(instances, i => i.InstanceId == "pack-a" && i.DisplayName == "ToU - piątek");
        Assert.Contains(instances, i => i.InstanceId == "pack-b" && i.DisplayName == "ToU - test");
    }

    [Fact]
    public async Task DeleteInstance_RemovesOnlySelectedInstanceAndDependentRows()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);

        repo.AddInstance(CreateInstance("pack-a", "ToU - piątek", Path.Combine(_tempDir, "ToU-a")));
        repo.AddInstance(CreateInstance("pack-b", "ToU - test", Path.Combine(_tempDir, "ToU-b")));
        repo.AddDll(new ModInstanceDll
        {
            InstanceId = "pack-a",
            DllModId = 20,
            DllName = "AleLuduMod",
            DllVersion = "2.0",
            InstalledPath = "BepInEx/plugins/AleLuduMod.dll"
        });
        repo.AddConfig(new ModInstanceConfig
        {
            InstanceId = "pack-a",
            ConfigType = "tou",
            ConfigName = "Lobby",
            ConfigJson = "{}"
        });

        repo.DeleteInstance("pack-a");

        Assert.Null(repo.GetInstance("pack-a"));
        Assert.NotNull(repo.GetInstance("pack-b"));
        Assert.Empty(repo.GetDlls("pack-a"));
        Assert.Empty(repo.GetConfigs("pack-a"));
    }

    [Fact]
    public async Task GetPackInstances_ExcludesLegacyOrigin()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);

        repo.AddInstance(CreateInstance("pack-real", "ToU - lobby", Path.Combine(_tempDir, "pack-real")));
        repo.AddInstance(new ModInstance
        {
            InstanceId = "legacy-shadow",
            DisplayName = "Town of Us",
            BaseModId = 10,
            BaseModName = "Town of Us",
            FullModVersion = "5.4.0",
            AmongVersion = "2024.6",
            Platform = "steam",
            InstallPath = Path.Combine(_tempDir, "catalog-only"),
            Origin = "legacy"
        });

        Assert.Single(repo.GetPackInstances());
        Assert.Equal(2, repo.GetAllInstances().Count);
    }

    [Fact]
    public async Task InitializeAsync_RemovesLegacyInstancesOnMigrationV6()
    {
        var dbPath = Path.Combine(_tempDir, "legacy-cleanup.db");
        CreateLegacyVersion5DatabaseWithLegacyInstance(dbPath);

        await using var db = new DatabaseService(dbPath);
        await db.InitializeAsync();

        var repo = new ModInstanceRepository(db);
        Assert.Empty(repo.GetPackInstances());
        Assert.Empty(repo.GetAllInstances());
    }

    [Fact]
    public async Task MigrationV24_AddsRepairPausedOrigin_AndKeepsExistingInstances()
    {
        var dbPath = Path.Combine(_tempDir, "legacy-v23.db");
        CreateLegacyV23DatabaseWithInstance(dbPath);

        await using var db = new DatabaseService(dbPath);
        await db.InitializeAsync();

        Assert.Equal(24, GetUserVersion(db));
        Assert.True(ColumnExists(db, "mod_instances", "repair_paused_origin"));

        var repo = new ModInstanceRepository(db);
        var existing = repo.GetInstance("legacy-v23-pack");
        Assert.NotNull(existing);
        // Stary wpis zachowany bez zmian; nowa kolumna pusta (brak wstrzymanej naprawy).
        Assert.Equal("ToU - v23", existing!.DisplayName);
        Assert.Null(existing.RepairPausedOrigin);

        // Wpis wstrzymany naprawą nie pojawia się jako gotowy, ale daje się znaleźć (ponowienie po restarcie).
        repo.AddInstance(new ModInstance
        {
            InstanceId = "paused-pack",
            DisplayName = "Paused pack",
            BaseModId = 10,
            BaseModName = "Town of Us",
            Platform = "steam",
            InstallPath = Path.Combine(_tempDir, "paused"),
            Origin = ModInstanceOrigins.RepairInProgress,
            RepairPausedOrigin = ModInstanceOrigins.SharedPack,
            SourcePackCode = "PACK"
        });
        Assert.DoesNotContain(repo.GetAllInstances(), i => i.InstanceId == "paused-pack");
        var paused = repo.GetInstance("paused-pack");
        Assert.Equal(ModInstanceOrigins.RepairInProgress, paused!.Origin);
        Assert.Equal(ModInstanceOrigins.SharedPack, paused.RepairPausedOrigin);
    }

    [Fact]
    public async Task RunInTransaction_RollsBackInstanceSwitchAndConfigMove_OnFailure()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        repo.AddInstance(CreateInstance("old-pack", "ToU - stary", Path.Combine(_tempDir, "old")));
        repo.AddConfig(new ModInstanceConfig
        {
            InstanceId = "old-pack", ConfigType = "tou", ConfigName = "saved", ConfigJson = "{\"roles\":1}"
        });
        repo.AddInstance(CreateInstance("new-pack", "ToU - nowy", Path.Combine(_tempDir, "new")));
        var newEntry = repo.GetInstance("new-pack")!;
        newEntry.Origin = ModInstanceOrigins.RepairInProgress;
        repo.UpdateInstance(newEntry);

        // Przeniesienie configu i przełączenie wpisu jednym zapisem: zapis configu pada w środku.
        Assert.Throws<InvalidOperationException>(() => repo.RunInTransaction(() =>
        {
            newEntry.Origin = ModInstanceOrigins.SharedPack;
            repo.UpdateInstance(newEntry);
            repo.AddConfig(new ModInstanceConfig
            {
                InstanceId = "new-pack", ConfigType = "tou", ConfigName = "saved", ConfigJson = "{\"roles\":1}"
            });
            throw new InvalidOperationException("database is locked");
        }));

        // Rollback: wpis wciąż wstrzymany, config wciąż przy starym wpisie, żadnej kopii w połowie.
        Assert.Equal(ModInstanceOrigins.RepairInProgress, repo.GetInstance("new-pack")!.Origin);
        Assert.Empty(repo.GetConfigs("new-pack"));
        Assert.Single(repo.GetConfigs("old-pack"), c => c.ConfigName == "saved");
    }

    [Fact]
    public async Task RunInTransaction_CommitsAllWrites_WhenActionReturnsTrue()
    {
        // Sukces: CreateCommand() w środku transakcji dziedziczy ja z polaczenia (SqliteConnection.CreateCommand
        // ustawia Transaction), więc zapisy nie rzucaja TransactionRequired, a commit utrwala oba zmiany.
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        repo.AddInstance(CreateInstance("pack-a", "ToU - piątek", Path.Combine(_tempDir, "a")));

        var committed = repo.RunInTransaction(() =>
        {
            var instance = repo.GetInstance("pack-a")!;
            instance.DisplayName = "ToU - zmieniona";
            repo.UpdateInstance(instance);
            repo.AddConfig(new ModInstanceConfig
            {
                InstanceId = "pack-a", ConfigType = "tou", ConfigName = "saved", ConfigJson = "{\"roles\":1}"
            });
            return true;
        });

        Assert.True(committed);
        Assert.Equal("ToU - zmieniona", repo.GetInstance("pack-a")!.DisplayName);
        Assert.Single(repo.GetConfigs("pack-a"), c => c.ConfigName == "saved");
    }

    [Fact]
    public async Task RunInTransaction_RollsBackAllWrites_WhenActionReturnsFalse()
    {
        // Jawne "false" (nie wyjątek): wszystko w transakcji wraca, żaden zapis nie zostaje.
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        repo.AddInstance(CreateInstance("pack-a", "ToU - piątek", Path.Combine(_tempDir, "a")));

        var committed = repo.RunInTransaction(() =>
        {
            var instance = repo.GetInstance("pack-a")!;
            instance.DisplayName = "ToU - zmieniona";
            repo.UpdateInstance(instance);
            repo.AddConfig(new ModInstanceConfig
            {
                InstanceId = "pack-a", ConfigType = "tou", ConfigName = "saved", ConfigJson = "{}"
            });
            return false;
        });

        Assert.False(committed);
        Assert.Equal("ToU - piątek", repo.GetInstance("pack-a")!.DisplayName);
        Assert.Empty(repo.GetConfigs("pack-a"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // best-effort cleanup; test assertions should not depend on temp deletion
        }
    }

    private async Task<DatabaseService> CreateInitializedDatabaseAsync()
    {
        var db = new DatabaseService(Path.Combine(_tempDir, Guid.NewGuid().ToString("N"), "susmodder.db"));
        await db.InitializeAsync();
        return db;
    }

    private static ModInstance CreateInstance(string id, string name, string installPath)
    {
        return new ModInstance
        {
            InstanceId = id,
            DisplayName = name,
            BaseModId = 10,
            BaseModName = "Town of Us",
            FullModVersion = "5.4.0",
            AmongVersion = "2024.6",
            Platform = "steam",
            InstallPath = installPath,
            Origin = "manual"
        };
    }

    private static void CreateLegacyVersion5DatabaseWithLegacyInstance(string dbPath)
    {
        using var conn = new SqliteConnection($"Data Source={dbPath}");
        conn.Open();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE mod_instances (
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
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                last_launched_at TEXT
            );

            INSERT INTO mod_instances (
                instance_id, display_name, base_mod_id, base_mod_name, full_mod_version,
                among_version, platform, install_path, origin, notes, created_at, updated_at
            ) VALUES (
                'legacy-1', 'Town of Us', 10, 'Town of Us', '5.4.0',
                '2024.6', 'steam', '/tmp/catalog', 'legacy', '', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z'
            );

            PRAGMA user_version = 5;";
        cmd.ExecuteNonQuery();
    }

    /// <summary>Schemat v23: pełna baza bez kolumny naprawy (tworzona aktualną bazą, po czym kolumna znika).</summary>
    private static void CreateLegacyV23DatabaseWithInstance(string dbPath)
    {
        using (var seed = new DatabaseService(dbPath))
        {
            seed.InitializeAsync().GetAwaiter().GetResult();
        }

        using var conn = new SqliteConnection($"Data Source={dbPath}");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            DROP TABLE mod_instances;
            CREATE TABLE mod_instances (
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
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                last_launched_at TEXT
            );
            INSERT INTO mod_instances (
                instance_id, display_name, base_mod_id, base_mod_name, platform,
                install_path, origin, created_at, updated_at)
            VALUES (
                'legacy-v23-pack', 'ToU - v23', 10, 'Town of Us', 'steam',
                'C:/v23', 'shared_pack', '2026-01-01T00:00:00Z', '2026-01-01T00:00:00Z');
            PRAGMA user_version = 23;";
        cmd.ExecuteNonQuery();
    }

    private static int GetUserVersion(DatabaseService db)
    {
        var conn = db.GetConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
    }

    private static bool ColumnExists(DatabaseService db, string table, string column)
    {
        var conn = db.GetConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = @column;";
        cmd.Parameters.AddWithValue("@column", column);
        return Convert.ToInt32(cmd.ExecuteScalar() ?? 0) > 0;
    }

    private static void CreateLegacyVersion4Database(string dbPath, string installPath)
    {
        using var conn = new SqliteConnection($"Data Source={dbPath}");
        conn.Open();

        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            CREATE TABLE mods (
                Id INTEGER PRIMARY KEY,
                ModName TEXT NOT NULL,
                InstallPath TEXT,
                ModType TEXT NOT NULL,
                ModVersion TEXT NOT NULL DEFAULT '',
                AmongVersion TEXT NOT NULL DEFAULT ''
            );

            CREATE TABLE user_settings (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                mode TEXT NOT NULL DEFAULT ''
            );

            INSERT INTO user_settings (id, mode) VALUES (1, 'steam');
            INSERT INTO mods (Id, ModName, InstallPath, ModType, ModVersion, AmongVersion)
            VALUES (10, 'Town of Us', @install_path, 'full', '5.3.0', '2024.5');

            PRAGMA user_version = 4;";
        cmd.Parameters.AddWithValue("@install_path", installPath);
        cmd.ExecuteNonQuery();
    }

    private static void WriteInstallationMap(string installPath)
    {
        var map = new InstallationMap
        {
            Version = "1.0",
            InstalledAt = new DateTime(2026, 5, 25, 12, 0, 0, DateTimeKind.Utc),
            InstalledBy = "SUSModder test",
            Platform = "epic",
            FullMod = new FullModInstallation
            {
                ModId = 10,
                ModName = "Town of Us",
                ModVersion = "5.4.0",
                AmongVersion = "2024.6",
                InstallPath = installPath,
                AutoUpdateEnabled = true,
                PinnedInstallVersion = "5.4.0"
            },
            InstalledDlls = new List<DllModInstallation>
            {
                new()
                {
                    ModId = 20,
                    ModName = "AleLuduMod",
                    ModVersion = "2.0",
                    InstallPath = "BepInEx/plugins/AleLuduMod.dll",
                    InstalledAt = new DateTime(2026, 5, 25, 12, 5, 0, DateTimeKind.Utc)
                }
            },
            Metadata = new InstallationMetadata
            {
                Notes = "Legacy notes"
            }
        };

        var json = JsonSerializer.Serialize(map, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(installPath, ".susmodder-install.json"), json);
    }
}
