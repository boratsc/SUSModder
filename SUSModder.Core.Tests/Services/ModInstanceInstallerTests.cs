using System.Text;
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

public class ModInstanceInstallerTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _previousModsInstallPath;

    public ModInstanceInstallerTests()
    {
        _previousModsInstallPath = PathSettings.ModsInstallPath;
        _tempDir = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        PathSettings.SetCustomPath(_tempDir);
    }

    [Fact]
    public async Task InstallFullModInstance_CreatesRepositoryRowAndInstallationMapV2()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var fakeFullInstaller = new FakeFullModInstaller();
        var service = new ModInstanceInstaller(repo, fakeFullInstaller);
        var requestedPath = Path.Combine(_tempDir, "ToU - friends");
        var fullMod = CreateFullMod();

        var instance = await service.InstallFullModInstanceAsync(
            fullMod,
            "ToU - friends",
            "steam",
            requestedInstallPath: requestedPath,
            notes: "Friday lobby");

        var stored = repo.GetInstance(instance.InstanceId);
        var map = await InstallationMapManager.LoadInstallationMapAsync(requestedPath);

        Assert.NotNull(stored);
        Assert.Equal("ToU - friends", stored.DisplayName);
        Assert.Equal(10, stored.BaseModId);
        Assert.Equal(requestedPath, stored.InstallPath);
        Assert.Null(fullMod.InstallPath);
        Assert.Equal(requestedPath, fakeFullInstaller.LastTargetPath);
        Assert.NotNull(map);
        Assert.Equal("2.0", map.Version);
        Assert.Equal(instance.InstanceId, map.InstanceId);
        Assert.Equal("ToU - friends", map.DisplayName);
        Assert.Equal("manual", map.Origin);
        Assert.Equal("steam", map.Platform);
        Assert.Equal("Friday lobby", map.Metadata.Notes);
        Assert.Equal(10, map.FullMod.ModId);
        Assert.Equal(requestedPath, map.FullMod.InstallPath);
    }

    [Fact]
    public async Task InstallFullModInstance_RejectsNonEmptyRequestedDirectory()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());
        var requestedPath = Path.Combine(_tempDir, "existing");
        Directory.CreateDirectory(requestedPath);
        File.WriteAllText(Path.Combine(requestedPath, "keep.txt"), "do not overwrite");

        var ex = await Assert.ThrowsAsync<IOException>(() => service.InstallFullModInstanceAsync(
            CreateFullMod(),
            "Existing",
            "steam",
            requestedInstallPath: requestedPath));

        Assert.Equal("mod_instance_target_not_empty", ex.Message);
        Assert.Empty(repo.GetAllInstances());
    }

    [Fact]
    public async Task InstallDllToInstance_UsesSelectedInstancePathAndStoresDllRow()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var installPath = Path.Combine(_tempDir, "instance-a");
        Directory.CreateDirectory(installPath);
        var instance = CreateInstance("instance-a", installPath);
        repo.AddInstance(instance);
        await InstallationMapManager.SaveInstallationMapAsync(installPath, new InstallationMap
        {
            Version = "2.0",
            InstanceId = instance.InstanceId,
            DisplayName = instance.DisplayName,
            Platform = "steam",
            FullMod = new FullModInstallation
            {
                ModId = instance.BaseModId,
                ModName = instance.BaseModName,
                InstallPath = installPath
            }
        });

        var fakeDllInstaller = new FakeDllInstaller();
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller(), fakeDllInstaller);
        var dllMod = CreateDllMod();

        var dll = await service.InstallDllToInstanceAsync(dllMod, instance.InstanceId, "steam");

        Assert.Equal(instance.InstallPath, fakeDllInstaller.LastTargetMod?.InstallPath);
        Assert.Equal("steam", fakeDllInstaller.LastPlatform);
        Assert.Equal(20, dll.DllModId);
        Assert.Equal("AleLuduMod", dll.DllName);
        Assert.Equal(Path.Combine("BepInEx", "plugins", "AleLuduMod.dll"), dll.InstalledPath);
        Assert.Single(repo.GetDlls(instance.InstanceId));
    }

    [Fact]
    public async Task CloneInstance_CreatesSeparateFolderAndHonorsCopyOptions()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var sourcePath = Path.Combine(_tempDir, "source-pack");
        var pluginsDir = Path.Combine(sourcePath, "BepInEx", "plugins");
        Directory.CreateDirectory(pluginsDir);
        var dllPath = Path.Combine(pluginsDir, "Extra.dll");
        await File.WriteAllTextAsync(dllPath, "dll", TestContext.Current.CancellationToken);
        var integrationPath = Path.Combine(pluginsDir, "integration.dll");
        await File.WriteAllTextAsync(integrationPath, "integration", TestContext.Current.CancellationToken);

        var source = CreateInstance("source-id", sourcePath);
        source.DisplayName = "ToU - source";
        repo.AddInstance(source);
        repo.AddDll(new ModInstanceDll
        {
            InstanceId = source.InstanceId,
            DllModId = 20,
            DllName = "Extra",
            InstalledPath = Path.Combine("BepInEx", "plugins", "Extra.dll")
        });
        await InstallationMapManager.SaveInstallationMapAsync(sourcePath, new InstallationMap
        {
            Version = "2.0",
            InstanceId = source.InstanceId,
            DisplayName = source.DisplayName,
            InstalledDlls =
            {
                new DllModInstallation { ModId = 20, ModName = "Extra", InstallPath = "BepInEx/plugins/Extra.dll" }
            }
        });

        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());
        var clone = await service.CloneInstanceAsync(
            source.InstanceId,
            new ModInstanceCloneOptions
            {
                NewDisplayName = "ToU - copy",
                CopyDlls = false,
                CopyTouConfig = false,
                CopyPinnedVersion = false
            });

        Assert.NotEqual(source.InstanceId, clone.InstanceId);
        Assert.Equal("clone", clone.Origin);
        Assert.NotEqual(sourcePath, clone.InstallPath);
        Assert.True(Directory.Exists(clone.InstallPath));
        Assert.False(File.Exists(Path.Combine(clone.InstallPath, "BepInEx", "plugins", "Extra.dll")));
        // Abandoned integration files are now ordinary user files, not selectively deleted.
        Assert.True(File.Exists(Path.Combine(clone.InstallPath, "BepInEx", "plugins", "integration.dll")));
        Assert.Empty(repo.GetDlls(clone.InstanceId));
        Assert.Equal(2, repo.GetAllInstances().Count);

        var cloneMap = await InstallationMapManager.LoadInstallationMapAsync(clone.InstallPath);
        Assert.Equal(clone.InstanceId, cloneMap?.InstanceId);
        Assert.Empty(cloneMap?.InstalledDlls ?? []);
    }

    [Fact]
    public async Task DeleteInstance_WithMatchingMap_RemovesFilesAndRepositoryRow()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var installPath = Path.Combine(_tempDir, "instance-delete-ok");
        Directory.CreateDirectory(installPath);
        File.WriteAllText(Path.Combine(installPath, "keep.txt"), "x");
        var instance = CreateInstance("instance-delete-ok", installPath);
        repo.AddInstance(instance);
        await InstallationMapManager.SaveInstallationMapAsync(installPath, new InstallationMap
        {
            Version = "2.0",
            InstanceId = instance.InstanceId,
            DisplayName = instance.DisplayName
        });
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        await service.DeleteInstanceAsync(instance.InstanceId, deleteFiles: true);

        Assert.False(Directory.Exists(installPath));
        Assert.Null(repo.GetInstance(instance.InstanceId));
    }

    [Fact]
    public async Task DeleteInstance_WithoutMap_StillRemovesFilesAndRepositoryRow()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var installPath = Path.Combine(_tempDir, "instance-delete-no-map");
        Directory.CreateDirectory(installPath);
        File.WriteAllText(Path.Combine(installPath, "keep.txt"), "x");
        var instance = CreateInstance("instance-delete-no-map", installPath);
        repo.AddInstance(instance);
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        await service.DeleteInstanceAsync(instance.InstanceId, deleteFiles: true);

        Assert.False(Directory.Exists(installPath));
        Assert.Null(repo.GetInstance(instance.InstanceId));
    }

    [Fact]
    public async Task DeleteInstance_WithEmptyMapInstanceId_HealsAndRemoves()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var installPath = Path.Combine(_tempDir, "instance-delete-empty-id");
        Directory.CreateDirectory(installPath);
        File.WriteAllText(Path.Combine(installPath, "keep.txt"), "x");
        var instance = CreateInstance("instance-delete-empty-id", installPath);
        repo.AddInstance(instance);
        await InstallationMapManager.SaveInstallationMapAsync(installPath, new InstallationMap
        {
            Version = "1.0",
            InstanceId = null,
            DisplayName = instance.DisplayName
        });
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        await service.DeleteInstanceAsync(instance.InstanceId, deleteFiles: true);

        Assert.False(Directory.Exists(installPath));
        Assert.Null(repo.GetInstance(instance.InstanceId));
    }

    [Fact]
    public async Task DeleteInstance_WithMismatchedMapInstanceId_ThrowsAndKeepsFiles()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var installPath = Path.Combine(_tempDir, "instance-delete-mismatch");
        Directory.CreateDirectory(installPath);
        File.WriteAllText(Path.Combine(installPath, "keep.txt"), "x");
        var instance = CreateInstance("instance-delete-mismatch", installPath);
        repo.AddInstance(instance);
        await InstallationMapManager.SaveInstallationMapAsync(installPath, new InstallationMap
        {
            Version = "2.0",
            InstanceId = "other-instance-id",
            DisplayName = instance.DisplayName
        });
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DeleteInstanceAsync(instance.InstanceId, deleteFiles: true));

        Assert.Equal("mod_instance_delete_map_mismatch", ex.Message);
        Assert.True(Directory.Exists(installPath));
        Assert.NotNull(repo.GetInstance(instance.InstanceId));
    }

    [Fact]
    public async Task DeleteInstance_FindsMapUnderEpicAmongUsSubdirectory()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var installPath = Path.Combine(_tempDir, "instance-delete-epic");
        var amongUsPath = Path.Combine(installPath, "AmongUs");
        Directory.CreateDirectory(amongUsPath);
        File.WriteAllText(Path.Combine(amongUsPath, "Among Us.exe"), "x");
        var instance = CreateInstance("instance-delete-epic", installPath);
        repo.AddInstance(instance);
        await InstallationMapManager.SaveInstallationMapAsync(amongUsPath, new InstallationMap
        {
            Version = "2.0",
            InstanceId = instance.InstanceId,
            DisplayName = instance.DisplayName,
            Platform = "epic"
        });
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        await service.DeleteInstanceAsync(instance.InstanceId, deleteFiles: true);

        Assert.False(Directory.Exists(installPath));
        Assert.Null(repo.GetInstance(instance.InstanceId));
    }

    [Fact]
    public async Task RenameInstance_UpdatesRepositoryAndInstallationMapMetadata()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var installPath = Path.Combine(_tempDir, "instance-rename");
        Directory.CreateDirectory(installPath);
        var instance = CreateInstance("instance-rename", installPath);
        repo.AddInstance(instance);
        await InstallationMapManager.SaveInstallationMapAsync(installPath, new InstallationMap
        {
            Version = "2.0",
            InstanceId = instance.InstanceId,
            DisplayName = instance.DisplayName
        });
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        await service.RenameInstanceAsync(instance.InstanceId, "ToU - renamed");

        var stored = repo.GetInstance(instance.InstanceId);
        var map = await InstallationMapManager.LoadInstallationMapAsync(installPath);
        Assert.Equal("ToU - renamed", stored?.DisplayName);
        Assert.Equal("ToU - renamed", map?.DisplayName);
    }

    [Fact]
    public async Task UpdateInstanceAsync_RestoresDllAutoUpdateFlagFromInstallationMap()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var installPath = Path.Combine(_tempDir, "instance-update");
        Directory.CreateDirectory(installPath);
        var instance = CreateInstance("instance-update", installPath);
        repo.AddInstance(instance);
        repo.AddDll(new ModInstanceDll
        {
            InstanceId = instance.InstanceId,
            DllModId = 20,
            DllName = "AleLuduMod",
            DllVersion = "1.0",
            Source = "catalog",
            InstalledPath = Path.Combine("BepInEx", "plugins", "AleLuduMod.dll"),
            CreatedAt = DateTime.UtcNow.ToString("O")
        });
        await InstallationMapManager.SaveInstallationMapAsync(installPath, new InstallationMap
        {
            Version = "2.0",
            InstanceId = instance.InstanceId,
            DisplayName = instance.DisplayName,
            Platform = "steam",
            FullMod = new FullModInstallation
            {
                ModId = instance.BaseModId,
                ModName = instance.BaseModName,
                InstallPath = installPath
            },
            InstalledDlls = new List<DllModInstallation>
            {
                new()
                {
                    ModId = 20,
                    ModName = "AleLuduMod",
                    ModVersion = "1.0",
                    InstallPath = Path.Combine("BepInEx", "plugins", "AleLuduMod.dll"),
                    InstalledFrom = "https://example.test/aleludu-old.dll",
                    InstalledAt = DateTime.Now,
                    LastUpdated = DateTime.Now,
                    AutoUpdateEnabled = true
                }
            }
        });
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(x => x.ResolveDllReleaseAsync(20, It.IsAny<string?>(), "steam", "1.0", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<DllResolveDto> { StatusCode = 200, Data = new DllResolveDto { Version = "2.0" } });
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller(), new FakeDllInstaller(),
            InstallationMapManager.SaveInstallationMapAsync, new DllReleaseResolver(api.Object));

        await service.UpdateInstanceAsync(
            instance.InstanceId,
            CreateFullMod(),
            new[] { CreateDllMod() },
            "steam");

        var map = await InstallationMapManager.LoadInstallationMapAsync(installPath);
        Assert.NotNull(map);
        Assert.True(Assert.Single(map!.InstalledDlls).AutoUpdateEnabled);
    }

    [Fact]
    public async Task UpdateInstanceAsync_DllInstallerFailureRemovesOrphanAndLogsWarning()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var path = Path.Combine(_tempDir, "failed-restore");
        Directory.CreateDirectory(path);
        var instance = CreateInstance("failed-restore", path);
        repo.AddInstance(instance);
        repo.AddDll(new ModInstanceDll { InstanceId = instance.InstanceId, DllModId = 20,
            DllName = "AleLuduMod", DllVersion = "1.0", InstalledPath = "old.dll" });
        await File.WriteAllTextAsync(Path.Combine(path, "old.dll"), "old", TestContext.Current.CancellationToken);
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(x => x.ResolveDllReleaseAsync(20, It.IsAny<string?>(), "steam", "1.0", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<DllResolveDto> { StatusCode = 200, Data = new DllResolveDto { Version = "2.0" } });
        var dll = new Mock<IDllModInstanceInstaller>();
        dll.Setup(x => x.InstallAsync(It.IsAny<ModConfiguration>(), It.IsAny<ModConfiguration>(), "steam"))
            .ThrowsAsync(new IOException("download failed"));
        var log = new TestDiagnosticsOutput();
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller(), dll.Object,
            InstallationMapManager.SaveInstallationMapAsync, new DllReleaseResolver(api.Object));

        await service.UpdateInstanceAsync(instance.InstanceId, CreateFullMod(), new[] { CreateDllMod() }, "steam", log: log);

        Assert.Empty(repo.GetDlls(instance.InstanceId));
        Assert.False(File.Exists(Path.Combine(path, "old.dll")));
        Assert.Contains(log.Messages, message => message.Contains("Ostrzeżenie") && message.Contains("download failed"));
        dll.Verify(x => x.InstallAsync(It.IsAny<ModConfiguration>(), It.IsAny<ModConfiguration>(), "steam"), Times.Once);
    }

    public void Dispose()
    {
        PathSettings.SetCustomPath(_previousModsInstallPath);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CloneInstance_EpicInstance_RemovesDllFromActualGamePath(bool rowIncludesAmongUsPrefix)
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var installPath = Path.Combine(_tempDir, "epic-source");
        var gamePath = Path.Combine(installPath, "AmongUs");
        Directory.CreateDirectory(Path.Combine(gamePath, "BepInEx", "plugins"));
        await File.WriteAllTextAsync(Path.Combine(gamePath, "Among Us.exe"), "vanilla", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Combine(gamePath, "BepInEx", "plugins", "Alpha.dll"), "alpha", TestContext.Current.CancellationToken);
        // Canonical rows are relative to InstallPath; legacy Epic rows were relative to the game directory.
        var dllRelative = rowIncludesAmongUsPrefix
            ? Path.Combine("AmongUs", "BepInEx", "plugins", "Alpha.dll")
            : Path.Combine("BepInEx", "plugins", "Alpha.dll");

        var source = CreateInstance("epic-source", installPath);
        source.Platform = "epic";
        repo.AddInstance(source);
        repo.AddDll(new ModInstanceDll
        {
            InstanceId = source.InstanceId,
            DllModId = 20,
            DllName = "Alpha",
            InstalledPath = dllRelative
        });
        await InstallationMapManager.SaveInstallationMapAsync(gamePath, new InstallationMap
        {
            Version = "2.0",
            InstanceId = source.InstanceId,
            DisplayName = source.DisplayName,
            Platform = "epic",
            InstalledDlls =
            {
                new DllModInstallation { ModId = 20, ModName = "Alpha", InstallPath = dllRelative }
            }
        });

        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());
        var clone = await service.CloneInstanceAsync(
            source.InstanceId,
            new ModInstanceCloneOptions { NewDisplayName = "Epic copy", CopyDlls = false },
            log: new TestDiagnosticsOutput());

        var cloneGamePath = Path.Combine(clone.InstallPath, "AmongUs");
        Assert.True(File.Exists(Path.Combine(cloneGamePath, "Among Us.exe")));
        Assert.False(Directory.Exists(Path.Combine(clone.InstallPath, "AmongUs", "AmongUs")));
        Assert.False(File.Exists(Path.Combine(cloneGamePath, "BepInEx", "plugins", "Alpha.dll")));
        Assert.Empty(repo.GetDlls(clone.InstanceId));
        Assert.True(File.Exists(Path.Combine(installPath, "AmongUs", "BepInEx", "plugins", "Alpha.dll")));
    }

    [Fact]
    public async Task CloneInstance_EpicDllRowOutsideClone_DoesNotDeleteSourceFile()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var installPath = Path.Combine(_tempDir, "epic-source-absolute-row");
        var gamePath = Path.Combine(installPath, "AmongUs");
        var plugins = Path.Combine(gamePath, "BepInEx", "plugins");
        Directory.CreateDirectory(plugins);
        var sourceDll = Path.Combine(plugins, "Alpha.dll");
        await File.WriteAllTextAsync(sourceDll, "alpha", TestContext.Current.CancellationToken);

        var source = CreateInstance("epic-source-absolute-row", installPath);
        source.Platform = "epic";
        repo.AddInstance(source);
        repo.AddDll(new ModInstanceDll
        {
            InstanceId = source.InstanceId,
            DllModId = 20,
            DllName = "Alpha",
            InstalledPath = sourceDll
        });

        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());
        var clone = await service.CloneInstanceAsync(
            source.InstanceId,
            new ModInstanceCloneOptions { NewDisplayName = "Epic absolute-row copy", CopyDlls = false });

        Assert.True(File.Exists(sourceDll));
        Assert.True(File.Exists(Path.Combine(clone.InstallPath, "AmongUs", "BepInEx", "plugins", "Alpha.dll")));
    }

    [Fact]
    public async Task Mapper_ExternalDllRow_ResolvesInsideEpicInstallPath()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var installPath = Path.Combine(_tempDir, "epic-export");
        var gamePath = Path.Combine(installPath, "AmongUs");
        Directory.CreateDirectory(Path.Combine(gamePath, "BepInEx", "plugins", "External"));
        var modBytes = Encoding.UTF8.GetBytes("external dll");
        await File.WriteAllBytesAsync(
            Path.Combine(gamePath, "BepInEx", "plugins", "External", "external.dll"),
            modBytes,
            TestContext.Current.CancellationToken);

        var instance = CreateInstance("epic-export", installPath);
        instance.Platform = "epic";
        repo.AddInstance(instance);
        repo.AddDll(new ModInstanceDll
        {
            InstanceId = instance.InstanceId,
            DllName = "external.dll",
            Source = "external",
            Sha256 = Sha256Verifier.ComputeHex(modBytes),
            VtStatus = "clean",
            InstalledPath = Path.Combine("BepInEx", "plugins", "External", "external.dll")
        });

        var request = new InstanceToModPackMapper(repo).Map(instance.InstanceId);

        var external = Assert.Single(request.ExternalDlls);
        Assert.Equal(Sha256Verifier.ComputeHex(modBytes), external.FileSha256);
        Assert.Equal(modBytes.Length, external.FileSize);
        Assert.Single(request.ExternalDllFilePaths);
        Assert.Equal(
            Path.GetFullPath(Path.Combine(gamePath, "BepInEx", "plugins", "External", "external.dll")),
            Path.GetFullPath(request.ExternalDllFilePaths[0]));
    }

    [Fact]
    public async Task Mapper_ExternalDllRowWithoutAmongUsPrefix_ResolvesInsideEpicGameDirectory()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var repo = new ModInstanceRepository(db);
        var installPath = Path.Combine(_tempDir, "epic-export-canonical");
        var gamePath = Path.Combine(installPath, "AmongUs");
        Directory.CreateDirectory(Path.Combine(gamePath, "BepInEx", "plugins", "External"));
        var modBytes = Encoding.UTF8.GetBytes("canonical row dll");
        await File.WriteAllBytesAsync(
            Path.Combine(gamePath, "BepInEx", "plugins", "External", "external.dll"),
            modBytes,
            TestContext.Current.CancellationToken);

        var instance = CreateInstance("epic-export-canonical", installPath);
        instance.Platform = "epic";
        repo.AddInstance(instance);
        repo.AddDll(new ModInstanceDll
        {
            InstanceId = instance.InstanceId,
            DllName = "external.dll",
            Source = "external",
            Sha256 = Sha256Verifier.ComputeHex(modBytes),
            VtStatus = "clean",
            InstalledPath = Path.Combine("BepInEx", "plugins", "External", "external.dll")
        });

        var request = new InstanceToModPackMapper(repo).Map(instance.InstanceId);

        var external = Assert.Single(request.ExternalDlls);
        Assert.Equal(Sha256Verifier.ComputeHex(modBytes), external.FileSha256);
        // Plik leży w katalogu gry instancji Epic; wcześniejszy odczyt dokładał drugie "AmongUs".
        Assert.DoesNotContain("AmongUs" + Path.DirectorySeparatorChar + "AmongUs", request.ExternalDllFilePaths[0]);
        Assert.Equal(
            Path.GetFullPath(Path.Combine(gamePath, "BepInEx", "plugins", "External", "external.dll")),
            Path.GetFullPath(request.ExternalDllFilePaths[0]));
    }

    private async Task<DatabaseService> CreateInitializedDatabaseAsync()
    {
        var db = new DatabaseService(Path.Combine(_tempDir, Guid.NewGuid().ToString("N"), "susmodder.db"));
        await db.InitializeAsync();
        return db;
    }

    private static ModConfiguration CreateFullMod()
    {
        return new ModConfiguration
        {
            Id = 10,
            ModName = "Town of Us",
            ModType = "full",
            ModVersion = "5.4.0",
            AmongVersion = "2024.6",
            GitHubRepoOrLink = "https://example.test/tou.zip"
        };
    }

    private static ModConfiguration CreateDllMod()
    {
        return new ModConfiguration
        {
            Id = 20,
            ModName = "AleLuduMod",
            ModType = "dll",
            ModVersion = "2.0",
            DllInstallPath = Path.Combine("BepInEx", "plugins"),
            GitHubRepoOrLink = "https://example.test/aleludu.dll"
        };
    }

    private static ModInstance CreateInstance(string id, string installPath)
    {
        return new ModInstance
        {
            InstanceId = id,
            DisplayName = "ToU - instance",
            BaseModId = 10,
            BaseModName = "Town of Us",
            FullModVersion = "5.4.0",
            AmongVersion = "2024.6",
            Platform = "steam",
            InstallPath = installPath,
            Origin = "manual"
        };
    }

    private sealed class FakeFullModInstaller : IFullModInstanceInstaller
    {
        public string? LastTargetPath { get; private set; }

        public Task<ModInstallResult> InstallAsync(
            ModConfiguration modConfig,
            string targetInstallPath,
            string platform,
            IProgressReporter progress,
            IDiagnosticsOutput log,
            ModManagerUserCallbacks userCallbacks,
            Action<string>? onSpeedUpdate = null)
        {
            LastTargetPath = targetInstallPath;
            Directory.CreateDirectory(targetInstallPath);
            File.WriteAllText(Path.Combine(targetInstallPath, "Among Us.exe"), string.Empty);
            return Task.FromResult(ModInstallResult.Succeeded());
        }
    }

    private sealed class FakeDllInstaller : IDllModInstanceInstaller
    {
        public ModConfiguration? LastTargetMod { get; private set; }
        public string? LastPlatform { get; private set; }

        public async Task<string?> InstallAsync(ModConfiguration dllMod, ModConfiguration targetMod, string platform)
        {
            LastTargetMod = targetMod;
            LastPlatform = platform;
            var targetDir = Path.Combine(targetMod.InstallPath!, dllMod.DllInstallPath ?? string.Empty);
            Directory.CreateDirectory(targetDir);
            var targetPath = Path.Combine(targetDir, $"{dllMod.ModName}.dll");
            File.WriteAllText(targetPath, string.Empty);
            var map = await InstallationMapManager.LoadInstallationMapAsync(targetMod.InstallPath);
            if (map != null)
            {
                map.InstalledDlls.RemoveAll(d => d.ModId == dllMod.Id);
                map.InstalledDlls.Add(new DllModInstallation
                {
                    ModId = dllMod.Id,
                    ModName = dllMod.ModName,
                    ModVersion = dllMod.ModVersion,
                    InstallPath = Path.Combine(dllMod.DllInstallPath ?? string.Empty, $"{dllMod.ModName}.dll"),
                    InstalledFrom = dllMod.GitHubRepoOrLink,
                    InstalledAt = DateTime.Now,
                    LastUpdated = DateTime.Now,
                    AutoUpdateEnabled = false
                });
                await InstallationMapManager.SaveInstallationMapAsync(targetMod.InstallPath!, map);
            }

            return targetPath;
        }
    }
}
