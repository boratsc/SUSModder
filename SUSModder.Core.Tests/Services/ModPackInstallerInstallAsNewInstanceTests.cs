using System.Text.Json;
using System.Net;
using System.Net.Sockets;
using System.Text;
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
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Services;

[Collection("Mod pack installation")]
public class ModPackInstallerInstallAsNewInstanceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _previousModsInstallPath;
    private readonly string? _previousTouSettingsPathOverride;

    public ModPackInstallerInstallAsNewInstanceTests()
    {
        _previousModsInstallPath = PathSettings.ModsInstallPath;
        _tempDir = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        PathSettings.SetCustomPath(_tempDir);

        // Instalacja zapisuje globalny config ToU: ścieżka jest wstrzykiwana na unikalny sandbox tej klasy, więc test
        // nigdy nie dotyka realnego `AppData\LocalLow`. Poprzednia wartość wraca dokładnie w Dispose.
        _previousTouSettingsPathOverride = ModInstanceTouConfigService.SettingsPathOverride;
        var touPath = Path.Combine(
            _tempDir, "LocalLow", "Innersloth", "Among Us", ModInstanceTouConfigService.DefaultConfigName);
        AssertSandboxed(touPath);
        ModInstanceTouConfigService.SettingsPathOverride = touPath;
    }

    [Fact]
    public async Task InstallPack_AsNewInstance_CreatesInstanceDllRowsAndTouSnapshot()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var testConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Configuration:ApiV2BaseUrl"] = "https://susmodder.app/api/v2"
            })
            .Build();
        var apiClient = new SUSModderApiClient(testConfig, new TestDiagnosticsOutput());
        var modRepo = new ModRepository(db, apiClient);
        ConfigManager.SetRepository(modRepo);
        modRepo.SaveAllMods(new List<ModConfiguration>
        {
            ModInstanceInstallerTestsHelpers.CreateFullMod(),
            ModInstanceInstallerTestsHelpers.CreateDllMod()
        });

        var instanceRepo = new ModInstanceRepository(db);
        var fakeFull = new ModInstanceInstallerTestsHelpers.FakeFullModInstaller();
        var fakeDll = new ModInstanceInstallerTestsHelpers.FakeDllInstaller();
        var instanceInstaller = new ModInstanceInstaller(instanceRepo, fakeFull, fakeDll);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Configuration:ApiV2BaseUrl"] = "https://susmodder.app/api/v2",
                ["Configuration:BaseUrl"] = "https://susmodder.app/",
                ["Configuration:ModPacksEndpoint"] = "/api/mod-packs"
            })
            .Build();

        var configService = new ConfigService();
        var log = new TestDiagnosticsOutput();
        var dllService = new DllModificationService(configService, log);
        var installer = new ModPackInstaller(
            configuration,
            configService,
            dllService,
            log,
            instanceInstaller,
            instanceRepo);

        var pack = new ModPack
        {
            PackCode = "TEST-CODE-1234",
            ModName = "ToU - pack test",
            FullMod = new ModPackFullMod { Id = 10, Version = "5.5.0" },
            DllMods = new[]
            {
                new ModPackDllMod { DllModId = 20, DllModVersion = "2.0" }
            },
            TouConfig = JsonDocument.Parse("{\"roles\":1}").RootElement
        };

        var result = await installer.InstallPackAsync(pack, "steam", displayName: "ToU - shared", ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.False(string.IsNullOrEmpty(result.InstanceId));

        var stored = instanceRepo.GetInstance(result.InstanceId!);
        Assert.NotNull(stored);
        Assert.Equal("ToU - shared", stored.DisplayName);
        Assert.Equal("shared_pack", stored.Origin);
        Assert.Equal("TEST-CODE-1234", stored.SourcePackCode);
        Assert.Contains("Town of Us", result.InstalledMods);
        Assert.Contains("AleLuduMod", result.InstalledMods);
        Assert.Contains("ToU config", result.InstalledMods);
        Assert.Single(instanceRepo.GetDlls(result.InstanceId!));
        Assert.Contains(
            instanceRepo.GetConfigs(result.InstanceId!),
            c => string.Equals(c.ConfigType, "tou", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(fakeFull.LastTargetPath);
        Assert.Equal(stored.InstallPath, fakeFull.LastTargetPath);
    }

    [Fact]
    public async Task InstallPack_SamePack_AsSteamAndEpic_CreatesTwoInstancesWithDifferentPlatforms()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var testConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Configuration:ApiV2BaseUrl"] = "https://susmodder.app/api/v2"
            })
            .Build();
        var apiClient = new SUSModderApiClient(testConfig, new TestDiagnosticsOutput());
        var modRepo = new ModRepository(db, apiClient);
        ConfigManager.SetRepository(modRepo);
        modRepo.SaveAllMods(new List<ModConfiguration>
        {
            ModInstanceInstallerTestsHelpers.CreateFullMod(),
            ModInstanceInstallerTestsHelpers.CreateDllMod()
        });

        var instanceRepo = new ModInstanceRepository(db);
        var fakeFull = new ModInstanceInstallerTestsHelpers.FakeFullModInstaller();
        var fakeDll = new ModInstanceInstallerTestsHelpers.FakeDllInstaller();
        var instanceInstaller = new ModInstanceInstaller(instanceRepo, fakeFull, fakeDll);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Configuration:ApiV2BaseUrl"] = "https://susmodder.app/api/v2",
                ["Configuration:BaseUrl"] = "https://susmodder.app/",
                ["Configuration:ModPacksEndpoint"] = "/api/mod-packs"
            })
            .Build();

        var configService = new ConfigService();
        var log = new TestDiagnosticsOutput();
        var dllService = new DllModificationService(configService, log);
        var installer = new ModPackInstaller(
            configuration,
            configService,
            dllService,
            log,
            instanceInstaller,
            instanceRepo);

        var pack = new ModPack
        {
            PackCode = "TEST-SHARED-01",
            ModName = "ToU - cross platform",
            FullMod = new ModPackFullMod { Id = 10, Version = "5.5.0" },
            DllMods = new[]
            {
                new ModPackDllMod { DllModId = 20, DllModVersion = "2.0" }
            }
        };

        var steamResult = await installer.InstallPackAsync(pack, "steam", displayName: "ToU - steam", ct: TestContext.Current.CancellationToken);
        var epicResult = await installer.InstallPackAsync(pack, "epic", displayName: "ToU - epic", ct: TestContext.Current.CancellationToken);

        Assert.True(steamResult.Success);
        Assert.True(epicResult.Success);
        Assert.False(string.IsNullOrEmpty(steamResult.InstanceId));
        Assert.False(string.IsNullOrEmpty(epicResult.InstanceId));
        Assert.NotEqual(steamResult.InstanceId, epicResult.InstanceId);

        var steamInstance = instanceRepo.GetInstance(steamResult.InstanceId!);
        var epicInstance = instanceRepo.GetInstance(epicResult.InstanceId!);

        Assert.NotNull(steamInstance);
        Assert.NotNull(epicInstance);
        Assert.Equal("steam", steamInstance.Platform);
        Assert.Equal("epic", epicInstance.Platform);
        Assert.Equal("shared_pack", steamInstance.Origin);
        Assert.Equal("shared_pack", epicInstance.Origin);
        Assert.Equal("TEST-SHARED-01", steamInstance.SourcePackCode);
        Assert.Equal("TEST-SHARED-01", epicInstance.SourcePackCode);
        Assert.Equal("5.5.0", steamInstance.FullModVersion);
        Assert.Equal("5.5.0", epicInstance.FullModVersion);
        Assert.NotEqual(steamInstance.InstallPath, epicInstance.InstallPath);
    }

    [Fact]
    public async Task InstallPack_AsNewInstance_Epic_PassesEpicPlatformToInstallerAndStoresPlatform()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var testConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Configuration:ApiV2BaseUrl"] = "https://susmodder.app/api/v2"
            })
            .Build();
        var apiClient = new SUSModderApiClient(testConfig, new TestDiagnosticsOutput());
        var modRepo = new ModRepository(db, apiClient);
        ConfigManager.SetRepository(modRepo);
        modRepo.SaveAllMods(new List<ModConfiguration>
        {
            ModInstanceInstallerTestsHelpers.CreateFullMod(),
            ModInstanceInstallerTestsHelpers.CreateDllMod()
        });

        var instanceRepo = new ModInstanceRepository(db);
        var fakeFull = new ModInstanceInstallerTestsHelpers.FakeFullModInstaller();
        var fakeDll = new ModInstanceInstallerTestsHelpers.FakeDllInstaller();
        var instanceInstaller = new ModInstanceInstaller(instanceRepo, fakeFull, fakeDll);

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Configuration:ApiV2BaseUrl"] = "https://susmodder.app/api/v2",
                ["Configuration:BaseUrl"] = "https://susmodder.app/",
                ["Configuration:ModPacksEndpoint"] = "/api/mod-packs"
            })
            .Build();

        var configService = new ConfigService();
        var log = new TestDiagnosticsOutput();
        var dllService = new DllModificationService(configService, log);
        var installer = new ModPackInstaller(
            configuration,
            configService,
            dllService,
            log,
            instanceInstaller,
            instanceRepo);

        var pack = new ModPack
        {
            PackCode = "TEST-EPIC-1234",
            ModName = "ToU - epic pack",
            FullMod = new ModPackFullMod { Id = 10, Version = "5.5.0" },
            DllMods = new[]
            {
                new ModPackDllMod { DllModId = 20, DllModVersion = "2.0" }
            }
        };

        var result = await installer.InstallPackAsync(pack, "epic", displayName: "ToU - epic shared", ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.False(string.IsNullOrEmpty(result.InstanceId));

        var stored = instanceRepo.GetInstance(result.InstanceId!);
        Assert.NotNull(stored);
        Assert.Equal("epic", stored.Platform);
        Assert.Equal("shared_pack", stored.Origin);
        Assert.Equal("TEST-EPIC-1234", stored.SourcePackCode);
        Assert.Equal("epic", fakeFull.LastPlatform);
    }

    [Fact]
    public async Task InstallPack_AsNewInstance_InstallsCleanCustomDllArtifactWithSha256Verification()
    {
        await using var db = await CreateInitializedDatabaseAsync();
        var testConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Configuration:ApiV2BaseUrl"] = "https://susmodder.app/api/v2"
            })
            .Build();
        var apiClient = new SUSModderApiClient(testConfig, new TestDiagnosticsOutput());
        var modRepo = new ModRepository(db, apiClient);
        ConfigManager.SetRepository(modRepo);
        modRepo.SaveAllMods(new List<ModConfiguration>
        {
            ModInstanceInstallerTestsHelpers.CreateFullMod()
        });

        var bytes = Encoding.UTF8.GetBytes("clean custom dll bytes");
        using var server = new SingleResponseHttpServer(bytes);
        // Produkcyjna ścieżka artefaktu woła transport DLL; test podstawia go instancji (bez przekierowania sieci).
        using var artifactHttp = new HttpClient();
        var instanceRepo = new ModInstanceRepository(db);
        var fakeFull = new ModInstanceInstallerTestsHelpers.FakeFullModInstaller();
        var instanceInstaller = new ModInstanceInstaller(
            instanceRepo,
            fakeFull,
            new ModInstanceInstallerTestsHelpers.FakeDllInstaller());
        var configuration = new ConfigurationBuilder().Build();
        var configService = new ConfigService();
        var log = new TestDiagnosticsOutput();
        var installer = new ModPackInstaller(
            configuration,
            configService,
            new DllModificationService(configService, log, artifactHttp),
            log,
            instanceInstaller,
            instanceRepo);
        var pack = new ModPack
        {
            PackCode = "TEST-CODE-1234",
            ModName = "Custom DLL pack",
            FullMod = new ModPackFullMod { Id = 10, Version = "5.5.0" },
            Status = "ready",
            Installable = true,
            CustomArtifacts = new[]
            {
                new ModPackCustomArtifact
                {
                    ArtifactId = "artifact-1",
                    SourceKind = "uploaded_dll",
                    ModType = "dll",
                    FileName = "custom.dll",
                    Sha256 = Sha256Verifier.ComputeHex(bytes),
                    FileSize = bytes.Length,
                    Status = "clean",
                    DownloadUrl = server.Url,
                    DllInstallPath = Path.Combine("BepInEx", "plugins", "Custom")
                }
            }
        };

        var result = await installer.InstallPackAsync(pack, "steam", displayName: "custom artifact", ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Contains("custom.dll", result.InstalledMods);
        Assert.NotNull(fakeFull.LastTargetPath);
        var installedPath = Path.Combine(fakeFull.LastTargetPath!, "BepInEx", "plugins", "Custom", "custom.dll");
        Assert.True(File.Exists(installedPath));
        Assert.Equal(bytes, File.ReadAllBytes(installedPath));
    }

    [Fact]
    public async Task InstallPack_AsNewInstance_PinnedVersion_UsesMatchingReleaseAmongVersion()
    {
        var catalogMod = new ModConfiguration
        {
            Id = 13,
            ModName = "Town of Us Mira",
            ModType = "full",
            ModVersion = "1.7.9-beta2",
            AmongVersion = "2026-9-29",
            AvailableReleases =
            [
                new ModRelease { Version = "1.7.3", AmongVersion = "2026-8-18" }
            ]
        };
        var context = await CreateVersionResolutionInstallerAsync(catalogMod);
        await using var db = context.Database;
        var pack = new ModPack
        {
            PackCode = "TEST-MIRA-001",
            FullMod = new ModPackFullMod { Id = 13, Version = "1.7.3" }
        };

        var result = await context.Installer.InstallPackAsync(
            pack, "steam", ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.NotNull(context.FullInstaller.LastModConfig);
        Assert.Equal("1.7.3", context.FullInstaller.LastModConfig!.ModVersion);
        Assert.Equal("2026-8-18", context.FullInstaller.LastModConfig.AmongVersion);
        var stored = context.Instances.GetInstance(result.InstanceId!);
        Assert.NotNull(stored);
        Assert.Equal("1.7.3", stored.FullModVersion);
        Assert.Equal("2026-8-18", stored.AmongVersion);
        var map = await InstallationMapManager.LoadInstallationMapAsync(stored.InstallPath);
        Assert.Equal("2026-8-18", map?.FullMod?.AmongVersion);
        context.Api.Verify(x => x.GetCatalogVersionsAsync(
            It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task InstallPack_Legacy_UnresolvedAmongVersion_StopsBeforeUsingExistingInstallation()
    {
        var installPath = Path.Combine(_tempDir, "legacy-mira");
        Directory.CreateDirectory(installPath);
        var sentinelPath = Path.Combine(installPath, "keep.txt");
        await File.WriteAllTextAsync(sentinelPath, "keep", TestContext.Current.CancellationToken);
        var catalogMod = new ModConfiguration
        {
            Id = 13,
            ModName = "Town of Us Mira",
            ModType = "full",
            ModVersion = "1.7.9-beta2",
            AmongVersion = "2026-9-29",
            InstallPath = installPath
        };
        var context = await CreateVersionResolutionInstallerAsync(catalogMod, installAsNewInstance: false);
        await using var db = context.Database;
        var pack = new ModPack
        {
            PackCode = "TEST-MIRA-LEGACY",
            FullMod = new ModPackFullMod { Id = 13, Version = "1.7.3" }
        };

        var result = await context.Installer.InstallPackAsync(
            pack, "steam", ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_full_mod_among_version_unresolved", result.ErrorMessage);
        Assert.Null(result.InstanceId);
        Assert.Empty(result.SkippedMods);
        Assert.True(File.Exists(sentinelPath));
        context.Api.Verify(x => x.GetCatalogVersionsAsync(
            13, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task UpdateExistingInstance_PinnedVersionMissingFromReleases_UsesHistory()
    {
        var catalogMod = new ModConfiguration
        {
            Id = 13,
            ModName = "Town of Us Mira",
            ModType = "full",
            ModVersion = "1.7.9-beta2",
            AmongVersion = "2026-9-29"
        };
        var context = await CreateVersionResolutionInstallerAsync(catalogMod);
        await using var db = context.Database;
        context.Api.Setup(x => x.GetCatalogVersionsAsync(
                13, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogVersionsDto>
            {
                StatusCode = 200,
                Data = new CatalogVersionsDto
                {
                    Versions =
                    [
                        new CatalogVersionEntryDto { Version = "1.5.1", AmongVersion = "2025.11.18" }
                    ]
                }
            });
        var installPath = Path.Combine(_tempDir, "existing-mira");
        var instance = await AddExistingInstanceAsync(
            context.Instances, installPath, "1.5.0", "2026-9-29");
        var pack = new ModPack
        {
            PackCode = "TEST-MIRA-002",
            FullMod = new ModPackFullMod { Id = 13, Version = "1.5.1" }
        };

        var result = await context.Installer.UpdateExistingInstanceAsync(
            instance.InstanceId, pack, "steam", ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.NotNull(context.FullInstaller.LastModConfig);
        Assert.Equal("1.5.1", context.FullInstaller.LastModConfig!.ModVersion);
        Assert.Equal("2025-11-18", context.FullInstaller.LastModConfig.AmongVersion);
        var stored = context.Instances.GetInstance(instance.InstanceId);
        Assert.NotNull(stored);
        Assert.Equal("1.5.1", stored.FullModVersion);
        Assert.Equal("2025-11-18", stored.AmongVersion);
        context.Api.Verify(x => x.GetCatalogVersionsAsync(
            13, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("latest")]
    [InlineData("LATEST")]
    [InlineData("")]
    [InlineData(" ")]
    public async Task InstallPack_AsNewInstance_LatestOrLegacyVersion_UsesCatalogPair(string version)
    {
        var catalogMod = new ModConfiguration
        {
            Id = 13,
            ModName = "Town of Us Mira",
            ModType = "full",
            ModVersion = "1.7.9-beta2",
            AmongVersion = "2026-9-29"
        };
        var context = await CreateVersionResolutionInstallerAsync(catalogMod);
        await using var db = context.Database;
        var pack = new ModPack
        {
            PackCode = "TEST-MIRA-LATEST",
            FullMod = new ModPackFullMod { Id = 13, Version = version }
        };

        var result = await context.Installer.InstallPackAsync(
            pack, "steam", ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.NotNull(context.FullInstaller.LastModConfig);
        Assert.Equal("1.7.9-beta2", context.FullInstaller.LastModConfig!.ModVersion);
        Assert.Equal("2026-9-29", context.FullInstaller.LastModConfig.AmongVersion);
        context.Api.Verify(x => x.GetCatalogVersionsAsync(
            It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task InstallPack_AsNewInstance_PinnedCurrentVersionWithoutReleases_UsesCatalogAmongVersion()
    {
        var catalogMod = new ModConfiguration
        {
            Id = 13,
            ModName = "Town of Us Mira",
            ModType = "full",
            ModVersion = "1.7.9-beta2",
            AmongVersion = "2026.9.29"
        };
        var context = await CreateVersionResolutionInstallerAsync(catalogMod);
        await using var db = context.Database;
        var pack = new ModPack
        {
            PackCode = "TEST-MIRA-CURRENT",
            FullMod = new ModPackFullMod { Id = 13, Version = "1.7.9-beta2" }
        };

        var result = await context.Installer.InstallPackAsync(
            pack, "steam", ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.NotNull(context.FullInstaller.LastModConfig);
        Assert.Equal("1.7.9-beta2", context.FullInstaller.LastModConfig!.ModVersion);
        Assert.Equal("2026-9-29", context.FullInstaller.LastModConfig.AmongVersion);
        var stored = context.Instances.GetInstance(result.InstanceId!);
        Assert.NotNull(stored);
        Assert.Equal("2026-9-29", stored.AmongVersion);
        context.Api.Verify(x => x.GetCatalogVersionsAsync(
            It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task InstallPack_AsNewInstance_MissingAmongVersion_StopsBeforeInstallation()
    {
        var catalogMod = new ModConfiguration
        {
            Id = 13,
            ModName = "Town of Us Mira",
            ModType = "full",
            ModVersion = "1.7.9-beta2",
            AmongVersion = "2026-9-29"
        };
        var context = await CreateVersionResolutionInstallerAsync(catalogMod);
        await using var db = context.Database;
        var pack = new ModPack
        {
            PackCode = "TEST-MIRA-MISSING",
            FullMod = new ModPackFullMod { Id = 13, Version = "1.7.3" }
        };

        var result = await context.Installer.InstallPackAsync(
            pack, "steam", ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_full_mod_among_version_unresolved", result.ErrorMessage);
        Assert.Equal(0, context.FullInstaller.InstallCallCount);
        Assert.Empty(context.Instances.GetAllInstances());

    }

    [Fact]
    public async Task InstallPack_AsNewInstance_AmbiguousAmongVersion_StopsBeforeInstallation()
    {
        var catalogMod = new ModConfiguration
        {
            Id = 13,
            ModName = "Town of Us Mira",
            ModType = "full",
            ModVersion = "1.7.9-beta2",
            AmongVersion = "2026-9-29",
            AvailableReleases =
            [
                new ModRelease { Version = "1.7.3", AmongVersion = "2026-8-18" },
                new ModRelease { Version = "1.7.3", AmongVersion = "2026-6-5", IsBeta = true }
            ]
        };
        var context = await CreateVersionResolutionInstallerAsync(catalogMod);
        await using var db = context.Database;
        context.Api.Setup(x => x.GetCatalogVersionsAsync(
                13, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogVersionsDto>
            {
                StatusCode = 200,
                Data = new CatalogVersionsDto
                {
                    Versions =
                    [
                        new CatalogVersionEntryDto { Version = "1.7.3", AmongVersion = "2026-8-18" }
                    ]
                }
            });
        var pack = new ModPack
        {
            PackCode = "TEST-MIRA-AMBIGUOUS",
            FullMod = new ModPackFullMod { Id = 13, Version = "1.7.3" }
        };

        var result = await context.Installer.InstallPackAsync(
            pack, "steam", ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_full_mod_among_version_unresolved", result.ErrorMessage);
        Assert.Equal(0, context.FullInstaller.InstallCallCount);
        Assert.Empty(context.Instances.GetAllInstances());
        context.Api.Verify(x => x.GetCatalogVersionsAsync(
            It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task InstallPack_AsNewInstance_CustomFull_DoesNotResolveCatalogHistory()
    {
        var catalogMod = new ModConfiguration
        {
            Id = 13,
            ModName = "Town of Us Mira",
            ModType = "full",
            ModVersion = "1.7.9-beta2",
            AmongVersion = "2026-9-29"
        };
        var context = await CreateVersionResolutionInstallerAsync(catalogMod);
        await using var db = context.Database;
        var pack = new ModPack
        {
            PackCode = "TEST-MIRA-CUSTOM",
            CustomFullMod = new ModPackCustomArtifact
            {
                FileName = "custom.zip",
                DisplayName = "Custom Mira",
                Version = "custom-1",
                AmongVersion = "2025.3.25",
                DownloadUrl = "https://example.test/custom.zip",
                ModType = "full",
                SourceKind = "github_full",
                Status = "clean"
            }
        };

        var result = await context.Installer.InstallPackAsync(
            pack, "steam", ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.NotNull(context.FullInstaller.LastModConfig);
        Assert.Equal("custom-1", context.FullInstaller.LastModConfig!.ModVersion);
        Assert.Equal("2025-3-25", context.FullInstaller.LastModConfig.AmongVersion);
        context.Api.Verify(x => x.GetCatalogVersionsAsync(
            It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("1.7.3", true)]
    [InlineData("1.7.2", false)]
    public async Task UpdateExistingInstance_UnresolvedPin_OnlyUpdatesAddonsWhenFullVersionUnchanged(string localVersion, bool succeeds)
    {
        var catalogMod = new ModConfiguration
        {
            Id = 13, ModName = "Town of Us Mira", ModType = "full",
            ModVersion = "1.7.9", AmongVersion = "2026-9-29"
        };
        var context = await CreateVersionResolutionInstallerAsync(catalogMod);
        await using var db = context.Database;
        var installPath = Path.Combine(_tempDir, "unresolved-update");
        var instance = await AddExistingInstanceAsync(context.Instances, installPath, localVersion, "2026-9-29");
        var pack = new ModPack
        {
            FullMod = new ModPackFullMod { Id = 13, Version = "1.7.3" },
            TouConfig = JsonDocument.Parse("{\"roles\":1}").RootElement
        };

        var result = await context.Installer.UpdateExistingInstanceAsync(
            instance.InstanceId, pack, "steam", ct: TestContext.Current.CancellationToken);

        Assert.Equal(succeeds, result.Success);
        Assert.Equal(succeeds ? null : "mod_pack_full_mod_among_version_unresolved", result.ErrorMessage);
        Assert.Equal(0, context.FullInstaller.InstallCallCount);
        Assert.True(File.Exists(Path.Combine(installPath, "keep.txt")));
        Assert.Equal(succeeds, context.Instances.GetConfigs(instance.InstanceId).Any());
        Assert.Equal(localVersion, context.Instances.GetInstance(instance.InstanceId)!.FullModVersion);
        context.Api.Verify(x => x.GetCatalogVersionsAsync(13, It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            succeeds ? Times.Never : Times.Once);
    }

    [Fact]
    public async Task UpdateExistingInstance_SameVersionWithWrongAmongVersion_DoesNotReinstall()
    {
        var catalogMod = new ModConfiguration
        {
            Id = 13,
            ModName = "Town of Us Mira",
            ModType = "full",
            ModVersion = "1.7.9-beta2",
            AmongVersion = "2026-9-29",
            AvailableReleases =
            [
                new ModRelease { Version = "1.7.3", AmongVersion = "2026-8-18" }
            ]
        };
        var context = await CreateVersionResolutionInstallerAsync(catalogMod);
        await using var db = context.Database;
        var installPath = Path.Combine(_tempDir, "existing-wrong-pair");
        var instance = await AddExistingInstanceAsync(
            context.Instances, installPath, "1.7.3", "2026-9-29");
        var pack = new ModPack
        {
            PackCode = "TEST-MIRA-REPAIR",
            FullMod = new ModPackFullMod { Id = 13, Version = "1.7.3" }
        };

        var result = await context.Installer.UpdateExistingInstanceAsync(
            instance.InstanceId, pack, "steam", ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal(0, context.FullInstaller.InstallCallCount);
        Assert.True(File.Exists(Path.Combine(installPath, "keep.txt")));
        var stored = context.Instances.GetInstance(instance.InstanceId);
        Assert.NotNull(stored);
        Assert.Equal("2026-9-29", stored.AmongVersion);
    }

    [Fact]
    public async Task UpdateExistingInstance_LatestManifest_ReinstallsUsingCatalogPair()
    {
        var catalogMod = new ModConfiguration
        {
            Id = 13,
            ModName = "Town of Us Mira",
            ModType = "full",
            ModVersion = "1.7.9-beta2",
            AmongVersion = "2026-9-29"
        };
        var context = await CreateVersionResolutionInstallerAsync(catalogMod);
        await using var db = context.Database;
        var installPath = Path.Combine(_tempDir, "existing-latest");
        var instance = await AddExistingInstanceAsync(
            context.Instances, installPath, "1.7.9-beta2", "2026-9-29");
        var pack = new ModPack
        {
            PackCode = "TEST-MIRA-LATEST-UPDATE",
            FullMod = new ModPackFullMod { Id = 13, Version = "latest" }
        };

        var result = await context.Installer.UpdateExistingInstanceAsync(
            instance.InstanceId, pack, "steam", ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal(1, context.FullInstaller.InstallCallCount);
        Assert.Equal("1.7.9-beta2", context.FullInstaller.LastModConfig?.ModVersion);
        Assert.Equal("2026-9-29", context.FullInstaller.LastModConfig?.AmongVersion);
        Assert.False(File.Exists(Path.Combine(installPath, "keep.txt")));
    }

    private async Task<ModInstance> AddExistingInstanceAsync(
        ModInstanceRepository instances,
        string installPath,
        string fullModVersion,
        string amongVersion)
    {
        Directory.CreateDirectory(installPath);
        await File.WriteAllTextAsync(
            Path.Combine(installPath, "keep.txt"), "keep", TestContext.Current.CancellationToken);
        var instance = new ModInstance
        {
            InstanceId = Guid.NewGuid().ToString("D"),
            DisplayName = "Existing Mira",
            BaseModId = 13,
            BaseModName = "Town of Us Mira",
            FullModVersion = fullModVersion,
            AmongVersion = amongVersion,
            Platform = "steam",
            InstallPath = installPath,
            Origin = "shared_pack",
            SourcePackCode = "TEST-MIRA-EXISTING"
        };
        instances.AddInstance(instance);
        return instance;
    }

    private async Task<(
        DatabaseService Database,
        ModInstanceRepository Instances,
        ModInstanceInstallerTestsHelpers.FakeFullModInstaller FullInstaller,
        ModPackInstaller Installer,
        Mock<ISUSModderApiClient> Api)> CreateVersionResolutionInstallerAsync(
            ModConfiguration catalogMod,
            bool installAsNewInstance = true)
    {
        var db = await CreateInitializedDatabaseAsync();
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(x => x.GetCatalogVersionsAsync(
                It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogVersionsDto>
            {
                StatusCode = 200,
                Data = new CatalogVersionsDto { Versions = [] }
            });
        var modRepo = new ModRepository(db, api.Object);
        ConfigManager.SetRepository(modRepo);
        modRepo.SaveAllMods([catalogMod]);

        var instanceRepo = new ModInstanceRepository(db);
        var fakeFull = new ModInstanceInstallerTestsHelpers.FakeFullModInstaller();
        var instanceInstaller = installAsNewInstance
            ? new ModInstanceInstaller(
                instanceRepo, fakeFull, new ModInstanceInstallerTestsHelpers.FakeDllInstaller())
            : null;
        var configuration = new ConfigurationBuilder().Build();
        var configService = new ConfigService();
        var log = new TestDiagnosticsOutput();
        var versionService = new ModVersionService(log, api.Object);
        versionService.ClearCache(catalogMod.Id);
        var installer = new ModPackInstaller(
            configuration,
            configService,
            new DllModificationService(configService, log),
            log,
            instanceInstaller,
            instanceRepo,
            versionService);
        return (db, instanceRepo, fakeFull, installer, api);
    }

    // Każdy zapis/odczyt ToU testu musi trafić w unikalny sandbox — nigdy w realną ścieżkę profilu.
    private void AssertSandboxed(string path) =>
        Assert.StartsWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(_tempDir)) + Path.DirectorySeparatorChar,
            Path.GetFullPath(path),
            StringComparison.OrdinalIgnoreCase);

    public void Dispose()
    {
        ModInstanceTouConfigService.SettingsPathOverride = _previousTouSettingsPathOverride;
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

    private async Task<DatabaseService> CreateInitializedDatabaseAsync()
    {
        var db = new DatabaseService(Path.Combine(_tempDir, Guid.NewGuid().ToString("N"), "susmodder.db"));
        await db.InitializeAsync();
        return db;
    }
}

internal sealed class SingleResponseHttpServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _serverTask;
    private readonly byte[] _body;

    public SingleResponseHttpServer(byte[] body)
    {
        _body = body;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        Port = port;
        Url = $"http://127.0.0.1:{port}/artifact.dll";
        _serverTask = Task.Run(ServeOnceAsync);
    }

    public string Url { get; }

    public int Port { get; }

    public byte[] Body => _body;

    private async Task ServeOnceAsync()
    {
        try
        {
            using var client = await _listener.AcceptTcpClientAsync(_cts.Token);
            await using var stream = client.GetStream();
            var buffer = new byte[1024];
            _ = await stream.ReadAsync(buffer, _cts.Token);
            var headers = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: application/octet-stream\r\n" +
                $"Content-Length: {_body.Length}\r\n" +
                "Connection: close\r\n\r\n");
            await stream.WriteAsync(headers, _cts.Token);
            await stream.WriteAsync(_body, _cts.Token);
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
        try { _serverTask.Wait(TimeSpan.FromSeconds(1)); } catch { }
        _cts.Dispose();
    }
}

/// <summary>
/// Współdzielone buildery i fake installery z ModInstanceInstallerTests.
/// </summary>
internal static class ModInstanceInstallerTestsHelpers
{
    public static ModConfiguration CreateFullMod() =>
        new()
        {
            Id = 10,
            ModName = "Town of Us",
            ModType = "full",
            ModVersion = "5.5.0",
            AmongVersion = "2024.6",
            GitHubRepoOrLink = "https://example.test/tou.zip"
        };

    public static ModConfiguration CreateDllMod() =>
        new()
        {
            Id = 20,
            ModName = "AleLuduMod",
            ModType = "dll",
            ModVersion = "2.0",
            DllInstallPath = Path.Combine("BepInEx", "plugins"),
            GitHubRepoOrLink = "https://example.test/aleludu.dll"
        };

    public sealed class FakeFullModInstaller : IFullModInstanceInstaller
    {
        public string? LastTargetPath { get; private set; }
        public string? LastPlatform { get; private set; }
        public ModConfiguration? LastModConfig { get; private set; }
        public int InstallCallCount { get; private set; }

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
            LastPlatform = platform;
            LastModConfig = modConfig;
            InstallCallCount++;
            Directory.CreateDirectory(targetInstallPath);
            File.WriteAllText(Path.Combine(targetInstallPath, "Among Us.exe"), string.Empty);
            return Task.FromResult(ModInstallResult.Succeeded());
        }
    }

    public sealed class FakeDllInstaller : IDllModInstanceInstaller
    {
        public ModConfiguration? LastTargetMod { get; private set; }
        public int InstallCallCount { get; private set; }

        public Task<string?> InstallAsync(ModConfiguration dllMod, ModConfiguration targetMod, string platform)
        {
            InstallCallCount++;
            LastTargetMod = targetMod;
            var targetDir = Path.Combine(targetMod.InstallPath!, dllMod.DllInstallPath ?? string.Empty);
            Directory.CreateDirectory(targetDir);
            var targetPath = Path.Combine(targetDir, $"{dllMod.ModName}.dll");
            File.WriteAllText(targetPath, string.Empty);
            return Task.FromResult<string?>(targetPath);
        }
    }
}
