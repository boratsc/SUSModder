using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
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
        var api = CreateApi(200, "2.1");
        var service = new ModInstanceInstaller(repo, fakeFull, fakeDll,
            InstallationMapManager.SaveInstallationMapAsync, new DllReleaseResolver(api.Object));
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
        api.Verify(x => x.ResolveDllReleaseAsync(20, "2025.1", "steam", "2.0", null, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(1, fakeDll.InstallCallCount);
        Assert.Single(repo.GetDlls(instance.InstanceId));
        Assert.Empty(Directory.GetDirectories(_tempDir, "ToU-updated.backup-*"));
    }

    [Theory]
    [InlineData(200, false)]
    [InlineData(500, false)]
    [InlineData(0, true)]
    public async Task UpdateInstance_ResolutionFailureSkipsDllInstallation(int status, bool throws)
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var path = Path.Combine(_tempDir, "resolution-failure");
        Directory.CreateDirectory(path);
        var instance = new ModInstance
        {
            InstanceId = "resolution-failure", DisplayName = "Instance", BaseModId = 10,
            BaseModName = "Town of Us", FullModVersion = "old", AmongVersion = "old-game",
            Platform = "steam", InstallPath = path, Origin = "manual",
            CreatedAt = DateTime.UtcNow.ToString("O"), UpdatedAt = DateTime.UtcNow.ToString("O")
        };
        repo.AddInstance(instance);
        repo.AddDll(new ModInstanceDll
        {
            InstanceId = instance.InstanceId, DllModId = 20, DllName = "AleLuduMod",
            DllVersion = "2.0", InstalledPath = "old.dll", CreatedAt = DateTime.UtcNow.ToString("O")
        });
        var api = CreateApi(status, null, throws);
        var dllInstaller = new ModInstanceInstallerTestsHelpers.FakeDllInstaller();
        var service = new ModInstanceInstaller(repo, new ModInstanceInstallerTestsHelpers.FakeFullModInstaller(),
            dllInstaller, InstallationMapManager.SaveInstallationMapAsync, new DllReleaseResolver(api.Object));
        var updated = ModInstanceInstallerTestsHelpers.CreateFullMod();
        updated.AmongVersion = "new-game";

        await service.UpdateInstanceAsync(instance.InstanceId, updated,
            new[] { ModInstanceInstallerTestsHelpers.CreateDllMod() }, "steam");

        api.Verify(x => x.ResolveDllReleaseAsync(20, "new-game", "steam", "2.0", null, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal("new-game", repo.GetInstance(instance.InstanceId)!.AmongVersion);
        Assert.Equal(0, dllInstaller.InstallCallCount);
    }

    [Fact]
    public async Task UpdateInstance_DllHandledByPackIsNotResolvedOrInstalled()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var path = Path.Combine(_tempDir, "pack-handled");
        Directory.CreateDirectory(path);
        repo.AddInstance(new ModInstance
        {
            InstanceId = "pack-handled", DisplayName = "Instance", BaseModId = 10,
            BaseModName = "Town of Us", FullModVersion = "old", AmongVersion = "old-game",
            Platform = "steam", InstallPath = path, Origin = "manual",
            CreatedAt = DateTime.UtcNow.ToString("O"), UpdatedAt = DateTime.UtcNow.ToString("O")
        });
        repo.AddDll(new ModInstanceDll
        {
            InstanceId = "pack-handled", DllModId = 20, DllName = "DLL", DllVersion = "1.0",
            InstalledPath = "old.dll", CreatedAt = DateTime.UtcNow.ToString("O")
        });
        var api = CreateApi(200, "2.0");
        var dll = new ModInstanceInstallerTestsHelpers.FakeDllInstaller();
        var service = new ModInstanceInstaller(repo, new ModInstanceInstallerTestsHelpers.FakeFullModInstaller(),
            dll, InstallationMapManager.SaveInstallationMapAsync, new DllReleaseResolver(api.Object));

        await service.UpdateInstanceAsync("pack-handled", ModInstanceInstallerTestsHelpers.CreateFullMod(),
            new[] { ModInstanceInstallerTestsHelpers.CreateDllMod() }, "steam", dllIdsHandledByCaller: new HashSet<int> { 20 });

        Assert.Empty(repo.GetDlls("pack-handled"));
        Assert.Equal(0, dll.InstallCallCount);
        api.Verify(x => x.ResolveDllReleaseAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string>(),
            It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private static Mock<ISUSModderApiClient> CreateApi(int status, string? version, bool throws = false)
    {
        var api = new Mock<ISUSModderApiClient>();
        var setup = api.Setup(x => x.ResolveDllReleaseAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string>(),
            It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()));
        if (throws)
            setup.ThrowsAsync(new HttpRequestException("server unavailable"));
        else
            setup.ReturnsAsync(new SusModderApiResult<DllResolveDto>
            {
                StatusCode = status, Data = version == null ? null : new DllResolveDto { Version = version }
            });
        return api;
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
