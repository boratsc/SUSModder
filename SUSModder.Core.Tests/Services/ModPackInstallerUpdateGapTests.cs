using System.Reflection;
using System.Text.Json;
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
/// SUS-72 transza 5: ModPackInstaller.UpdateExistingInstanceAsync, scenariusze SM-PCK-411, 420, 421, 422
/// oraz ścieżki błędów (brak katalogu, zewnętrzny DLL nie "clean", anulowanie). Katalog, baza i instalatory
/// w katalogu tymczasowym, ścieżka globalnego configu ToU przekierowana do piaskownicy testu.
/// </summary>
[Collection("Mod pack installation")]
public class ModPackInstallerUpdateGapTests : IAsyncLifetime
{
    private readonly TempDirectory _temp = new("pack-update-gap");
    private readonly string _previousModsInstallPath = PathSettings.ModsInstallPath;
    private readonly string? _previousTouOverride = ModInstanceTouConfigService.SettingsPathOverride;
    private object? _previousRepository;
    private DatabaseService _db = null!;
    private ModInstanceRepository _instances = null!;
    private ModPackInstaller _installer = null!;
    private FakeFullModInstaller _full = null!;
    private ModInstanceInstallerTestsHelpers.FakeDllInstaller _dll = null!;
    private string _touPath = null!;

    private static FieldInfo RepositoryField =>
        typeof(ConfigManager).GetField("_modRepository", BindingFlags.NonPublic | BindingFlags.Static)!;

    public async ValueTask InitializeAsync()
    {
        PathSettings.SetCustomPath(_temp.Path);
        _touPath = Path.Combine(_temp.Path, "LocalLow", "Innersloth", "Among Us", ModInstanceTouConfigService.DefaultConfigName);
        ModInstanceTouConfigService.SettingsPathOverride = _touPath;
        _previousRepository = RepositoryField.GetValue(null);
        _db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        _instances = new ModInstanceRepository(_db);
        await BuildInstallerAsync(withInstanceInstaller: true, dll: new ModInstanceInstallerTestsHelpers.FakeDllInstaller());
    }

    private async Task BuildInstallerAsync(bool withInstanceInstaller, IDllModInstanceInstaller dll,
        IFullModInstanceInstaller? full = null)
    {
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(x => x.GetCatalogVersionsAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogVersionsDto> { StatusCode = 200, Data = new CatalogVersionsDto { Versions = [] } });
        var modRepo = new ModRepository(_db, api.Object);
        ConfigManager.SetRepository(modRepo);
        modRepo.SaveAllMods([ModInstanceInstallerTestsHelpers.CreateFullMod(), ModInstanceInstallerTestsHelpers.CreateDllMod()]);
        _full = new FakeFullModInstaller();
        _dll = dll as ModInstanceInstallerTestsHelpers.FakeDllInstaller ?? new ModInstanceInstallerTestsHelpers.FakeDllInstaller();
        var instanceInstaller = withInstanceInstaller ? new ModInstanceInstaller(_instances, full ?? _full, dll) : null;
        var configService = new ConfigService();
        var log = new RecordingDiagnosticsOutput();
        var versions = new ModVersionService(log, api.Object);
        versions.ClearCache(10);
        _installer = new ModPackInstaller(new ConfigurationBuilder().Build(), configService,
            new DllModificationService(configService, log), log, instanceInstaller, _instances, versions);
    }

    public async ValueTask DisposeAsync()
    {
        RepositoryField.SetValue(null, _previousRepository);
        ModInstanceTouConfigService.SettingsPathOverride = _previousTouOverride;
        PathSettings.SetCustomPath(_previousModsInstallPath);
        await _db.DisposeAsync();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    private string AddInstance(string id = "inst", string version = "5.5.0")
    {
        var path = Path.Combine(_temp.Path, id);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "keep.txt"), "keep");
        _instances.AddInstance(new ModInstance
        {
            InstanceId = id, DisplayName = "Instancja", BaseModId = 10, BaseModName = "Town of Us",
            FullModVersion = version, AmongVersion = "2024.6", Platform = "steam", InstallPath = path,
            Origin = "shared_pack", SourcePackCode = "PACK"
        });
        return path;
    }

    private static ModPack Pack(string fullVersion = "5.5.0") =>
        new() { PackCode = "PACK", FullMod = new ModPackFullMod { Id = 10, Version = fullVersion } };

    private Task<ModPackInstallResult> Update(ModPack pack, string id = "inst", CancellationToken ct = default,
        IProgress<(int, string)>? progress = null) =>
        _installer.UpdateExistingInstanceAsync(id, pack, "steam", progress, ct: ct);

    // ---- SM-PCK-411 ----

    [Fact]
    public async Task WithoutInstanceInstaller_RefusesWithErrorCode_SM_PCK_411()
    {
        await BuildInstallerAsync(withInstanceInstaller: false, dll: new ModInstanceInstallerTestsHelpers.FakeDllInstaller());
        AddInstance();

        var result = await Update(Pack());

        Assert.False(result.Success);
        Assert.Equal("mod_instance_installer_unavailable", result.ErrorMessage);
    }

    [Fact]
    public async Task UnknownInstance_RefusesWithErrorCode_SM_PCK_411()
    {
        var result = await Update(Pack(), "nie-ma");

        Assert.False(result.Success);
        Assert.Equal("mod_instance_not_found", result.ErrorMessage);
        Assert.Null(result.InstanceId);
    }

    [Fact]
    public async Task PackWithoutAnyFullMod_IsRefused()
    {
        AddInstance();

        var result = await Update(new ModPack { PackCode = "PACK" });

        Assert.False(result.Success);
        Assert.Equal("mod_pack_missing_full_mod", result.ErrorMessage);
    }

    [Fact]
    public async Task SameVersionButFullModMissingFromCatalog_IsRefused()
    {
        AddInstance();

        var result = await Update(new ModPack { PackCode = "PACK", FullMod = new ModPackFullMod { Id = 999, Version = "5.5.0" } });

        Assert.False(result.Success);
        Assert.Equal("mod_pack_full_mod_not_in_catalog", result.ErrorMessage);
    }

    [Fact]
    public async Task SuccessfulUpdate_ReportsInstanceIdAndFinalProgress()
    {
        AddInstance();
        var reports = new List<(int Percent, string Message)>();

        var result = await Update(Pack(), progress: new SyncProgress(reports));

        Assert.True(result.Success);
        Assert.Equal("inst", result.InstanceId);
        Assert.Equal((100, "done"), reports.Last());
    }

    private sealed class SyncProgress(List<(int Percent, string Message)> sink) : IProgress<(int percent, string message)>
    {
        public void Report((int percent, string message) value) => sink.Add((value.percent, value.message));
    }

    // ---- SM-PCK-420: zewnętrzny DLL ----

    private ModPackExternalDll External(string sha, string vt = "clean") => new()
    {
        Id = 1, FileName = "Ext.dll", Sha256 = sha, VtStatus = vt, DllInstallPath = "plugins"
    };

    [Fact]
    public async Task ExternalDllWithMatchingSha_IsNotInstalledAgain_SM_PCK_420()
    {
        AddInstance();
        var sha = new string('c', 64);
        _instances.AddDll(new ModInstanceDll
        {
            InstanceId = "inst", Source = "external", DllName = "Ext", Sha256 = sha.ToUpperInvariant(),
            InstalledPath = Path.Combine("BepInEx", "plugins", "Ext.dll")
        });
        var pack = Pack();
        pack.ExternalDlls = [External(sha)];

        var result = await Update(pack);

        Assert.True(result.Success);
        Assert.DoesNotContain("Ext.dll", result.InstalledMods);
        Assert.Empty(result.FailedMods);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("suspicious")]
    [InlineData("")]
    public async Task ExternalDllNotMarkedClean_IsReportedAsFailedWithoutInstall(string vtStatus)
    {
        AddInstance();
        var pack = Pack();
        pack.ExternalDlls = [External(new string('c', 64), vtStatus)];

        var result = await Update(pack);

        Assert.False(result.Success);
        Assert.Equal(["Ext.dll"], result.FailedMods);
        Assert.Empty(result.InstalledMods);
    }

    // ---- SM-PCK-421: katalogowe DLL ----

    private void AddDllRow(string version) => _instances.AddDll(new ModInstanceDll
    {
        InstanceId = "inst", DllModId = 20, DllName = "AleLuduMod", DllVersion = version,
        InstalledPath = Path.Combine("BepInEx", "plugins", "AleLuduMod.dll")
    });

    [Fact]
    public async Task PinnedDllWithSameVersionAsLocal_IsSkipped_SM_PCK_421()
    {
        AddInstance();
        AddDllRow("2.0");
        var pack = Pack();
        pack.DllMods = [new ModPackDllMod { DllModId = 20, DllModVersion = "2.0" }];

        var result = await Update(pack);

        Assert.True(result.Success);
        Assert.Equal(0, _dll.InstallCallCount);
        Assert.DoesNotContain("AleLuduMod", result.InstalledMods);
    }

    [Fact]
    public async Task PinnedDllVersionComparisonIgnoresCase_SM_PCK_421()
    {
        AddInstance();
        AddDllRow("2.0-RC");
        var pack = Pack();
        pack.DllMods = [new ModPackDllMod { DllModId = 20, DllModVersion = "2.0-rc" }];

        await Update(pack);

        Assert.Equal(0, _dll.InstallCallCount);
    }

    [Fact]
    public async Task PinnedDllWithDifferentVersion_IsInstalledInThatVersion()
    {
        AddInstance();
        AddDllRow("1.0");
        var pack = Pack();
        pack.DllMods = [new ModPackDllMod { DllModId = 20, DllModVersion = "2.0" }];

        var result = await Update(pack);

        Assert.Contains("AleLuduMod", result.InstalledMods);
        Assert.Equal(1, _dll.InstallCallCount);
    }

    [Fact]
    public async Task PinnedDllNotYetInstalled_IsInstalled()
    {
        AddInstance();
        var pack = Pack();
        pack.DllMods = [new ModPackDllMod { DllModId = 20, DllModVersion = "2.0" }];

        var result = await Update(pack);

        Assert.True(result.Success);
        Assert.Equal(["AleLuduMod"], result.InstalledMods.Where(m => m == "AleLuduMod"));
    }

    [Fact]
    public async Task DllMissingFromCatalog_IsReportedAsFailedByIdAndOthersAreInstalled()
    {
        AddInstance();
        var pack = Pack();
        pack.DllMods =
        [
            new ModPackDllMod { DllModId = 999, DllModVersion = "1.0" },
            new ModPackDllMod { DllModId = 20, DllModVersion = "2.0" }
        ];

        var result = await Update(pack);

        Assert.Equal(["DLL#999"], result.FailedMods);
        Assert.Contains("AleLuduMod", result.InstalledMods);
        Assert.True(result.Success);
        Assert.True(result.IsPartial);
    }

    private sealed class ThrowingDll : IDllModInstanceInstaller
    {
        public Task<string?> InstallAsync(ModConfiguration dllMod, ModConfiguration targetMod, string platform) =>
            throw new IOException("blokada pliku");
    }

    [Fact]
    public async Task DllInstallThrows_IsReportedAsFailedNotAsExceptionOfTheWholeUpdate()
    {
        await BuildInstallerAsync(true, new ThrowingDll());
        AddInstance();
        var pack = Pack();
        pack.DllMods = [new ModPackDllMod { DllModId = 20, DllModVersion = "2.0" }];

        var result = await Update(pack);

        Assert.Equal(["AleLuduMod"], result.FailedMods);
        Assert.False(result.Success);
        Assert.Null(result.ErrorMessage);
    }

    // ---- SM-PCK-422: config ToU ----

    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public async Task ChangedTouConfig_ReplacesInstanceSnapshot_SM_PCK_422()
    {
        AddInstance();
        ModInstanceTouConfigService.SaveSnapshot(_instances, "inst", "{\"stary\":true}");
        var pack = Pack();
        pack.TouConfig = Json("{\"nowy\":true}");

        var result = await Update(pack);

        Assert.Contains("ToU config", result.InstalledMods);
        var snapshot = Assert.Single(_instances.GetConfigs("inst"), c => c.ConfigType == ModInstanceTouConfigService.ConfigType);
        Assert.Equal("{\"nowy\":true}", snapshot.ConfigJson);
    }

    [Fact]
    public async Task UpdateWithTouConfig_WritesGlobalSettingsFile_BUG()
    {
        // BUG?: SM-PCK-422 mówi, że sama aktualizacja nie zmienia globalnego pliku ustawień ToU, a kod
        // (ApplyJsonToGlobalFile) go nadpisuje configiem z paczki także wtedy, gdy instancja nie jest teraz uruchamiana.
        // Intencja jest niejednoznaczna (config instancji ma trafiać do gry przy starcie), więc kodu nie ruszam.
        // Plik leży w piaskownicy testu (SettingsPathOverride), nigdy w profilu użytkownika.
        AddInstance();
        var pack = Pack();
        pack.TouConfig = Json("{\"nowy\":true}");

        await Update(pack);

        Assert.StartsWith(Path.GetFullPath(_temp.Path), Path.GetFullPath(_touPath));
        Assert.True(File.Exists(_touPath));
        Assert.Equal("{\"nowy\":true}", File.ReadAllText(_touPath));
    }

    [Fact]
    public async Task PackWithoutTouConfig_LeavesSnapshotAndGlobalFileAlone()
    {
        AddInstance();
        ModInstanceTouConfigService.SaveSnapshot(_instances, "inst", "{\"stary\":true}");

        var result = await Update(Pack());

        Assert.DoesNotContain("ToU config", result.InstalledMods);
        Assert.Equal("{\"stary\":true}", Assert.Single(_instances.GetConfigs("inst")).ConfigJson);
        Assert.False(File.Exists(_touPath));
    }

    // ---- anulowanie i błąd instalacji moda głównego ----

    [Fact]
    public async Task CancelledBeforeDllStep_ReturnsCancelledErrorCode()
    {
        AddInstance();
        var pack = Pack();
        pack.DllMods = [new ModPackDllMod { DllModId = 20, DllModVersion = "2.0" }];
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await Update(pack, ct: cts.Token);

        Assert.False(result.Success);
        Assert.Equal(ModPackInstaller.CancelledErrorCode, result.ErrorMessage);
        Assert.Equal(0, _dll.InstallCallCount);
    }

    private sealed class FailingFull : IFullModInstanceInstaller
    {
        public Task<ModInstallResult> InstallAsync(ModConfiguration modConfig, string targetInstallPath, string platform,
            IProgressReporter progress, IDiagnosticsOutput log, ModManagerUserCallbacks userCallbacks,
            Action<string>? onSpeedUpdate = null) => Task.FromResult(ModInstallResult.Failed("brak miejsca"));
    }

    [Fact]
    public async Task FullModInstallFailure_BecomesFailedResultAndKeepsInstanceFiles()
    {
        await BuildInstallerAsync(true, new ModInstanceInstallerTestsHelpers.FakeDllInstaller(), new FailingFull());
        var path = AddInstance(version: "old");

        var result = await Update(Pack("latest"));

        Assert.False(result.Success);
        Assert.Equal("brak miejsca", result.ErrorMessage);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(path, "keep.txt")));
        Assert.Equal("old", _instances.GetInstance("inst")!.FullModVersion);
    }
}
