using SUSModder.Core.Diagnostics;
using SUSModder.Core.Configuration;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// SUS-72 (D): brzegowe przypadki prognozy aktualizacji (wybór wersji docelowej, zgodność dodatków, obce mapy,
/// pliki niestandardowe). Prognoza jest tylko do odczytu, więc testy sprawdzają też brak zapisów.
/// Ścieżki w mapach używają "/" (działa na Windows i Linuksie).
/// </summary>
public sealed class UpdatePreviewServiceEdgeTests : IDisposable
{
    private readonly TempDirectory _temp = new("preview-edge");

    private string ModDir()
    {
        var path = Path.Combine(_temp.Path, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static ModConfiguration Local(string path, string version = "1.0.0", int id = 10) => new()
    {
        Id = id, ModName = "Town of Us", ModType = "full", ModVersion = version, AmongVersion = "2025.4.20", InstallPath = path
    };

    private static ModConfiguration Target(string version = "2.0.0", string among = "2025.6.1") => new()
    {
        Id = 10, ModName = "Town of Us", ModType = "full", ModVersion = version, AmongVersion = among
    };

    private static ModConfiguration DllMod(int id, string version = "2.0.0") => new()
    {
        Id = id, ModName = "Dll" + id, ModType = "dll", ModVersion = version
    };

    private static InstallationMap Map(string path, string version = "1.0.0", int modId = 10, string name = "Town of Us",
        params DllModInstallation[] dlls) => new()
    {
        FullMod = new FullModInstallation { ModId = modId, ModName = name, ModVersion = version, InstallPath = path },
        InstalledDlls = dlls.ToList()
    };

    private static DllModInstallation Dll(int id, string file = "Dll.dll", string version = "1.0.0") => new()
    {
        ModId = id, ModName = "Dll" + id, ModVersion = version, InstallPath = "BepInEx/plugins/" + file
    };

    private static UpdatePreviewService Service(IEnumerable<ModConfiguration> catalog, IUpdateCompatibilityLookup? lookup = null) =>
        new(() => catalog.ToList(), lookup);

    private sealed class FixedLookup(Func<int, CompatibilityInfo?> answer) : IUpdateCompatibilityLookup
    {
        public Task<CompatibilityInfo?> GetAsync(int fullModId, string fullModVersion, int dllModId, string dllModVersion, CancellationToken ct) =>
            Task.FromResult(answer(dllModId));
    }

    private sealed class CancellingLookup(CancellationTokenSource cts) : IUpdateCompatibilityLookup
    {
        public Task<CompatibilityInfo?> GetAsync(int fullModId, string fullModVersion, int dllModId, string dllModVersion, CancellationToken ct)
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<CompatibilityInfo?>(null);
        }
    }

    [Theory]
    [InlineData("F", UpdateAddonStatus.Retained)]
    [InlineData("W", UpdateAddonStatus.Retained)]
    [InlineData("NW", UpdateAddonStatus.RetainedIncompatible)]
    [InlineData("NT", UpdateAddonStatus.RetainedCompatibilityUnknown)]
    [InlineData("???", UpdateAddonStatus.RetainedCompatibilityUnknown)]
    public async Task ExactCompatibilityStatus_MapsToAddonFate(string code, UpdateAddonStatus expected)
    {
        var dir = ModDir();
        await InstallationMapManager.SaveInstallationMapAsync(dir, Map(dir, dlls: Dll(30)));
        var service = Service([DllMod(30)], new FixedLookup(_ => new CompatibilityInfo { StatusCode = code, IsCurrentVersion = true }));

        var preview = await service.BuildPreviewAsync(Local(dir), Target(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expected, Assert.Single(preview.Addons).Status);
    }

    [Fact]
    public async Task OnlyConfirmedCompatibility_CountsAsFullyConfirmed()
    {
        var dir = ModDir();
        await InstallationMapManager.SaveInstallationMapAsync(dir, Map(dir, dlls: [Dll(30, "a.dll"), Dll(31, "b.dll")]));
        var service = Service([DllMod(30), DllMod(31)], new FixedLookup(id =>
            id == 30 ? new CompatibilityInfo { StatusCode = "W", IsCurrentVersion = true } : null));

        var preview = await service.BuildPreviewAsync(Local(dir), Target(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(2, preview.Addons.Count);
        Assert.False(preview.IsCompatibilityFullyConfirmed);
        Assert.False(preview.RequiresAttention);
    }

    [Fact]
    public async Task IncompatibleAddonAndMissingCatalogEntry_RequireAttention()
    {
        var dir = ModDir();
        await InstallationMapManager.SaveInstallationMapAsync(dir, Map(dir, dlls: [Dll(30, "a.dll"), Dll(99, "gone.dll")]));
        var service = Service([DllMod(30)], new FixedLookup(_ => new CompatibilityInfo { StatusCode = "NW", IsCurrentVersion = true }));

        var preview = await service.BuildPreviewAsync(Local(dir), Target(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(UpdateAddonStatus.RetainedIncompatible, preview.Addons.Single(a => a.ModId == 30).Status);
        Assert.Equal(UpdateAddonStatus.NotRestoredMissingCatalog, preview.Addons.Single(a => a.ModId == 99).Status);
        Assert.True(preview.RequiresAttention);
    }

    [Fact]
    public async Task CallerCancellation_IsPropagatedNotTurnedIntoUnknownCompatibility()
    {
        var dir = ModDir();
        await InstallationMapManager.SaveInstallationMapAsync(dir, Map(dir, dlls: Dll(30)));
        using var cts = new CancellationTokenSource();
        var service = Service([DllMod(30)], new CancellingLookup(cts));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.BuildPreviewAsync(Local(dir), Target(), cancellationToken: cts.Token));
    }

    [Fact]
    public async Task MapOfAnotherModId_IsIgnoredEvenWhenNamesMatch()
    {
        var dir = ModDir();
        await InstallationMapManager.SaveInstallationMapAsync(dir, Map(dir, "7.7.7", modId: 99, dlls: Dll(30)));

        var preview = await Service([DllMod(30)]).BuildPreviewAsync(Local(dir, "1.0.0"), Target(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(preview.HasInstallationMap);
        Assert.Equal("1.0.0", preview.CurrentVersion); // wersja z konfiguracji, nie z cudzej mapy
        Assert.DoesNotContain(preview.Addons, a => a.ModId == 30);
    }

    [Fact]
    public async Task MapWithoutIds_IsMatchedByNameIgnoringCase_AndForeignNameIsRejected()
    {
        var dir = ModDir();
        await InstallationMapManager.SaveInstallationMapAsync(dir, Map(dir, "1.5.0", modId: 0, name: "TOWN OF US"));
        var other = ModDir();
        await InstallationMapManager.SaveInstallationMapAsync(other, Map(other, "9.9.9", modId: 0, name: "Other Mod"));
        var service = Service([]);

        var own = await service.BuildPreviewAsync(Local(dir, "1.0.0", id: 0), Target(), cancellationToken: TestContext.Current.CancellationToken);
        var foreign = await service.BuildPreviewAsync(Local(other, "1.0.0", id: 0), Target(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(own.HasInstallationMap);
        Assert.Equal("1.5.0", own.CurrentVersion);
        Assert.False(foreign.HasInstallationMap);
        Assert.Equal("1.0.0", foreign.CurrentVersion);
    }

    [Fact]
    public async Task CorruptMap_DegradesToNoMapAndLeavesTheFileAlone()
    {
        var dir = ModDir();
        var mapPath = Path.Combine(dir, ".susmodder-install.json");
        File.WriteAllText(mapPath, "{oops");

        var preview = await Service([]).BuildPreviewAsync(Local(dir, "1.0.0"), Target(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(preview.IsInstalled);
        Assert.False(preview.HasInstallationMap);
        Assert.Equal("1.0.0", preview.CurrentVersion);
        Assert.Equal("{oops", File.ReadAllText(mapPath));
    }

    [Fact]
    public async Task MapWithBlankVersion_FallsBackToConfiguredVersion()
    {
        var dir = ModDir();
        await InstallationMapManager.SaveInstallationMapAsync(dir, Map(dir, "  "));

        var preview = await Service([]).BuildPreviewAsync(Local(dir, "1.2.0"), Target(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal("1.2.0", preview.CurrentVersion);
    }

    [Fact]
    public async Task UntrackedDllsInPlugins_AreListedSortedAndTrackedByNameAreNot()
    {
        var dir = ModDir();
        var plugins = Path.Combine(dir, "BepInEx", "plugins", "sub");
        Directory.CreateDirectory(plugins);
        File.WriteAllText(Path.Combine(plugins, "zeta.dll"), "z");
        File.WriteAllText(Path.Combine(plugins, "Alpha.dll"), "a");
        File.WriteAllText(Path.Combine(dir, "BepInEx", "plugins", "tracked.dll"), "t");
        File.WriteAllText(Path.Combine(dir, "BepInEx", "plugins", "readme.txt"), "ignored");
        await InstallationMapManager.SaveInstallationMapAsync(dir, Map(dir, dlls: Dll(30, "TRACKED.dll")));

        var preview = await Service([DllMod(30)]).BuildPreviewAsync(Local(dir), Target(), cancellationToken: TestContext.Current.CancellationToken);

        var custom = preview.Addons.Where(a => a.IsCustomFile).Select(a => a.Name).ToArray();
        Assert.Equal(new[] { "Alpha.dll", "zeta.dll" }, custom);
        Assert.All(preview.Addons.Where(a => a.IsCustomFile), a => Assert.True(a.RequiresAttention));
    }

    [Fact]
    public async Task NoPluginsFolder_MeansNoCustomFiles()
    {
        var dir = ModDir();
        await InstallationMapManager.SaveInstallationMapAsync(dir, Map(dir));

        var preview = await Service([]).BuildPreviewAsync(Local(dir), Target(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Empty(preview.Addons);
    }

    [Theory]
    [InlineData(null, "steam")]
    [InlineData("", "steam")]
    [InlineData("  EPIC ", "epic")]
    [InlineData("Steam", "steam")]
    [InlineData("GOG", "gog")]
    public async Task PlatformIsNormalizedIntoPreviewAndTargetKey(string? platform, string expected)
    {
        var dir = ModDir();

        var preview = await Service([]).BuildPreviewAsync(Local(dir), Target("2.0.0", "2025.6.1"), platform, TestContext.Current.CancellationToken);

        Assert.Equal(expected, preview.Platform);
        Assert.Equal($"mod:10|platform:{expected}|version:2.0.0|among:2025.6.1", preview.TargetKey);
    }

    [Fact]
    public async Task UpdateInfoWithoutModObjects_FallsBackToNamesAndVersions()
    {
        var info = new ModUpdateInfo { ModName = "Town of Us", CurrentVersion = "1.0.0", NewVersion = "2.0.0" };

        var preview = await Service([]).BuildPreviewAsync(info, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(preview.IsInstalled);
        Assert.Equal("Town of Us", preview.ModName);
        Assert.Equal("1.0.0", preview.CurrentVersion);
        Assert.Equal("2.0.0", preview.TargetVersion);
    }

    [Fact]
    public async Task InstallPathPointingAtMissingDirectory_IsNotInstalled()
    {
        var preview = await Service([]).BuildPreviewAsync(
            Local(Path.Combine(_temp.Path, "gone")), Target(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(preview.IsInstalled);
        Assert.Equal(UpdateConfigStatus.Unknown, preview.ConfigStatus);
    }

    [Fact]
    public async Task CatalogLoadFailure_DegradesToMissingCatalogAddonsInsteadOfThrowing()
    {
        var dir = ModDir();
        await InstallationMapManager.SaveInstallationMapAsync(dir, Map(dir, dlls: Dll(30)));
        var service = new UpdatePreviewService(() => throw new InvalidOperationException("db locked"));

        var preview = await service.BuildPreviewAsync(Local(dir), Target(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(UpdateAddonStatus.NotRestoredMissingCatalog, Assert.Single(preview.Addons).Status);
    }

    [Fact]
    public async Task ThrowingLogSink_DoesNotBreakPreview_OnCatalogFailureAndCorruptMap()
    {
        var dir = ModDir();
        await InstallationMapManager.SaveInstallationMapAsync(dir, Map(dir, dlls: Dll(30)));
        var service = new UpdatePreviewService(
            () => throw new InvalidOperationException("db locked"), log: new ThrowingLog());

        var preview = await service.BuildPreviewAsync(Local(dir), Target(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(UpdateAddonStatus.NotRestoredMissingCatalog, Assert.Single(preview.Addons).Status);

        var corrupt = ModDir();
        File.WriteAllText(Path.Combine(corrupt, ".susmodder-install.json"), "{oops");
        var degraded = await service.BuildPreviewAsync(Local(corrupt, "1.0.0"), Target(), cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(degraded.HasInstallationMap);
    }

    private sealed class ThrowingLog : IDiagnosticsOutput
    {
        public void Write(string line) => throw new InvalidOperationException("sink failure");
    }

    [Fact]
    public async Task BuildPreviews_EmptyList_ReturnsEmptyAndKeepsOrderForMany()
    {
        var service = Service([]);
        var infos = Enumerable.Range(1, 9).Select(i => new ModUpdateInfo
        {
            ModName = "Mod" + i, CurrentVersion = "1.0", NewVersion = i + ".0",
            LocalMod = new ModConfiguration { Id = i, ModName = "Mod" + i, ModVersion = "1.0" },
            RemoteMod = new ModConfiguration { Id = i, ModName = "Mod" + i, ModVersion = i + ".0" }
        }).ToList();

        Assert.Empty(await service.BuildPreviewsAsync([], cancellationToken: TestContext.Current.CancellationToken));
        var previews = await service.BuildPreviewsAsync(infos, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(infos.Select(i => i.NewVersion), previews.Select(p => p.TargetVersion));
    }

    [Fact]
    public async Task BuildPreview_DoesNotCreateFilesInTheInstallDirectory()
    {
        var dir = ModDir();
        await InstallationMapManager.SaveInstallationMapAsync(dir, Map(dir, dlls: Dll(30)));
        var before = Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories).OrderBy(x => x).ToArray();

        await Service([DllMod(30)]).BuildPreviewAsync(Local(dir), Target(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(before, Directory.GetFileSystemEntries(dir, "*", SearchOption.AllDirectories).OrderBy(x => x).ToArray());
    }

    public void Dispose() => _temp.Dispose();
}
