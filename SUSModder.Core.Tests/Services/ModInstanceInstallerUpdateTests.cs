using Moq;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Services;

public class ModInstanceInstallerUpdateTests : IDisposable
{
    private readonly string _tempDir;

    public ModInstanceInstallerUpdateTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task UpdateInstance_ReinstallsFullModAndRestoresDllRows()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var installPath = Path.Combine(_tempDir, "ToU-updated");
        Directory.CreateDirectory(installPath);
        File.WriteAllText(Path.Combine(installPath, "Among Us.exe"), "old");

        var instance = new ModInstance
        {
            InstanceId = "inst-update",
            DisplayName = "ToU - update me",
            BaseModId = 10,
            BaseModName = "Town of Us",
            FullModVersion = "5.4.0",
            AmongVersion = "2024.6",
            Platform = "steam",
            InstallPath = installPath,
            Origin = "manual",
            CreatedAt = DateTime.UtcNow.ToString("O"),
            UpdatedAt = DateTime.UtcNow.ToString("O")
        };
        repo.AddInstance(instance);
        repo.AddDll(new ModInstanceDll
        {
            InstanceId = instance.InstanceId,
            DllModId = 20,
            DllName = "AleLuduMod",
            DllVersion = "2.0",
            InstalledPath = Path.Combine("BepInEx", "plugins", "AleLuduMod.dll"),
            CreatedAt = DateTime.UtcNow.ToString("O")
        });

        var fakeFull = new ModInstanceInstallerTestsHelpers.FakeFullModInstaller();
        var fakeDll = new ModInstanceInstallerTestsHelpers.FakeDllInstaller();
        var service = new ModInstanceInstaller(repo, fakeFull, fakeDll);
        var catalog = new List<ModConfiguration>
        {
            ModInstanceInstallerTestsHelpers.CreateFullMod(),
            ModInstanceInstallerTestsHelpers.CreateDllMod()
        };
        var updatedFull = ModInstanceInstallerTestsHelpers.CreateFullMod();
        updatedFull.ModVersion = "5.6.0";
        updatedFull.AmongVersion = "2025.1";

        await service.UpdateInstanceAsync(
            instance.InstanceId,
            updatedFull,
            catalog,
            "steam");

        var stored = repo.GetInstance(instance.InstanceId);
        Assert.NotNull(stored);
        Assert.Equal("5.6.0", stored.FullModVersion);
        Assert.Equal("2025.1", stored.AmongVersion);
        Assert.Equal(installPath, fakeFull.LastTargetPath);
        Assert.True(File.Exists(Path.Combine(installPath, "Among Us.exe")));
        Assert.Equal(1, fakeDll.InstallCallCount);
        Assert.Single(repo.GetDlls(instance.InstanceId));
        Assert.Empty(Directory.GetDirectories(_tempDir, "ToU-updated.backup-*"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateInstance_InstallFailureRestoresFilesAndState(bool throws)
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var installPath = Path.Combine(_tempDir, "instance");
        Directory.CreateDirectory(installPath);
        File.WriteAllText(Path.Combine(installPath, "user.txt"), "keep");
        var instance = new ModInstance
        {
            InstanceId = "failure", DisplayName = "Failure", BaseModId = 10,
            BaseModName = "Town of Us", FullModVersion = "old", AmongVersion = "old-game",
            Platform = "steam", InstallPath = installPath, Origin = "manual",
            CreatedAt = DateTime.UtcNow.ToString("O"), UpdatedAt = DateTime.UtcNow.ToString("O")
        };
        repo.AddInstance(instance);
        await InstallationMapManager.SaveInstallationMapAsync(installPath, new InstallationMap
        {
            Version = "2.0", InstanceId = instance.InstanceId,
            FullMod = new FullModInstallation { ModId = 10, ModName = "Town of Us", InstallPath = installPath }
        });
        var originalMap = File.ReadAllText(Path.Combine(installPath, ".susmodder-install.json"));
        var service = new ModInstanceInstaller(repo, new FailingInstaller(throws));
        var updated = ModInstanceInstallerTestsHelpers.CreateFullMod();
        updated.AmongVersion = "new-game";

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateInstanceAsync(
            instance.InstanceId, updated, Array.Empty<ModConfiguration>(), "steam"));

        Assert.Equal("keep", File.ReadAllText(Path.Combine(installPath, "user.txt")));
        Assert.False(File.Exists(Path.Combine(installPath, "partial.txt")));
        Assert.False(Directory.Exists(installPath + ".backup"));
        Assert.Equal("old", repo.GetInstance(instance.InstanceId)!.FullModVersion);
        Assert.Equal("old-game", repo.GetInstance(instance.InstanceId)!.AmongVersion);
        Assert.Equal(originalMap, File.ReadAllText(Path.Combine(installPath, ".susmodder-install.json")));
    }

    [Fact]
    public async Task UpdateInstance_ExistingBackupIsNeverOverwritten()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var installPath = Path.Combine(_tempDir, "instance");
        Directory.CreateDirectory(installPath);
        Directory.CreateDirectory(installPath + ".backup");
        File.WriteAllText(Path.Combine(installPath, "user.txt"), "current");
        File.WriteAllText(Path.Combine(installPath + ".backup", "user.txt"), "backup");
        repo.AddInstance(new ModInstance
        {
            InstanceId = "existing-backup", DisplayName = "Instance", BaseModId = 10,
            BaseModName = "Town of Us", FullModVersion = "old", AmongVersion = "old-game",
            Platform = "steam", InstallPath = installPath, Origin = "manual",
            CreatedAt = DateTime.UtcNow.ToString("O"), UpdatedAt = DateTime.UtcNow.ToString("O")
        });
        var service = new ModInstanceInstaller(repo, new FailingInstaller(false));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateInstanceAsync(
            "existing-backup", ModInstanceInstallerTestsHelpers.CreateFullMod(), Array.Empty<ModConfiguration>(), "steam"));

        Assert.Equal("current", File.ReadAllText(Path.Combine(installPath, "user.txt")));
        Assert.Equal("backup", File.ReadAllText(Path.Combine(installPath + ".backup", "user.txt")));
        Assert.Equal("old", repo.GetInstance("existing-backup")!.FullModVersion);
    }

    [Fact]
    public async Task UpdateInstance_MapFailureRestoresFilesAndState()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var installPath = Path.Combine(_tempDir, "map-failure");
        Directory.CreateDirectory(installPath);
        File.WriteAllText(Path.Combine(installPath, "user.txt"), "keep");
        var instance = new ModInstance
        {
            InstanceId = "map-failure", DisplayName = "Instance", BaseModId = 10,
            BaseModName = "Town of Us", FullModVersion = "old", AmongVersion = "old-game",
            Platform = "steam", InstallPath = installPath, Origin = "manual",
            CreatedAt = DateTime.UtcNow.ToString("O"), UpdatedAt = DateTime.UtcNow.ToString("O")
        };
        repo.AddInstance(instance);
        var service = new ModInstanceInstaller(repo, new ModInstanceInstallerTestsHelpers.FakeFullModInstaller(), null,
            (_, _) => throw new IOException("map failure"));

        var ex = await Assert.ThrowsAsync<IOException>(() => service.UpdateInstanceAsync(
            instance.InstanceId, ModInstanceInstallerTestsHelpers.CreateFullMod(), Array.Empty<ModConfiguration>(), "steam"));

        Assert.Equal("map failure", ex.Message);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(installPath, "user.txt")));
        Assert.False(File.Exists(Path.Combine(installPath, "Among Us.exe")));
        Assert.Equal("old", repo.GetInstance(instance.InstanceId)!.FullModVersion);
        Assert.Equal("old-game", repo.GetInstance(instance.InstanceId)!.AmongVersion);
        Assert.Equal(instance.UpdatedAt, repo.GetInstance(instance.InstanceId)!.UpdatedAt);
        Assert.Empty(Directory.GetDirectories(_tempDir, "map-failure.backup-*"));
    }

    [Fact]
    public async Task UpdateInstance_DatabaseRollbackFailureStillRestoresDirectory()
    {
        var installPath = Path.Combine(_tempDir, "database-failure");
        Directory.CreateDirectory(installPath);
        File.WriteAllText(Path.Combine(installPath, "user.txt"), "keep");
        var instance = new ModInstance
        {
            InstanceId = "database-failure", DisplayName = "Instance", BaseModId = 10,
            BaseModName = "Town of Us", FullModVersion = "old", AmongVersion = "old-game",
            Platform = "steam", InstallPath = installPath, Origin = "manual"
        };
        var repo = new Mock<IModInstanceRepository>();
        repo.Setup(r => r.GetInstance(instance.InstanceId)).Returns(instance);
        repo.Setup(r => r.GetDlls(instance.InstanceId)).Returns(new List<ModInstanceDll>());
        repo.Setup(r => r.UpdateInstance(It.IsAny<ModInstance>())).Throws(new IOException("database failure"));
        var service = new ModInstanceInstaller(repo.Object, new ModInstanceInstallerTestsHelpers.FakeFullModInstaller());

        var ex = await Assert.ThrowsAsync<IOException>(() => service.UpdateInstanceAsync(
            instance.InstanceId, ModInstanceInstallerTestsHelpers.CreateFullMod(), Array.Empty<ModConfiguration>(), "steam"));

        Assert.Contains("database failure", ex.Message);
        Assert.IsType<AggregateException>(ex.InnerException);
        repo.Verify(r => r.UpdateInstance(It.IsAny<ModInstance>()), Times.Exactly(2));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(installPath, "user.txt")));
        Assert.False(File.Exists(Path.Combine(installPath, "Among Us.exe")));
        Assert.Empty(Directory.GetDirectories(_tempDir, "database-failure.backup-*"));
    }

    private sealed class FailingInstaller(bool throws) : IFullModInstanceInstaller
    {
        public Task<ModInstallResult> InstallAsync(ModConfiguration modConfig, string targetInstallPath,
            string platform, IProgressReporter progress, IDiagnosticsOutput log,
            ModManagerUserCallbacks userCallbacks, Action<string>? onSpeedUpdate = null)
        {
            File.WriteAllText(Path.Combine(targetInstallPath, "partial.txt"), "partial");
            if (throws)
                throw new InvalidOperationException("install error");
            return Task.FromResult(ModInstallResult.Failed("install error"));
        }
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
            // best-effort cleanup
        }
    }

    private async Task<DatabaseService> CreateInitializedDatabaseAsync()
    {
        var db = new DatabaseService(Path.Combine(_tempDir, Guid.NewGuid().ToString("N"), "susmodder.db"));
        await db.InitializeAsync();
        return db;
    }
}
