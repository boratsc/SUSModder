using Microsoft.Extensions.Configuration;
using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// SUS-72 (D): ścieżki błędów instalacji i aktualizacji zestawu (brak miejsca, błąd instalatora,
/// brak wpisu w katalogu, brak instancji). Atrapy instalatorów, baza w katalogu tymczasowym.
/// </summary>
[Collection("Mod pack installation")]
public class ModPackInstallerFailureTests : IDisposable
{
    private readonly TempDirectory _temp = new("pack-failure");
    private readonly string _previousModsInstallPath = PathSettings.ModsInstallPath;
    private readonly string? _previousTouPath = ModInstanceTouConfigService.SettingsPathOverride;

    public ModPackInstallerFailureTests()
    {
        PathSettings.SetCustomPath(_temp.Path);
        ModInstanceTouConfigService.SettingsPathOverride = Path.Combine(
            _temp.Path, "LocalLow", "Innersloth", "Among Us", ModInstanceTouConfigService.DefaultConfigName);
    }

    private sealed class Context(DatabaseService db, ModInstanceRepository repo, ModPackInstaller installer) : IAsyncDisposable
    {
        public ModInstanceRepository Repo { get; } = repo;
        public ModPackInstaller Installer { get; } = installer;
        public ValueTask DisposeAsync() => db.DisposeAsync();
    }

    private sealed class DelegateFullInstaller(Func<string, ModInstallResult> install) : IFullModInstanceInstaller
    {
        public int Calls;
        public Task<ModInstallResult> InstallAsync(ModConfiguration modConfig, string targetInstallPath, string platform,
            IProgressReporter progress, IDiagnosticsOutput log, ModManagerUserCallbacks userCallbacks,
            Action<string>? onSpeedUpdate = null)
        {
            Calls++;
            return Task.FromResult(install(targetInstallPath));
        }
    }

    private sealed class ThrowingDllInstaller : IDllModInstanceInstaller
    {
        public Task<string?> InstallAsync(ModConfiguration dllMod, ModConfiguration targetMod, string platform) =>
            throw new IOException("There is not enough space on the disk.");
    }

    private async Task<Context> CreateAsync(IFullModInstanceInstaller full, IDllModInstanceInstaller? dll = null,
        bool withInstanceInstaller = true, params ModConfiguration[] catalog)
    {
        var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(x => x.GetCatalogVersionsAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogVersionsDto> { StatusCode = 200, Data = new CatalogVersionsDto { Versions = [] } });
        var modRepo = new ModRepository(db, api.Object);
        ConfigManager.SetRepository(modRepo);
        modRepo.SaveAllMods(catalog.Length > 0 ? catalog.ToList() : [ModInstanceInstallerTestsHelpers.CreateFullMod(), ModInstanceInstallerTestsHelpers.CreateDllMod()]);
        var repo = new ModInstanceRepository(db);
        var instanceInstaller = withInstanceInstaller ? new ModInstanceInstaller(repo, full, dll) : null;
        var configService = new ConfigService();
        var log = new RecordingDiagnosticsOutput();
        var versionService = new ModVersionService(log, api.Object);
        versionService.ClearCache(10);
        var installer = new ModPackInstaller(new ConfigurationBuilder().Build(), configService,
            new DllModificationService(configService, log), log, instanceInstaller, repo, versionService);
        return new Context(db, repo, installer);
    }

    private static ModPack Pack(params ModPackDllMod[] dlls) => new()
    {
        PackCode = "FAIL-1", ModName = "Failing pack",
        FullMod = new ModPackFullMod { Id = 10, Version = "5.5.0" },
        DllMods = dlls
    };

    [Fact]
    public async Task InstallPack_FullInstallerReportsDiskFull_FailsWithMessageAndNoInstanceRow()
    {
        await using var ctx = await CreateAsync(new DelegateFullInstaller(_ => ModInstallResult.Failed("mod_pack_disk_full")));

        var result = await ctx.Installer.InstallPackAsync(Pack(), "steam", ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_disk_full", result.ErrorMessage);
        Assert.Null(result.InstanceId);
        Assert.Empty(ctx.Repo.GetAllInstances());
    }

    [Fact]
    public async Task InstallPack_FullInstallerThrowsIoException_IsReportedNotThrown()
    {
        await using var ctx = await CreateAsync(new DelegateFullInstaller(_ => throw new IOException("There is not enough space on the disk.")));

        var result = await ctx.Installer.InstallPackAsync(Pack(), "steam", ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains("not enough space", result.ErrorMessage);
        Assert.Empty(ctx.Repo.GetAllInstances());
    }

    [Fact]
    public async Task InstallPack_DllInstallerFailsOnDiskFull_KeepsInstanceAndListsFailedDll()
    {
        await using var ctx = await CreateAsync(new FakeFullModInstaller(), new ThrowingDllInstaller());

        var result = await ctx.Installer.InstallPackAsync(
            Pack(new ModPackDllMod { DllModId = 20, DllModVersion = "2.0" }), "steam", ct: TestContext.Current.CancellationToken);

        // Zamierzone: wynik częściowy. Success=true (mod główny jest zainstalowany), a porażkę niesie FailedMods;
        // ModPackInstallResult.IsPartial i ostrzeżenie w MainWindowViewModel.ModInstances opierają się na tej parze.
        Assert.True(result.Success);
        Assert.True(result.IsPartial);
        Assert.Contains("AleLuduMod", result.FailedMods);
        Assert.Contains("Town of Us", result.InstalledMods);
        var instance = Assert.Single(ctx.Repo.GetAllInstances());
        Assert.Empty(ctx.Repo.GetDlls(instance.InstanceId));
    }

    [Fact]
    public async Task InstallPack_DllMissingFromCatalog_IsListedAsFailedAndInstanceStays()
    {
        await using var ctx = await CreateAsync(new FakeFullModInstaller(), new ModInstanceInstallerTestsHelpers.FakeDllInstaller());

        var result = await ctx.Installer.InstallPackAsync(
            Pack(new ModPackDllMod { DllModId = 999, DllModVersion = "1.0" }), "steam", ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Contains("DLL#999", result.FailedMods);
        Assert.Single(ctx.Repo.GetAllInstances());
    }

    [Fact]
    public async Task InstallPack_FullModNotInCatalog_FailsBeforeAnyInstallation()
    {
        var full = new DelegateFullInstaller(_ => ModInstallResult.Succeeded());
        await using var ctx = await CreateAsync(full);
        var pack = Pack();
        pack.FullMod = new ModPackFullMod { Id = 4242, Version = "1.0.0" };

        var result = await ctx.Installer.InstallPackAsync(pack, "steam", ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_full_mod_not_in_catalog", result.ErrorMessage);
        Assert.Equal(0, full.Calls);
        Assert.Empty(ctx.Repo.GetAllInstances());
    }

    [Fact]
    public async Task InstallPack_PackWithoutFullMod_FailsBeforeAnyInstallation()
    {
        var full = new DelegateFullInstaller(_ => ModInstallResult.Succeeded());
        await using var ctx = await CreateAsync(full);
        var pack = Pack();
        pack.FullMod = null;

        var result = await ctx.Installer.InstallPackAsync(pack, "steam", ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_missing_full_mod", result.ErrorMessage);
        Assert.Equal(0, full.Calls);
    }

    private async Task<string> AddInstanceAsync(ModInstanceRepository repo, string version, string among)
    {
        var path = Path.Combine(_temp.Path, "existing");
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "keep.txt"), "keep");
        repo.AddInstance(new ModInstance
        {
            InstanceId = "inst", DisplayName = "Existing", BaseModId = 10, BaseModName = "Town of Us",
            FullModVersion = version, AmongVersion = among, Platform = "steam", InstallPath = path,
            Origin = "shared_pack", SourcePackCode = "FAIL-1"
        });
        await Task.CompletedTask;
        return path;
    }

    [Fact]
    public async Task UpdateExisting_FullInstallerFails_ReportsErrorAndRestoresFilesAndVersion()
    {
        await using var ctx = await CreateAsync(new DelegateFullInstaller(target =>
        {
            File.WriteAllText(Path.Combine(target, "partial.bin"), "partial");
            return ModInstallResult.Failed("mod_pack_disk_full");
        }));
        var path = await AddInstanceAsync(ctx.Repo, "5.0.0", "2024.6");

        var result = await ctx.Installer.UpdateExistingInstanceAsync("inst", Pack(), "steam", ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_disk_full", result.ErrorMessage);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(path, "keep.txt")));
        Assert.False(File.Exists(Path.Combine(path, "partial.bin")));
        Assert.Equal("5.0.0", ctx.Repo.GetInstance("inst")!.FullModVersion);
        Assert.Empty(Directory.GetDirectories(_temp.Path, "existing.backup-*"));
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));
    }

    [Fact]
    public async Task UpdateExisting_UnknownInstance_ReportsNotFound()
    {
        await using var ctx = await CreateAsync(new FakeFullModInstaller());

        var result = await ctx.Installer.UpdateExistingInstanceAsync("ghost", Pack(), "steam", ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_instance_not_found", result.ErrorMessage);
    }

    [Fact]
    public async Task UpdateExisting_WithoutInstanceInstaller_ReportsUnavailableAndTouchesNothing()
    {
        await using var ctx = await CreateAsync(new FakeFullModInstaller(), withInstanceInstaller: false);
        var path = await AddInstanceAsync(ctx.Repo, "5.0.0", "2024.6");

        var result = await ctx.Installer.UpdateExistingInstanceAsync("inst", Pack(), "steam", ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_instance_installer_unavailable", result.ErrorMessage);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(path, "keep.txt")));
    }

    [Fact]
    public async Task UpdateExisting_UnfinishedJournalOfAnotherRun_BlocksUpdateAndKeepsFiles()
    {
        var full = new DelegateFullInstaller(_ => ModInstallResult.Succeeded());
        await using var ctx = await CreateAsync(full);
        var path = await AddInstanceAsync(ctx.Repo, "5.0.0", "2024.6");
        File.WriteAllText(ModInstanceInstaller.UpdateJournalPath(path), "{broken");

        var result = await ctx.Installer.UpdateExistingInstanceAsync("inst", Pack(), "steam", ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.StartsWith("mod_instance_update_recovery_required", result.ErrorMessage);
        Assert.Equal(0, full.Calls);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(path, "keep.txt")));
    }

    public void Dispose()
    {
        ModInstanceTouConfigService.SettingsPathOverride = _previousTouPath;
        PathSettings.SetCustomPath(_previousModsInstallPath);
        try { _temp.Dispose(); } catch { }
    }
}
