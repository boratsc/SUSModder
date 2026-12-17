using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Services;

public sealed class FullModAddonPreservationServiceTests : IDisposable
{
    private readonly TempDirectory _tempDirectory = new();
    private string _tempDir => _tempDirectory.Path;

    [Theory]
    [InlineData("missing")]
    [InlineData("corrupt")]
    [InlineData("foreign")]
    [InlineData("noFullMod")]
    [InlineData("noDlls")]
    [InlineData("nullFullMod")]
    [InlineData("nullDlls")]
    public async Task CaptureFromInstallationMapAsync_InvalidMap_ThrowsAndPreservesFiles(string scenario)
    {
        var modPath = Path.Combine(_tempDir, "Town of Us");
        Directory.CreateDirectory(modPath);
        var originalPath = Path.Combine(modPath, "original.dll");
        var originalBytes = new byte[] { 1, 2, 3, 255 };
        await File.WriteAllBytesAsync(originalPath, originalBytes);
        var mapPath = Path.Combine(modPath, ".susmodder-install.json");
        if (scenario == "foreign")
            await InstallationMapManager.SaveInstallationMapAsync(modPath, CreateMap(modPath, fullModId: 999));
        else if (scenario != "missing")
            await File.WriteAllTextAsync(mapPath, scenario switch
            {
                "corrupt" => "{invalid",
                "noFullMod" => "{\"installedDlls\":[]}",
                "noDlls" => "{\"fullMod\":{\"modId\":10}}",
                "nullFullMod" => "{\"fullMod\":null,\"installedDlls\":[]}",
                _ => "{\"fullMod\":{\"modId\":10},\"installedDlls\":null}"
            });
        var mapBytes = File.Exists(mapPath) ? await File.ReadAllBytesAsync(mapPath) : null;

        await Assert.ThrowsAnyAsync<Exception>(() =>
            CreateService(Array.Empty<ModConfiguration>()).CaptureFromInstallationMapAsync(CreateFullMod(modPath)));

        Assert.Equal(originalBytes, await File.ReadAllBytesAsync(originalPath));
        if (mapBytes == null)
            Assert.False(File.Exists(mapPath));
        else
            Assert.Equal(mapBytes, await File.ReadAllBytesAsync(mapPath));
    }

    [Fact]
    public async Task CaptureFromInstallationMapAsync_MigratedMapOfSameMod_ReturnsSnapshot()
    {
        var modPath = Path.Combine(_tempDir, "Town of Us");
        Directory.CreateDirectory(modPath);
        var migrated = CreateMap(modPath);
        migrated.InstalledBy = "SUSModder (migrated)";
        migrated.InstalledDlls.Clear();
        await InstallationMapManager.SaveInstallationMapAsync(modPath, migrated);

        var snapshot = await CreateService(Array.Empty<ModConfiguration>())
            .CaptureFromInstallationMapAsync(CreateFullMod(modPath));

        Assert.Equal(10, snapshot.FullModId);
        Assert.Empty(snapshot.DllAddons);
    }

    [Fact]
    public async Task CaptureFromInstallationMapAsync_MissingDirectory_Throws()
    {
        await Assert.ThrowsAnyAsync<IOException>(() => CreateService(Array.Empty<ModConfiguration>())
            .CaptureFromInstallationMapAsync(CreateFullMod(Path.Combine(_tempDir, "missing"))));
    }

    [Fact]
    public async Task CaptureFromInstallationMapAsync_NoInstallPath_ReturnsEmptySnapshot()
    {
        var snapshot = await CreateService(Array.Empty<ModConfiguration>())
            .CaptureFromInstallationMapAsync(CreateFullMod(string.Empty));
        Assert.True(snapshot.IsEmpty);
    }

    [Fact]
    public async Task CaptureFromInstallationMapAsync_CapturesDllsAndFullModAutoUpdateFlag()
    {
        var modPath = Path.Combine(_tempDir, "Town of Us");
        Directory.CreateDirectory(modPath);
        await InstallationMapManager.SaveInstallationMapAsync(modPath, CreateMap(modPath));
        var service = CreateService(Array.Empty<ModConfiguration>());

        var snapshot = await service.CaptureFromInstallationMapAsync(CreateFullMod(modPath));

        Assert.False(snapshot.IsEmpty);
        Assert.True(snapshot.FullModAutoUpdateEnabled);
        Assert.True(snapshot.FullModDontShowPostInstallDialog);
        var dll = Assert.Single(snapshot.DllAddons);
        Assert.Equal(30, dll.ModId);
        Assert.True(dll.AutoUpdateEnabled);
    }

    [Fact]
    public async Task RestoreToFullModAsync_ReinstallsDllAndPreservesAutoUpdateFlags()
    {
        var modPath = Path.Combine(_tempDir, "Town of Us");
        Directory.CreateDirectory(modPath);
        var updatedMap = CreateMap(modPath);
        updatedMap.FullMod.AutoUpdateEnabled = false;
        updatedMap.FullMod.DontShowPostInstallDialog = false;
        updatedMap.FullMod.DisableAutoUpdatePrompt = false;
        updatedMap.FullMod.PinnedInstallVersion = null;
        updatedMap.InstalledDlls.Clear();
        await InstallationMapManager.SaveInstallationMapAsync(modPath, updatedMap);
        var snapshot = new FullModAddonSnapshot
        {
            FullModId = 10,
            FullModName = "Town of Us",
            InstallPath = modPath,
            FullModAutoUpdateEnabled = true,
            FullModDontShowPostInstallDialog = true,
            FullModDisableAutoUpdatePrompt = true,
            FullModPinnedInstallVersion = "5.0.0",
            DllAddons = new[]
            {
                new PreservedDllAddon
                {
                    ModId = 30,
                    ModName = "CrowdedMod",
                    ModVersion = "1.2.3",
                    InstallPath = @"BepInEx\plugins\CrowdedMod.dll",
                    InstalledFrom = "https://example.invalid/old.dll",
                    AutoUpdateEnabled = true
                }
            }
        };
        var service = CreateService(
            new[] { CreateDllMod(30, "CrowdedMod") },
            async (_, targetMod, _) =>
            {
                var map = await InstallationMapManager.LoadInstallationMapAsync(targetMod.InstallPath);
                Assert.NotNull(map);
                map!.InstalledDlls.Add(new DllModInstallation
                {
                    ModId = 30,
                    ModName = "CrowdedMod",
                    ModVersion = "2.0.0",
                    InstallPath = @"BepInEx\plugins\CrowdedMod.dll",
                    InstalledFrom = "https://example.invalid/new.dll",
                    InstalledAt = DateTime.Now,
                    LastUpdated = DateTime.Now,
                    AutoUpdateEnabled = false
                });
                await InstallationMapManager.SaveInstallationMapAsync(targetMod.InstallPath!, map);
                return Path.Combine(targetMod.InstallPath!, "BepInEx", "plugins", "CrowdedMod.dll");
            });

        var result = await service.RestoreToFullModAsync(CreateFullMod(modPath), snapshot, "steam");

        Assert.Equal(1, result.RestoredCount);
        Assert.False(result.HasProblems);
        var finalMap = await InstallationMapManager.LoadInstallationMapAsync(modPath);
        Assert.NotNull(finalMap);
        Assert.True(finalMap!.FullMod.AutoUpdateEnabled);
        Assert.True(finalMap.FullMod.DontShowPostInstallDialog);
        Assert.False(finalMap.FullMod.DisableAutoUpdatePrompt);
        Assert.Null(finalMap.FullMod.PinnedInstallVersion);
        Assert.True(Assert.Single(finalMap.InstalledDlls).AutoUpdateEnabled);
    }

    [Fact]
    public async Task RestoreToFullModAsync_ReturnsSkippedMissingCatalog_WhenDllIsUnavailable()
    {
        var modPath = Path.Combine(_tempDir, "Town of Us");
        Directory.CreateDirectory(modPath);
        await InstallationMapManager.SaveInstallationMapAsync(modPath, CreateMap(modPath));
        var snapshot = await CreateService(Array.Empty<ModConfiguration>()).CaptureFromInstallationMapAsync(CreateFullMod(modPath));
        var service = CreateService(Array.Empty<ModConfiguration>());

        var result = await service.RestoreToFullModAsync(CreateFullMod(modPath), snapshot, "steam");

        var item = Assert.Single(result.Items);
        Assert.Equal(DllRestoreStatus.SkippedMissingCatalog, item.Status);
        Assert.Equal(1, result.SkippedCount);
        Assert.True(result.HasProblems);
    }

    [Fact]
    public async Task RestoreToFullModAsync_ConcurrentDllUpdate_PreservesBothChanges()
    {
        await InstallationMapManager.SaveInstallationMapAsync(_tempDir, CreateMap(_tempDir));
        var snapshot = await CreateService(Array.Empty<ModConfiguration>()).CaptureFromInstallationMapAsync(CreateFullMod(_tempDir));
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        Task<InstallationMapManager.UpdateStatus>? concurrent = null;
        var service = CreateService(new[] { CreateDllMod(30, "CrowdedMod") }, (_, _, _) =>
        {
            concurrent = Task.Run(() => InstallationMapManager.UpdateInstallationMapAsync(_tempDir, map =>
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(10)))
                    throw new TimeoutException();
                map.DisplayName = "concurrent dll update";
                map.InstalledDlls[0].AutoUpdateEnabled = false;
                return true;
            }));
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            return Task.FromResult<string?>("installed.dll");
        });

        try
        {
            var restore = service.RestoreToFullModAsync(CreateFullMod(_tempDir), snapshot, "steam");
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            release.Set();
            var result = await restore;
            Assert.Equal(1, result.RestoredCount);
            await concurrent!;
        }
        finally
        {
            release.Set();
            if (concurrent != null) await concurrent;
        }

        var map = (await InstallationMapManager.LoadInstallationMapAsync(_tempDir))!;
        Assert.Equal("concurrent dll update", map.DisplayName);
        Assert.True(Assert.Single(map.InstalledDlls).AutoUpdateEnabled);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task ApplyFullModFlagsAsync_NullOrEmptyPath_DoesNothing(string? path)
    {
        await CreateService(Array.Empty<ModConfiguration>()).ApplyFullModFlagsAsync(path, new FullModAddonSnapshot());
    }

    [Fact]
    public async Task ApplyFullModFlagsAsync_MissingMap_DoesNothing()
    {
        await CreateService(Array.Empty<ModConfiguration>()).ApplyFullModFlagsAsync(_tempDir, new FullModAddonSnapshot());
        Assert.False(File.Exists(Path.Combine(_tempDir, ".susmodder-install.json")));
    }

    [Fact]
    public async Task ApplyFullModFlagsAsync_CorruptMap_PropagatesErrorAndPreservesFile()
    {
        var path = Path.Combine(_tempDir, ".susmodder-install.json");
        const string invalidJson = "{invalid";
        await File.WriteAllTextAsync(path, invalidJson);

        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() =>
            CreateService(Array.Empty<ModConfiguration>()).ApplyFullModFlagsAsync(_tempDir, new FullModAddonSnapshot()));
        Assert.Equal(invalidJson, await File.ReadAllTextAsync(path));
    }

    [Fact]
    public async Task ApplyFullModFlagsAsync_ConcurrentUpdate_PreservesBothChanges()
    {
        await InstallationMapManager.SaveInstallationMapAsync(_tempDir, CreateMap(_tempDir));
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var concurrent = Task.Run(() => InstallationMapManager.UpdateInstallationMapAsync(_tempDir, map =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(10)))
                throw new TimeoutException();
            map.DisplayName = "concurrent";
            map.InstalledDlls[0].AutoUpdateEnabled = false;
            return true;
        }));

        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            var apply = CreateService(Array.Empty<ModConfiguration>()).ApplyFullModFlagsAsync(_tempDir,
                new FullModAddonSnapshot { FullModAutoUpdateEnabled = false, FullModDontShowPostInstallDialog = false });
            release.Set();
            await Task.WhenAll(concurrent, apply);
        }
        finally
        {
            release.Set();
            await concurrent;
        }

        var result = (await InstallationMapManager.LoadInstallationMapAsync(_tempDir))!;
        Assert.Equal("concurrent", result.DisplayName);
        Assert.False(result.FullMod.AutoUpdateEnabled);
        Assert.False(result.FullMod.DontShowPostInstallDialog);
        Assert.False(Assert.Single(result.InstalledDlls).AutoUpdateEnabled);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private static FullModAddonPreservationService CreateService(
        IEnumerable<ModConfiguration> catalog,
        Func<ModConfiguration, ModConfiguration, string, Task<string?>>? installer = null) => new(
            () => catalog.ToList(),
            installer ?? ((_, _, _) => Task.FromResult<string?>("installed.dll")),
            new RecordingDiagnosticsOutput(),
            CreateResolver());

    private static DllReleaseResolver CreateResolver()
    {
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(x => x.ResolveDllReleaseAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string>(),
                It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<DllResolveDto>
            {
                StatusCode = 200, Data = new DllResolveDto { Version = "2.0.0" }
            });
        return new DllReleaseResolver(api.Object);
    }

    private static ModConfiguration CreateFullMod(string installPath) => new()
    {
        Id = 10,
        ModName = "Town of Us",
        ModType = "full",
        ModVersion = "5.0.0",
        InstallPath = installPath
    };

    private static ModConfiguration CreateDllMod(int id, string name) => new()
    {
        Id = id,
        ModName = name,
        ModType = "dll",
        ModVersion = "2.0.0",
        GitHubRepoOrLink = "https://example.invalid/new.dll",
        DllInstallPath = @"BepInEx\plugins"
    };

    private static InstallationMap CreateMap(string installPath, int fullModId = 10) => new()
    {
        InstalledAt = DateTime.Now,
        InstalledBy = "test",
        Platform = "steam",
        FullMod = new FullModInstallation
        {
            ModId = fullModId,
            ModName = fullModId == 10 ? "Town of Us" : "Other Mod",
            ModVersion = "5.0.0",
            InstallPath = installPath,
            AutoUpdateEnabled = true,
            DontShowPostInstallDialog = true,
            DisableAutoUpdatePrompt = true,
            PinnedInstallVersion = "5.0.0"
        },
        InstalledDlls = new List<DllModInstallation>
        {
            new()
            {
                ModId = 30,
                ModName = "CrowdedMod",
                ModVersion = "1.2.3",
                InstallPath = @"BepInEx\plugins\CrowdedMod.dll",
                InstalledFrom = "https://example.invalid/old.dll",
                InstalledAt = DateTime.Now,
                LastUpdated = DateTime.Now,
                AutoUpdateEnabled = true
            }
        }
    };

}
