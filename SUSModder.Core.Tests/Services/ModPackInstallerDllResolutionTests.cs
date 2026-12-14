using Microsoft.Extensions.Configuration;
using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Services;

public class ModPackInstallerDllResolutionTests
{
    [Theory]
    [InlineData(true, "same", 200, true)]
    [InlineData(true, "unknown", 200, true)]
    [InlineData(true, "downgrade", 200, true)]
    [InlineData(false, "upgrade", 200, true)]
    [InlineData(false, "same", 200, false)]
    [InlineData(false, "unknown", 200, false)]
    [InlineData(false, "downgrade", 200, false)]
    [InlineData(true, null, 500, false)]
    [InlineData(false, null, 500, false)]
    public async Task UpdateExisting_ResolvesAndPreservesConsistency(bool updateFull, string? relation, int status, bool install)
    {
        var root = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var db = new DatabaseService(Path.Combine(root, "db.sqlite"));
            await db.InitializeAsync();
            var api = new Mock<ISUSModderApiClient>();
            api.Setup(x => x.ResolveDllReleaseAsync(20, It.IsAny<string?>(), "steam", "2.0", null, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SusModderApiResult<DllResolveDto> {
                    StatusCode = status, Data = status == 200 ? new DllResolveDto { Version = "1.5" } : null,
                    Meta = new SusModderApiMeta { Relation = relation }
                });
            var full = ModInstanceInstallerTestsHelpers.CreateFullMod();
            full.ModVersion = "new";
            full.AmongVersion = "new-game";
            var dll = ModInstanceInstallerTestsHelpers.CreateDllMod();
            var modRepo = new ModRepository(db, api.Object);
            ConfigManager.SetRepository(modRepo);
            modRepo.SaveAllMods([full, dll]);
            var repo = new ModInstanceRepository(db);
            var path = Path.Combine(root, "instance");
            Directory.CreateDirectory(path);
            var dllPath = Path.Combine(path, "BepInEx", "plugins", "AleLuduMod.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(dllPath)!);
            await File.WriteAllTextAsync(dllPath, "old", TestContext.Current.CancellationToken);
            repo.AddInstance(new ModInstance { InstanceId = "test", DisplayName = "Test", BaseModId = 10,
                BaseModName = "Town of Us", FullModVersion = updateFull ? "old" : "new", AmongVersion = "old-game",
                Platform = "steam", InstallPath = path, Origin = "manual" });
            repo.AddDll(new ModInstanceDll { InstanceId = "test", DllModId = 20, DllName = "AleLuduMod",
                DllVersion = "2.0", InstalledPath = Path.GetRelativePath(path, dllPath) });
            var fakeDll = new ModInstanceInstallerTestsHelpers.FakeDllInstaller();
            var instanceInstaller = new ModInstanceInstaller(repo, new FakeFullModInstaller(), fakeDll);
            var configService = new ConfigService();
            var log = new RecordingDiagnosticsOutput();
            var installer = new ModPackInstaller(new ConfigurationBuilder().Build(), configService,
                new DllModificationService(configService, log), log, instanceInstaller, repo, null,
                dllResolver: new DllReleaseResolver(api.Object));
            var pack = new ModPack { FullMod = new ModPackFullMod { Id = 10, Version = "new" },
                DllMods = [new ModPackDllMod { DllModId = 20, DllModVersion = "latest" }] };

            var result = await installer.UpdateExistingInstanceAsync("test", pack, "steam", ct: TestContext.Current.CancellationToken);

            api.Verify(x => x.ResolveDllReleaseAsync(20, updateFull ? "new-game" : "old-game", "steam", "2.0", null, It.IsAny<CancellationToken>()), Times.Once);
            Assert.Equal(install ? 1 : 0, fakeDll.InstallCallCount);
            Assert.Equal(status != 200, result.FailedMods.Contains("AleLuduMod"));
            if (updateFull && status != 200)
            {
                Assert.Empty(repo.GetDlls("test"));
                Assert.False(File.Exists(dllPath));
            }
            else
            {
                Assert.Equal(install ? "1.5" : "2.0", Assert.Single(repo.GetDlls("test")).DllVersion);
                Assert.True(File.Exists(dllPath));
            }
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateExisting_FullReplacementInstallsExplicitPinWithoutResolver(bool autoUpdate)
    {
        var root = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var db = new DatabaseService(Path.Combine(root, "db.sqlite"));
            await db.InitializeAsync();
            var api = new Mock<ISUSModderApiClient>(MockBehavior.Strict);
            var full = ModInstanceInstallerTestsHelpers.CreateFullMod();
            full.ModVersion = "new";
            var dll = ModInstanceInstallerTestsHelpers.CreateDllMod();
            var modRepo = new ModRepository(db, api.Object);
            ConfigManager.SetRepository(modRepo);
            modRepo.SaveAllMods([full, dll]);
            var repo = new ModInstanceRepository(db);
            var path = Path.Combine(root, "instance");
            Directory.CreateDirectory(path);
            repo.AddInstance(new ModInstance { InstanceId = "test", DisplayName = "Test", BaseModId = 10,
                BaseModName = "Town of Us", FullModVersion = "old", AmongVersion = "old-game",
                Platform = "steam", InstallPath = path, Origin = "manual" });
            repo.AddDll(new ModInstanceDll { InstanceId = "test", DllModId = 20, DllName = "AleLuduMod",
                DllVersion = "1.5", InstalledPath = "old.dll" });
            await InstallationMapManager.SaveInstallationMapAsync(path, new InstallationMap { InstanceId = "test",
                InstalledDlls = [new DllModInstallation { ModId = 20, AutoUpdateEnabled = autoUpdate }] });
            var fakeDll = new MapWritingDllInstaller();
            var instanceInstaller = new ModInstanceInstaller(repo, new FakeFullModInstaller(), fakeDll);
            var config = new ConfigService();
            var log = new RecordingDiagnosticsOutput();
            var installer = new ModPackInstaller(new ConfigurationBuilder().Build(), config,
                new DllModificationService(config, log), log, instanceInstaller, repo, null,
                dllResolver: new DllReleaseResolver(api.Object));
            var pack = new ModPack { FullMod = new ModPackFullMod { Id = 10, Version = "new" },
                DllMods = [new ModPackDllMod { DllModId = 20, DllModVersion = "1.5" }] };

            var result = await installer.UpdateExistingInstanceAsync("test", pack, "steam", ct: TestContext.Current.CancellationToken);

            Assert.Empty(result.FailedMods);
            Assert.Equal(1, fakeDll.InstallCallCount);
            Assert.Equal("1.5", Assert.Single(repo.GetDlls("test")).DllVersion);
            Assert.Equal(autoUpdate, Assert.Single((await InstallationMapManager.LoadInstallationMapAsync(path))!.InstalledDlls).AutoUpdateEnabled);
            api.Verify(x => x.ResolveDllReleaseAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task UpdateExisting_CancelAfterFullReplacementRemovesRowsAndRetryInstallsPin()
    {
        var root = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var db = new DatabaseService(Path.Combine(root, "db.sqlite"));
            await db.InitializeAsync();
            var api = new Mock<ISUSModderApiClient>(MockBehavior.Strict);
            var full = ModInstanceInstallerTestsHelpers.CreateFullMod();
            full.ModVersion = "new";
            var dll = ModInstanceInstallerTestsHelpers.CreateDllMod();
            var modRepo = new ModRepository(db, api.Object);
            ConfigManager.SetRepository(modRepo);
            modRepo.SaveAllMods([full, dll]);
            var repo = new ModInstanceRepository(db);
            var path = Path.Combine(root, "instance");
            Directory.CreateDirectory(path);
            await File.WriteAllTextAsync(Path.Combine(path, "old.dll"), "old", TestContext.Current.CancellationToken);
            repo.AddInstance(new ModInstance { InstanceId = "test", DisplayName = "Test", BaseModId = 10,
                BaseModName = "Town of Us", FullModVersion = "old", AmongVersion = "old-game",
                Platform = "steam", InstallPath = path, Origin = "manual" });
            repo.AddDll(new ModInstanceDll { InstanceId = "test", DllModId = 20, DllName = "AleLuduMod",
                DllVersion = "1.5", InstalledPath = "old.dll" });
            var fakeDll = new ModInstanceInstallerTestsHelpers.FakeDllInstaller();
            var instanceInstaller = new ModInstanceInstaller(repo, new FakeFullModInstaller(), fakeDll);
            var config = new ConfigService();
            var log = new RecordingDiagnosticsOutput();
            var installer = new ModPackInstaller(new ConfigurationBuilder().Build(), config,
                new DllModificationService(config, log), log, instanceInstaller, repo, null,
                dllResolver: new DllReleaseResolver(api.Object));
            var pack = new ModPack { FullMod = new ModPackFullMod { Id = 10, Version = "new" },
                DllMods = [new ModPackDllMod { DllModId = 20, DllModVersion = "1.5" }] };
            using var cts = new CancellationTokenSource();
            var cancelled = await installer.UpdateExistingInstanceAsync("test", pack, "steam",
                new CancelOnFullDone(cts), ct: cts.Token);
            Assert.False(cancelled.Success);
            Assert.Equal(ModPackInstaller.CancelledErrorCode, cancelled.ErrorMessage);
            Assert.Empty(repo.GetDlls("test"));
            Assert.False(File.Exists(Path.Combine(path, "old.dll")));
            var retry = await installer.UpdateExistingInstanceAsync("test", pack, "steam", ct: TestContext.Current.CancellationToken);
            Assert.True(retry.Success);
            Assert.Equal(1, fakeDll.InstallCallCount);
            Assert.Equal("1.5", Assert.Single(repo.GetDlls("test")).DllVersion);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    [Fact]
    public async Task UpdateExisting_FullReplacementReinstallsExternalDllWithSameSha()
    {
        var root = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            await using var db = new DatabaseService(Path.Combine(root, "db.sqlite"));
            await db.InitializeAsync();
            var api = new Mock<ISUSModderApiClient>(MockBehavior.Strict);
            var full = ModInstanceInstallerTestsHelpers.CreateFullMod();
            full.ModVersion = "new";
            var modRepo = new ModRepository(db, api.Object);
            ConfigManager.SetRepository(modRepo);
            modRepo.SaveAllMods([full]);
            var repo = new ModInstanceRepository(db);
            var path = Path.Combine(root, "instance");
            Directory.CreateDirectory(path);
            repo.AddInstance(new ModInstance { InstanceId = "test", DisplayName = "Test", BaseModId = 10,
                BaseModName = "Town of Us", FullModVersion = "old", AmongVersion = "old-game",
                Platform = "steam", InstallPath = path, Origin = "manual" });
            repo.AddDll(new ModInstanceDll { InstanceId = "test", DllModId = null, DllName = "ext", Source = "external",
                Sha256 = "abc", DllVersion = "1", InstalledPath = "ext.dll" });
            var instanceInstaller = new ModInstanceInstaller(repo, new FakeFullModInstaller(),
                new ModInstanceInstallerTestsHelpers.FakeDllInstaller());
            var config = new ConfigService();
            var log = new RecordingDiagnosticsOutput();
            var installer = new ModPackInstaller(new ConfigurationBuilder().Build(), config,
                new DllModificationService(config, log), log, instanceInstaller, repo, null,
                dllResolver: new DllReleaseResolver(api.Object));
            var pack = new ModPack { FullMod = new ModPackFullMod { Id = 10, Version = "new" },
                ExternalDlls = [new ModPackExternalDll { FileName = "ext.dll", Sha256 = "abc", VtStatus = "clean",
                    DownloadUrl = "http://127.0.0.1:9/ext.dll" }] };

            var result = await installer.UpdateExistingInstanceAsync("test", pack, "steam", ct: TestContext.Current.CancellationToken);

            // The FULL swap dropped the external row, so the DLL must be reinstalled (here: attempted and reported), not skipped.
            Assert.Contains("ext.dll", result.FailedMods);
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
    }

    private sealed class CancelOnFullDone(CancellationTokenSource cts) : IProgress<(int percent, string message)>
    {
        public void Report((int percent, string message) value)
        {
            if (value.message == "done") cts.Cancel();
        }
    }

    private sealed class MapWritingDllInstaller : IDllModInstanceInstaller
    {
        public int InstallCallCount { get; private set; }
        public async Task<string?> InstallAsync(ModConfiguration dllMod, ModConfiguration targetMod, string platform)
        {
            InstallCallCount++;
            var path = Path.Combine(targetMod.InstallPath!, "installed.dll");
            await File.WriteAllTextAsync(path, "dll");
            var map = (await InstallationMapManager.LoadInstallationMapAsync(targetMod.InstallPath!))!;
            map.InstalledDlls.Add(new DllModInstallation { ModId = dllMod.Id, AutoUpdateEnabled = false });
            await InstallationMapManager.SaveInstallationMapAsync(targetMod.InstallPath!, map);
            return path;
        }
    }
}
