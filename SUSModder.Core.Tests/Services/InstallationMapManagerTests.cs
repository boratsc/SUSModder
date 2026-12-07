using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Services;

namespace SUSModder.Core.Tests.Services;

public class InstallationMapManagerTests
{
    [Fact]
    public void ImportDiscoveredMods_DoesNotApplyFullModMapToDllCatalogEntryWithSameId()
    {
        var existingConfigs = new List<ModConfiguration>
        {
            new()
            {
                Id = 10,
                ModName = "CrowdedMod",
                ModType = "dll",
                ModVersion = "2.10.0",
                AmongVersion = "ToU",
                InstallPath = null
            }
        };

        var discoveredMaps = new List<InstallationMap>
        {
            new()
            {
                DisplayName = "ToU - shared",
                FullMod = new FullModInstallation
                {
                    ModId = 10,
                    ModName = "Town of Us",
                    ModVersion = "5.5.0",
                    AmongVersion = "2024.6",
                    InstallPath = @"C:\Users\Bartek\AppData\Roaming\Among Us - Mody\ToU - shared"
                }
            }
        };

        var imported = InstallationMapManager.ImportDiscoveredMods(
            discoveredMaps,
            existingConfigs,
            new TestDiagnosticsOutput());

        Assert.Empty(imported);
        var crowdedMod = Assert.Single(existingConfigs);
        Assert.Equal("CrowdedMod", crowdedMod.ModName);
        Assert.Equal("dll", crowdedMod.ModType);
        Assert.Equal("2.10.0", crowdedMod.ModVersion);
        Assert.Null(crowdedMod.InstallPath);
    }

    [Fact]
    public void ImportDiscoveredMods_UpdatesMatchingFullModCatalogEntry()
    {
        var existingConfigs = new List<ModConfiguration>
        {
            new()
            {
                Id = 1,
                ModName = "Town of Us",
                ModType = "full",
                ModVersion = "5.3.1",
                AmongVersion = "2025-3-31",
                InstallPath = null
            }
        };

        var discoveredPath = @"C:\Users\Bartek\AppData\Roaming\Among Us - Mody\Town of Us";
        var discoveredMaps = new List<InstallationMap>
        {
            new()
            {
                DisplayName = "Town of Us",
                FullMod = new FullModInstallation
                {
                    ModId = 1,
                    ModName = "Town of Us",
                    ModVersion = "5.3.1",
                    AmongVersion = "2025-3-31",
                    InstallPath = discoveredPath
                }
            }
        };

        var imported = InstallationMapManager.ImportDiscoveredMods(
            discoveredMaps,
            existingConfigs,
            new TestDiagnosticsOutput());

        var importedMod = Assert.Single(imported);
        Assert.Equal("Town of Us", importedMod.ModName);
        Assert.Equal(discoveredPath, importedMod.InstallPath);
        Assert.Equal(discoveredPath, existingConfigs.Single().InstallPath);
    }

    [Fact]
    public void ImportDiscoveredMods_SkipsIncompleteMapWithoutBaseModIdentity()
    {
        var existingConfigs = new List<ModConfiguration>();
        var discoveredMaps = new List<InstallationMap>
        {
            new()
            {
                DisplayName = "ToU - copy",
                FullMod = new FullModInstallation
                {
                    ModId = 0,
                    ModName = "",
                    ModVersion = "",
                    AmongVersion = "",
                    InstallPath = @"C:\Users\Bartek\AppData\Roaming\Among Us - Mody\ToU - copy"
                }
            }
        };

        var imported = InstallationMapManager.ImportDiscoveredMods(
            discoveredMaps,
            existingConfigs,
            new TestDiagnosticsOutput());

        Assert.Empty(imported);
        Assert.Empty(existingConfigs);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveInstallationMap_WritesNewOrReplacesExistingMap(bool existing)
    {
        var directory = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, ".susmodder-install.json");
            if (existing)
                await File.WriteAllTextAsync(path, "original");

            await InstallationMapManager.SaveInstallationMapAsync(directory, new InstallationMap { DisplayName = "updated" });

            var json = await File.ReadAllTextAsync(path);
            Assert.Contains("\"displayName\": \"updated\"", json);
            Assert.Equal("updated", (await InstallationMapManager.LoadInstallationMapAsync(directory))?.DisplayName);
            Assert.Single(Directory.GetFiles(directory));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task SaveInstallationMap_WriteFailurePreservesOriginalAndCleansOwnTempFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, ".susmodder-install.json");
            var unrelated = Path.Combine(directory, ".susmodder-install.json.other.tmp");
            await File.WriteAllTextAsync(path, "original");
            await File.WriteAllTextAsync(unrelated, "unrelated");
            var failure = new IOException("simulated write failure");

            var thrown = await Assert.ThrowsAsync<IOException>(() => InstallationMapManager.SaveInstallationMapAsync(
                directory, new InstallationMap(), async (stream, _) =>
                {
                    await stream.WriteAsync(new byte[] { 1, 2, 3 });
                    throw failure;
                }));

            Assert.Same(failure, thrown);
            Assert.Equal("original", await File.ReadAllTextAsync(path));
            Assert.Equal("unrelated", await File.ReadAllTextAsync(unrelated));
            Assert.Equal(2, Directory.GetFiles(directory).Length);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task Update_SerializesParallelMutationsAndNormalizesPaths()
    {
        var directory = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await InstallationMapManager.SaveInstallationMapAsync(directory, new InstallationMap { DisplayName = "" });
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            var first = Task.Run(() => InstallationMapManager.UpdateInstallationMapAsync(directory, map =>
            {
                entered.Set();
                if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
                map.DisplayName += "A";
                return true;
            }));
            Assert.True(entered.Wait(TimeSpan.FromSeconds(10)));
            var secondStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var second = Task.Run(async () =>
            {
                secondStarted.SetResult(true);
                return await InstallationMapManager.UpdateInstallationMapAsync(Path.Combine(directory, "."), map =>
                {
                    map.DisplayName += "B";
                    return true;
                });
            });
            await secondStarted.Task;
            release.Set();
            Assert.Equal(InstallationMapManager.UpdateStatus.Updated, await first);
            Assert.Equal(InstallationMapManager.UpdateStatus.Updated, await second);
            Assert.Equal("AB", (await InstallationMapManager.LoadInstallationMapAsync(directory))!.DisplayName);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task Update_MissingCorruptUnchangedAndCallbackFailurePreserveFile()
    {
        var directory = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var file = Path.Combine(directory, ".susmodder-install.json");
            Assert.Equal(InstallationMapManager.UpdateStatus.Missing, await InstallationMapManager.UpdateInstallationMapAsync(directory, _ => true));
            await File.WriteAllTextAsync(file, "{");
            await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => InstallationMapManager.UpdateInstallationMapAsync(directory, _ => true));
            await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => InstallationMapManager.CreateInstallationMapIfMissingAsync(directory, new InstallationMap()));
            Assert.Equal("{", await File.ReadAllTextAsync(file));
            await InstallationMapManager.SaveInstallationMapAsync(directory, new InstallationMap { DisplayName = "original" });
            var original = await File.ReadAllTextAsync(file);
            Assert.Equal(InstallationMapManager.UpdateStatus.Unchanged, await InstallationMapManager.UpdateInstallationMapAsync(directory, map => { map.DisplayName = "ignored"; return false; }));
            await Assert.ThrowsAsync<InvalidOperationException>(() => InstallationMapManager.UpdateInstallationMapAsync(directory, map => { map.DisplayName = "ignored"; throw new InvalidOperationException(); }));
            Assert.Equal(original, await File.ReadAllTextAsync(file));
            Assert.Equal(InstallationMapManager.UpdateStatus.Updated, await InstallationMapManager.UpdateInstallationMapAsync(directory, _ => true));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task Update_RejectsReentrantWritesOnSameAndOtherPaths()
    {
        var directory = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await InstallationMapManager.SaveInstallationMapAsync(directory, new InstallationMap());
            foreach (var path in new[] { directory, Path.Combine(directory, "other") })
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => InstallationMapManager.UpdateInstallationMapAsync(directory, _ =>
                {
                    InstallationMapManager.SaveInstallationMapAsync(path, new InstallationMap()).GetAwaiter().GetResult();
                    return true;
                }));
            }
            Assert.Equal(InstallationMapManager.UpdateStatus.Unchanged, await InstallationMapManager.UpdateInstallationMapAsync(directory, _ => false));
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task Update_MissingDirectory_ThrowsInsteadOfTreatingItAsMissingMap()
    {
        var directory = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() =>
            InstallationMapManager.UpdateInstallationMapAsync(directory, _ => true));
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public async Task CreateIfMissing_DoesNotReplaceExistingMap()
    {
        var directory = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            Assert.True(await InstallationMapManager.CreateInstallationMapIfMissingAsync(directory, new InstallationMap { DisplayName = "first" }));
            Assert.False(await InstallationMapManager.CreateInstallationMapIfMissingAsync(directory, new InstallationMap { DisplayName = "second" }));
            Assert.Equal("first", (await InstallationMapManager.LoadInstallationMapAsync(directory))!.DisplayName);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task MigrateExistingInstallations_DoesNotReplaceExistingMap()
    {
        var directory = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            await InstallationMapManager.SaveInstallationMapAsync(directory, new InstallationMap { DisplayName = "preserved" });
            var mods = new List<ModConfiguration> { new() { Id = 1, ModName = "Existing", ModType = "full", InstallPath = directory } };
            Assert.Equal(0, await InstallationMapManager.MigrateExistingInstallationsAsync(mods, "steam", new TestDiagnosticsOutput()));
            Assert.Equal("preserved", (await InstallationMapManager.LoadInstallationMapAsync(directory))?.DisplayName);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task SetDllAutoUpdate_UpdatesOnlyMatchingEntries()
    {
        var directory = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var map = new InstallationMap();
            map.InstalledDlls.Add(new DllModInstallation { ModId = 12, AutoUpdateEnabled = false });
            map.InstalledDlls.Add(new DllModInstallation { ModId = 13, AutoUpdateEnabled = false });
            await InstallationMapManager.SaveInstallationMapAsync(directory, map);
            var mods = new List<ModConfiguration> { new() { InstallPath = directory } };
            Assert.Equal(1, await InstallationMapManager.SetDllAutoUpdateAsync(12, mods, true));
            Assert.Equal(0, await InstallationMapManager.SetDllAutoUpdateAsync(12, mods, true));
            var result = (await InstallationMapManager.LoadInstallationMapAsync(directory))!;
            Assert.True(result.InstalledDlls.Single(x => x.ModId == 12).AutoUpdateEnabled);
            Assert.False(result.InstalledDlls.Single(x => x.ModId == 13).AutoUpdateEnabled);
            await ModInstanceInstaller.ApplyDllAutoUpdateFlagAsync(directory, 13, true);
            result = (await InstallationMapManager.LoadInstallationMapAsync(directory))!;
            Assert.True(result.InstalledDlls.Single(x => x.ModId == 12).AutoUpdateEnabled);
            Assert.True(result.InstalledDlls.Single(x => x.ModId == 13).AutoUpdateEnabled);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private sealed class TestDiagnosticsOutput : IDiagnosticsOutput
    {
        public void Write(string line)
        {
        }
    }
}
