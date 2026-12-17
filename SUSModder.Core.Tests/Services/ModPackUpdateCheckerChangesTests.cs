using System.Reflection;
using System.Text.Json;
using Moq;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// SUS-72 transza 5: ModPackUpdateChecker, scenariusze SM-PCK-404, 405, 406 oraz brzegi porównań.
/// Atrapy repozytorium instancji i serwisu paczek, katalog ConfigManager podmieniany na atrapę.
/// </summary>
[Collection("Mod pack installation")]
public class ModPackUpdateCheckerChangesTests : IDisposable
{
    private readonly Mock<IModInstanceRepository> _instances = new();
    private readonly Mock<IModPackService> _packs = new();
    private readonly object? _previousRepository;
    private readonly List<ModConfiguration> _catalog = new();

    public ModPackUpdateCheckerChangesTests()
    {
        _previousRepository = RepositoryField.GetValue(null);
        var catalog = new Mock<IModRepository>();
        catalog.Setup(r => r.GetAllMods()).Returns(() => _catalog);
        ConfigManager.SetRepository(catalog.Object);
    }

    public void Dispose() => RepositoryField.SetValue(null, _previousRepository);

    private static FieldInfo RepositoryField =>
        typeof(ConfigManager).GetField("_modRepository", BindingFlags.NonPublic | BindingFlags.Static)!;

    private ModPackUpdateChecker Checker() =>
        new(_packs.Object, _instances.Object, new RecordingDiagnosticsOutput(), new ConfigService());

    private static ModInstance Instance(string? code = "pack", string version = "1.0.0", string id = "inst",
        string origin = ModInstanceOrigins.SharedPack) => new()
    {
        InstanceId = id, DisplayName = "Moja instancja", BaseModName = "Town of Us",
        FullModVersion = version, SourcePackCode = code, Origin = origin
    };

    private void Remote(ModPack? pack, string code = "pack") =>
        _packs.Setup(p => p.GetPackAsync(code, It.IsAny<CancellationToken>())).ReturnsAsync(pack);

    private void LocalDlls(params ModInstanceDll[] dlls) =>
        _instances.Setup(r => r.GetDlls("inst")).Returns(dlls.ToList());

    private Task<ModPackUpdateInfo> Check(ModInstance? instance = null) =>
        Checker().CheckInstanceAsync(instance ?? Instance(), TestContext.Current.CancellationToken);

    // ---- SM-PCK-404: zmiana moda głównego ----

    [Fact]
    public async Task FullModVersionChange_IsReported_SM_PCK_404()
    {
        Remote(new ModPack { FullMod = new ModPackFullMod { Id = 10, Version = "2.0.0" } });

        var result = await Check();

        Assert.True(result.CheckSucceeded);
        Assert.True(result.HasUpdate);
        var change = Assert.Single(result.Changes);
        Assert.Equal("fullMod", change.ChangeType);
        Assert.Equal("Town of Us", change.Name);
        Assert.Equal("1.0.0", change.OldValue);
        Assert.Equal("2.0.0", change.NewValue);
    }

    [Theory]
    [InlineData("1.0.0")]
    [InlineData("1.0.0 ")]
    public async Task SameFullModVersion_IsNotAChange(string remoteVersion)
    {
        // Wersja z odstępem to inny napis: pierwszy wiersz to równość, drugi opisuje stan obecny (brak przycinania).
        Remote(new ModPack { FullMod = new ModPackFullMod { Id = 10, Version = remoteVersion } });

        var result = await Check();

        Assert.Equal(remoteVersion != "1.0.0", result.HasUpdate);
    }

    [Fact]
    public async Task FullModVersionComparison_IgnoresCase()
    {
        Remote(new ModPack { FullMod = new ModPackFullMod { Id = 10, Version = "1.0.0-RC1" } });

        var result = await Check(Instance(version: "1.0.0-rc1"));

        Assert.False(result.HasUpdate);
    }

    [Fact]
    public async Task PackWithCustomFullMod_DoesNotReportFullModChange_SM_PCK_404()
    {
        Remote(new ModPack { FullMod = null, CustomFullMod = new ModPackCustomArtifact { Version = "9.9.9" } });

        var result = await Check();

        Assert.True(result.CheckSucceeded);
        Assert.False(result.HasUpdate);
        Assert.DoesNotContain(result.Changes, c => c.ChangeType == "fullMod");
    }

    [Fact]
    public async Task LatestManifest_AlwaysDiffersFromInstalledVersion_BUG()
    {
        // BUG?: manifest "latest" nigdy nie jest równy zainstalowanej wersji, więc checker zgłasza zmianę
        // moda głównego przy każdym sprawdzeniu (także tuż po aktualizacji). Aktualizacja z manifestu
        // (UpdateExistingInstance) też przeinstaluje mod za każdym razem. Nie wiadomo, czy backend wystawia
        // "latest" w manifestach zapisanych paczek, więc nie zmieniam kodu; test opisuje stan obecny.
        Remote(new ModPack { FullMod = new ModPackFullMod { Id = 10, Version = "latest" } });

        var result = await Check(Instance(version: "5.5.0"));

        Assert.True(result.HasUpdate);
        Assert.Equal("latest", Assert.Single(result.Changes).NewValue);
    }

    [Fact]
    public async Task PackWithoutFullModAndWithoutCustom_HasNoChanges()
    {
        Remote(new ModPack());

        var result = await Check();

        Assert.True(result.CheckSucceeded);
        Assert.False(result.HasUpdate);
        Assert.Empty(result.Changes);
    }

    // ---- SM-PCK-405: zewnętrzny DLL po sumie kontrolnej ----

    private static ModInstanceDll External(string path, string? sha) => new()
    {
        InstanceId = "inst", Source = "external", InstalledPath = path, Sha256 = sha, DllName = "Ext"
    };

    private static ModPackExternalDll RemoteExternal(string name, string sha) => new() { FileName = name, Sha256 = sha };

    [Fact]
    public async Task ExternalDllWithDifferentSha_IsReported_SM_PCK_405()
    {
        LocalDlls(External(Path.Combine("BepInEx", "plugins", "Ext.dll"), new string('a', 64)));
        Remote(new ModPack { ExternalDlls = [RemoteExternal("Ext.dll", new string('b', 64))] });

        var result = await Check(Instance(version: "1.0.0"));

        var change = Assert.Single(result.Changes);
        Assert.Equal("externalDll", change.ChangeType);
        Assert.Equal("Ext.dll", change.Name);
        Assert.Equal(new string('a', 64), change.OldValue);
        Assert.Equal(new string('b', 64), change.NewValue);
    }

    [Fact]
    public async Task ExternalDllWithSameShaDifferingOnlyByCase_IsNotAChange()
    {
        LocalDlls(External("BepInEx/plugins/Ext.dll", new string('a', 64)));
        Remote(new ModPack { ExternalDlls = [RemoteExternal("Ext.dll", new string('A', 64))] });

        Assert.False((await Check()).HasUpdate);
    }

    [Theory]
    [InlineData("BepInEx\\plugins\\ext.DLL")]
    [InlineData("BepInEx/plugins/ext.dll")]
    [InlineData("ext.dll")]
    public async Task ExternalDllIsMatchedByLastPathSegmentIgnoringCaseAndSeparators(string installedPath)
    {
        LocalDlls(External(installedPath, new string('a', 64)));
        Remote(new ModPack { ExternalDlls = [RemoteExternal("Ext.dll", new string('b', 64))] });

        Assert.Contains((await Check()).Changes, c => c.ChangeType == "externalDll");
    }

    [Fact]
    public async Task ExternalDllWithoutRemoteSha_IsNotCompared()
    {
        LocalDlls(External("BepInEx/plugins/Ext.dll", new string('a', 64)));
        Remote(new ModPack { ExternalDlls = [RemoteExternal("Ext.dll", string.Empty)] });

        Assert.False((await Check()).HasUpdate);
    }

    [Fact]
    public async Task ExternalDllMissingLocally_IsNotReportedAsChange_BUG()
    {
        // BUG?: zestaw, który dodał zewnętrzny DLL, którego instancja jeszcze nie ma, nie jest zgłaszany
        // (sprawdzenie dotyczy tylko DLL już zainstalowanych). Katalogowy DLL w tej sytuacji jest zgłaszany
        // (SM-PCK-403), więc asymetria wygląda na niezamierzoną, ale to decyzja produktowa (toast aktualizacji).
        LocalDlls();
        Remote(new ModPack { ExternalDlls = [RemoteExternal("Nowy.dll", new string('b', 64))] });

        Assert.False((await Check()).HasUpdate);
    }

    [Fact]
    public async Task LocalDllFromCatalogWithSameFileName_IsNotTreatedAsExternal()
    {
        var local = External("BepInEx/plugins/Ext.dll", new string('a', 64));
        local.Source = "catalog";
        LocalDlls(local);
        Remote(new ModPack { ExternalDlls = [RemoteExternal("Ext.dll", new string('b', 64))] });

        Assert.False((await Check()).HasUpdate);
    }

    [Fact]
    public async Task LocalExternalDllWithoutStoredSha_IsReportedWhenRemoteHasOne()
    {
        LocalDlls(External("BepInEx/plugins/Ext.dll", null));
        Remote(new ModPack { ExternalDlls = [RemoteExternal("Ext.dll", new string('b', 64))] });

        var change = Assert.Single((await Check()).Changes);
        Assert.Equal("externalDll", change.ChangeType);
    }

    // ---- SM-PCK-406 i błędy ----

    [Fact]
    public async Task PackUnknownToServer_FailsCheckWithoutChanges_SM_PCK_406()
    {
        Remote(null);

        var result = await Check();

        Assert.False(result.CheckSucceeded);
        Assert.Equal("ModPacks.Errors.UpdateCheckPackNotFound", result.ErrorMessage);
        Assert.False(result.HasUpdate);
        Assert.Empty(result.Changes);
    }

    [Fact]
    public async Task PackUnknownToServer_DoesNotTouchInstanceState_SM_PCK_406()
    {
        Remote(null);

        await Check();

        _instances.Verify(r => r.GetDlls(It.IsAny<string>()), Times.Never);
        _instances.Verify(r => r.GetConfigs(It.IsAny<string>()), Times.Never);
        _instances.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task InstanceWithoutPackCode_FailsWithoutCallingServer(string? code)
    {
        var result = await Check(Instance(code));

        Assert.False(result.CheckSucceeded);
        Assert.Equal("ModPacks.Errors.UpdateCheckNoCode", result.ErrorMessage);
        _packs.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ServiceException_BecomesFailedCheckWithMessage()
    {
        _packs.Setup(p => p.GetPackAsync("pack", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("brak sieci"));

        var result = await Check();

        Assert.False(result.CheckSucceeded);
        Assert.Equal("brak sieci", result.ErrorMessage);
        Assert.False(result.HasUpdate);
    }

    [Fact]
    public async Task Cancellation_IsSwallowedAsFailedCheck_BUG()
    {
        // BUG?: OperationCanceledException trafia do ogólnego catch i staje się "nieudanym sprawdzeniem"
        // zamiast zostać przekazana wywołującemu. Wynik jest bezpieczny (stan powiadomień się nie zmienia, SM-PCK-465),
        // więc zmiana nie jest pilna; test opisuje stan obecny.
        _packs.Setup(p => p.GetPackAsync("pack", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        var result = await Check();

        Assert.False(result.CheckSucceeded);
    }

    [Fact]
    public async Task Result_CarriesPackCodeInstanceIdAndName()
    {
        Remote(new ModPack());

        var result = await Check(Instance(id: "inst"));

        Assert.Equal("pack", result.PackCode);
        Assert.Equal("inst", result.InstanceId);
        Assert.Equal("Moja instancja", result.InstanceName);
    }

    [Fact]
    public async Task CheckAll_OneFailingInstance_DoesNotStopTheOthers()
    {
        _instances.Setup(r => r.GetPackInstances()).Returns(new List<ModInstance>
        {
            Instance("bad", id: "a"), Instance("good", id: "b"), Instance("missing", id: "c")
        });
        _packs.Setup(p => p.GetPackAsync("bad", It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("x"));
        _packs.Setup(p => p.GetPackAsync("good", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ModPack { FullMod = new ModPackFullMod { Version = "3.0.0" } });
        _packs.Setup(p => p.GetPackAsync("missing", It.IsAny<CancellationToken>())).ReturnsAsync((ModPack?)null);

        var results = await Checker().CheckAllInstancesAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["a", "b", "c"], results.Select(r => r.InstanceId));
        Assert.Equal([false, true, false], results.Select(r => r.HasUpdate));
        Assert.Equal([false, true, false], results.Select(r => r.CheckSucceeded));
    }

    [Fact]
    public async Task CheckAll_NoPackInstances_ReturnsEmptyWithoutCallingServer()
    {
        _instances.Setup(r => r.GetPackInstances()).Returns(new List<ModInstance>());

        var results = await Checker().CheckAllInstancesAsync(TestContext.Current.CancellationToken);

        Assert.Empty(results);
        _packs.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CheckAll_IgnoresInstancesWithEmptyPackCode()
    {
        _instances.Setup(r => r.GetPackInstances()).Returns(new List<ModInstance> { Instance("", id: "a") });

        Assert.Empty(await Checker().CheckAllInstancesAsync(TestContext.Current.CancellationToken));
    }

    // ---- DLL katalogowe i config ToU ----

    [Fact]
    public async Task PinnedCatalogDllWithDifferentVersion_IsReportedWithCatalogName()
    {
        _catalog.Add(new ModConfiguration { Id = 20, ModName = "Dodatek", ModType = "dll" });
        LocalDlls(new ModInstanceDll { InstanceId = "inst", DllModId = 20, DllVersion = "1.2" });
        Remote(new ModPack { DllMods = [new ModPackDllMod { DllModId = 20, DllModVersion = "2.0" }] });

        var change = Assert.Single((await Check()).Changes);

        Assert.Equal("dll", change.ChangeType);
        Assert.Equal("Dodatek", change.Name);
        Assert.Equal("1.2", change.OldValue);
        Assert.Equal("2.0", change.NewValue);
    }

    [Fact]
    public async Task CatalogDllUnknownToCatalog_UsesFallbackName()
    {
        LocalDlls();
        Remote(new ModPack { DllMods = [new ModPackDllMod { DllModId = 77, DllModVersion = "1.0" }] });

        Assert.Equal("DLL #77", Assert.Single((await Check()).Changes).Name);
    }

    [Fact]
    public async Task PinnedCatalogDllWithSameVersionIgnoringCase_IsNotAChange()
    {
        LocalDlls(new ModInstanceDll { InstanceId = "inst", DllModId = 20, DllVersion = "1.0-RC" });
        Remote(new ModPack { DllMods = [new ModPackDllMod { DllModId = 20, DllModVersion = "1.0-rc" }] });

        Assert.False((await Check()).HasUpdate);
    }

    [Fact]
    public async Task RemoteTouConfigNull_IsNotAChange()
    {
        Remote(new ModPack { TouConfig = JsonDocument.Parse("null").RootElement });

        Assert.False((await Check()).HasUpdate);
    }

    [Fact]
    public async Task TouSnapshotOfDifferentType_DoesNotCount_ConfigIsReported()
    {
        _instances.Setup(r => r.GetConfigs("inst")).Returns(new List<ModInstanceConfig>
        {
            new() { ConfigType = "inne", ConfigJson = "{\"a\":1}" }
        });
        Remote(new ModPack { TouConfig = JsonDocument.Parse("{\"a\":1}").RootElement });

        Assert.Contains((await Check()).Changes, c => c.ChangeType == "config");
    }

    [Fact]
    public async Task TouSnapshotWithInvalidJson_IsReportedAsChange()
    {
        _instances.Setup(r => r.GetConfigs("inst")).Returns(new List<ModInstanceConfig>
        {
            new() { ConfigType = ModInstanceTouConfigService.ConfigType, ConfigJson = "{ to nie json" }
        });
        Remote(new ModPack { TouConfig = JsonDocument.Parse("{\"a\":1}").RootElement });

        var result = await Check();

        Assert.True(result.CheckSucceeded);
        Assert.Contains(result.Changes, c => c.ChangeType == "config");
    }

    [Fact]
    public async Task SeveralChanges_AreAllListed()
    {
        _catalog.Add(new ModConfiguration { Id = 20, ModName = "Dodatek", ModType = "dll" });
        LocalDlls(External("BepInEx/plugins/Ext.dll", new string('a', 64)));
        _instances.Setup(r => r.GetConfigs("inst")).Returns(new List<ModInstanceConfig>());
        Remote(new ModPack
        {
            FullMod = new ModPackFullMod { Version = "2.0.0" },
            DllMods = [new ModPackDllMod { DllModId = 20, DllModVersion = "1.0" }],
            ExternalDlls = [RemoteExternal("Ext.dll", new string('b', 64))],
            TouConfig = JsonDocument.Parse("{\"a\":1}").RootElement
        });

        var result = await Check();

        Assert.Equal(["fullMod", "dll", "externalDll", "config"], result.Changes.Select(c => c.ChangeType));
    }
}
