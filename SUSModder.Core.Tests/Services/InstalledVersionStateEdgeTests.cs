using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// SUS-72 (D): brzegowe przypadki zapisu stanu wersji w mapie instalacji
/// (InstalledVersionState.PersistAndVerifyAsync) i zapisu kompensującego RestoreInstance.
/// </summary>
public class InstalledVersionStateEdgeTests : IDisposable
{
    private readonly TempDirectory _temp = new("version-state");
    private const string MapFile = ".susmodder-install.json";

    private async Task<string> DirWithMapAsync(string name = "mod", Action<InstallationMap>? tweak = null)
    {
        string dir = Path.Combine(_temp.Path, name);
        Directory.CreateDirectory(dir);
        var map = new InstallationMap
        {
            InstanceId = "inst-1",
            FullMod = new FullModInstallation
            {
                ModId = 5, ModName = "Town of Us", ModVersion = "1.0", InstallPath = dir,
                PinnedInstallVersion = "0.9", DisableAutoUpdatePrompt = true, AutoUpdateEnabled = false, IsBeta = true
            },
            InstalledDlls = { new DllModInstallation { ModId = 30, ModName = "Crowded", ModVersion = "2.0", InstallPath = "BepInEx/plugins/Crowded.dll" } }
        };
        tweak?.Invoke(map);
        await InstallationMapManager.SaveInstallationMapAsync(dir, map);
        return dir;
    }

    [Fact]
    public async Task UnpinnedState_ClearsPinEvenWhenCallerPassesOne()
    {
        string dir = await DirWithMapAsync();

        Assert.True(await InstalledVersionState.PersistAndVerifyAsync(dir, "2.0", false, "9.9", false));

        var full = (await InstallationMapManager.LoadInstallationMapAsync(dir))!.FullMod!;
        Assert.Null(full.PinnedInstallVersion);
        Assert.False(full.DisableAutoUpdatePrompt);
        Assert.True(full.AutoUpdateEnabled);
        Assert.False(full.IsBeta);
        Assert.Equal("2.0", full.ModVersion);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BlankInstalledVersion_KeepsRecordedVersion(string? version)
    {
        string dir = await DirWithMapAsync();

        Assert.True(await InstalledVersionState.PersistAndVerifyAsync(dir, version, true, "1.0", false));

        var full = (await InstallationMapManager.LoadInstallationMapAsync(dir))!.FullMod!;
        Assert.Equal("1.0", full.ModVersion);
        Assert.Equal("1.0", full.PinnedInstallVersion);
        Assert.False(full.IsBeta);
    }

    [Fact]
    public async Task PersistLeavesDllRowsAndOwnerUntouched()
    {
        string dir = await DirWithMapAsync();

        Assert.True(await InstalledVersionState.PersistAndVerifyAsync(dir, "2.0", false, null, false));

        var map = (await InstallationMapManager.LoadInstallationMapAsync(dir))!;
        Assert.Equal("inst-1", map.InstanceId);
        var dll = Assert.Single(map.InstalledDlls);
        Assert.Equal("Crowded", dll.ModName);
        Assert.Equal(5, map.FullMod!.ModId);
    }

    [Fact]
    public async Task MapWithoutFullMod_ReturnsFalseAndKeepsFileBytes()
    {
        string dir = await DirWithMapAsync("no-full", m => m.FullMod = null);
        byte[] before = File.ReadAllBytes(Path.Combine(dir, MapFile));
        var log = new RecordingDiagnosticsOutput();

        Assert.False(await InstalledVersionState.PersistAndVerifyAsync(dir, "2.0", true, "2.0", false, log));

        Assert.Equal(before, File.ReadAllBytes(Path.Combine(dir, MapFile)));
        Assert.Contains(log.Messages, m => m.Contains("nie został zapisany"));
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("null")]
    [InlineData("")]
    public async Task UnreadableMap_ReturnsFalseWithoutOverwriting(string content)
    {
        string dir = Path.Combine(_temp.Path, "corrupt");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, MapFile), content);
        var log = new RecordingDiagnosticsOutput();

        Assert.False(await InstalledVersionState.PersistAndVerifyAsync(dir, "2.0", true, "2.0", false, log));

        Assert.Equal(content, File.ReadAllText(Path.Combine(dir, MapFile)));
        Assert.Equal(new[] { MapFile }, Directory.GetFileSystemEntries(dir).Select(Path.GetFileName).ToArray());
        Assert.NotEmpty(log.Messages);
    }

    [Fact]
    public async Task MissingDirectory_ReturnsFalseAndDoesNotCreateIt()
    {
        string dir = Path.Combine(_temp.Path, "gone");

        Assert.False(await InstalledVersionState.PersistAndVerifyAsync(dir, "2.0", true, "2.0", false));

        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public async Task RepeatedAndParallelPersists_AreIdempotentAndLeaveNoTempFiles()
    {
        string dir = await DirWithMapAsync();

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            InstalledVersionState.PersistAndVerifyAsync(dir, "3.0", true, "3.0", true)));

        Assert.All(results, Assert.True);
        var full = (await InstallationMapManager.LoadInstallationMapAsync(dir))!.FullMod!;
        Assert.Equal("3.0", full.ModVersion);
        Assert.Equal("3.0", full.PinnedInstallVersion);
        Assert.Equal(new[] { MapFile }, Directory.GetFileSystemEntries(dir).Select(Path.GetFileName).ToArray());
    }

    // --- RestoreInstance (zapis kompensujący po nieudanej aktualizacji) ---

    private static ModInstance Instance(string id, string version = "1.0") => new()
    {
        InstanceId = id, DisplayName = id, BaseModId = 10, BaseModName = "ToU", FullModVersion = version,
        AmongVersion = "2025.1", Platform = "steam", InstallPath = "/x/" + id, Origin = "manual",
        PinnedVersion = "1.0", AutoUpdateEnabled = true, Notes = "n",
        CreatedAt = "2026-01-01T00:00:00.0000000Z", UpdatedAt = "2026-01-02T00:00:00.0000000Z",
        LastLaunchedAt = "2026-01-03T00:00:00.0000000Z", RepairPausedOrigin = "shared_pack"
    };

    [Fact]
    public async Task RestoreInstance_WritesEveryFieldIncludingTimestamps_UpdateInstanceStampsNow()
    {
        await using var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var repo = new ModInstanceRepository(db);
        repo.AddInstance(Instance("a"));
        var changed = Instance("a", "2.0");
        changed.PinnedVersion = null;
        changed.AutoUpdateEnabled = false;
        changed.LastLaunchedAt = null;
        changed.RepairPausedOrigin = null;

        repo.RestoreInstance(changed);

        var stored = repo.GetInstance("a")!;
        Assert.Equal("2.0", stored.FullModVersion);
        Assert.Equal("2026-01-02T00:00:00.0000000Z", stored.UpdatedAt);
        Assert.Null(stored.PinnedVersion);
        Assert.False(stored.AutoUpdateEnabled);
        Assert.Null(stored.LastLaunchedAt);
        Assert.Null(stored.RepairPausedOrigin);

        repo.UpdateInstance(changed);
        Assert.NotEqual("2026-01-02T00:00:00.0000000Z", repo.GetInstance("a")!.UpdatedAt);
    }

    [Fact]
    public async Task RestoreInstance_ForUnknownIdInsertsNothingAndLeavesOtherRows()
    {
        await using var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var repo = new ModInstanceRepository(db);
        repo.AddInstance(Instance("keep"));

        repo.RestoreInstance(Instance("ghost", "9.9"));

        Assert.Null(repo.GetInstance("ghost"));
        Assert.Equal("1.0", repo.GetInstance("keep")!.FullModVersion);
    }

    [Fact]
    public async Task RestoreInstance_Null_Throws()
    {
        await using var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var repo = new ModInstanceRepository(db);

        Assert.Throws<ArgumentNullException>(() => repo.RestoreInstance(null!));
    }

    public void Dispose() => _temp.Dispose();
}
