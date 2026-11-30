using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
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
using SUSModder.Core.Tests.Storage;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Services;

// xunit.v3: pominięcie testu to wyjątek-fabryka (jak Assert.Skip), dostępny po tej przestrzeni nazw.
using System.Runtime.CompilerServices;
using Xunit.Sdk;

[CollectionDefinition("Mod pack installation", DisableParallelization = true)]
public sealed class ModPackInstallationCollection
{
    /// <summary>
    /// Konfiguracja legendary użytkownika odczytana RAZ, przy pierwszym użyciu w procesie testów. Wszystkich klas,
    /// które podmieniają <c>LEGENDARY_CONFIG_PATH</c> procesu, nie da się uruchomić w tym samym procesie: druga
    /// klasa zobaczyłaby ścieżkę sandboxową pierwszej i odczytałaby ją jako „konfigurację użytkownika" (produkcja robi
    /// tak samo), przez co jej granice przestałyby cokolwiek sprawdzać. Odczyt przed podmianą nie wystarcza: drugi
    /// zbiór wykonawców xunit dziedziczy otoczenie już podmienione. Te klasy uruchamiaj osobno
    /// (<c>dotnet test --filter FullyQualifiedName~...</c>).
    /// </summary>
    internal static readonly Lazy<string> CapturedUserConfigDirectory = new(() => Path.TrimEndingDirectorySeparator(
        Path.GetFullPath(LegendaryBaseUrlState.ResolveConfigDirectory())));
}

/// <summary>
/// Naprawa zestawu = po zgodzie odinstalowanie uszkodzonego folderu i wpisu, potem zwykła nowa instalacja tej samej
/// paczki (ta sama nazwa, platforma, źródło, pełny manifest i wszystkie DLL). Zero prawdziwej instalacji, gry, sieci
/// i prawdziwego legendary — wszystkie ścieżki produkcyjne są wstrzykniętymi fakeami.
/// </summary>
/// <remarks>
/// Cała klasa podmienia <c>LEGENDARY_CONFIG_PATH</c> procesu, więc uruchamiaj ją osobno
/// (<c>dotnet test --filter FullyQualifiedName~ModPackInstallerRepairTests</c>).
/// </remarks>
[Collection("Mod pack installation")]
public sealed class ModPackInstallerRepairTests : IDisposable
{
    private const string EpicAppId = "963137e4c29d4c79a81323b8fab03a40";
    private const string ExternalDllUrl = "https://api.example.test/v2/modpacks/TEST-MIRA-REPAIR/dlls/external";
    private const string CustomDllUrl = "https://api.example.test/v2/modpacks/TEST-MIRA-REPAIR/dlls/custom";

    /// <summary>
    /// Konfiguracja użytkownika widziana przez proces legendary. Test nie czyta jej ani nie zapisuje; porównuje ją
    /// z RZECZYWISTĄ wartością zmiennej w chwili wywołania (inna klasa testowa może ją na czas swojego testu podmienić).
    /// </summary>
    private static string RealTeamConfigDirectory => Path.TrimEndingDirectorySeparator(
        Path.GetFullPath(LegendaryBaseUrlState.ResolveConfigDirectory()));

    private static bool IsRealTeamConfigDirectory(string path) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),
            ModPackInstallationCollection.CapturedUserConfigDirectory.Value,
            StringComparison.OrdinalIgnoreCase);

    private static bool IsProcessConfigDirectory(string? candidate, string? injected, string? seeded)
    {
        if (candidate == null)
            return false;

        if (string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate)),
                RealTeamConfigDirectory,
                StringComparison.OrdinalIgnoreCase))
            return true;

        if (injected != null && string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(injected)),
                StringComparison.OrdinalIgnoreCase))
            return true;

        return seeded != null && string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(seeded)),
            StringComparison.OrdinalIgnoreCase);
    }

    private static readonly FieldInfo ModRepositoryField = typeof(ConfigManager).GetField(
        "_modRepository", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

    private readonly string _tempRoot;
    private readonly string _previousModsInstallPath;
    private readonly IModRepository? _previousModRepository;
    private readonly string? _previousLegendaryConfigPath;
    private readonly string? _previousXdgConfigHome;
    private readonly string _sandboxConfigPath;
    private readonly string? _previousUserProfile;
    private readonly string? _previousTouSettingsPathOverride;

    public ModPackInstallerRepairTests()
    {
        // Globalny config ToU: ścieżka wstrzykiwana instancyjnie na unikalny sandbox tej klasy. `USERPROFILE`
        // dowodzi tu tylko profilu legendary (GetFolderPath czyta go raz na proces), więc jest utwardzeniem
        // dodatkowym, a nie podstawą — żaden test nie czyta realnego `AppData\LocalLow`.
        _previousUserProfile = Environment.GetEnvironmentVariable("USERPROFILE");
        _tempRoot = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("USERPROFILE", _tempRoot);
        _previousTouSettingsPathOverride = ModInstanceTouConfigService.SettingsPathOverride;
        ModInstanceTouConfigService.SettingsPathOverride = Path.Combine(
            _tempRoot, "LocalLow", "Innersloth", "Among Us", ModInstanceTouConfigService.DefaultConfigName);
        _previousModRepository = (IModRepository?)ModRepositoryField.GetValue(null);
        _previousModsInstallPath = PathSettings.ModsInstallPath;
        // Konfiguracja legendary użytkownika jest odczytywana RAZ (przed innymi klasami) — każda gałąź testów
        // porównuje z nią granice, a nieznane zmienne procesu inne klasy nie podsuną cudzej ścieżki.
        _ = ModPackInstallationCollection.CapturedUserConfigDirectory.Value;
        Directory.CreateDirectory(_tempRoot);
        PathSettings.SetCustomPath(_tempRoot);

        // Utwardzenie: proces testów sam nie widzi konfiguracji legendary użytkownika, a katalog tymczasowy
        // testu nie może się z nią pokrywać.
        _previousLegendaryConfigPath = Environment.GetEnvironmentVariable("LEGENDARY_CONFIG_PATH");
        _previousXdgConfigHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (IsRealTeamConfigDirectory(_tempRoot))
        {
            PathSettings.SetCustomPath(_previousModsInstallPath);
            throw new InvalidOperationException("Katalog testów pokrywa się z konfiguracją legendary użytkownika.");
        }

        var sandboxConfig = Path.Combine(_tempRoot, "legendary-config");
        _sandboxConfigPath = sandboxConfig;
        var xdgConfigHome = Path.Combine(_tempRoot, "xdg-config");
        Directory.CreateDirectory(xdgConfigHome);
        Environment.SetEnvironmentVariable("LEGENDARY_CONFIG_PATH", sandboxConfig);
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", xdgConfigHome);
    }

    [Fact]
    public async Task CheckRepair_DifferentAmongVersion_OffersRepairWithToken()
    {
        await using var context = await CreateContextAsync();

        var check = await GetRepairCheckAsync(context);

        Assert.True(check.NeedsRepair);
        Assert.True(check.CanRepair, check.ErrorCode);
        Assert.Null(check.ErrorCode);
        Assert.False(string.IsNullOrWhiteSpace(check.CheckToken));
        Assert.Equal("1.7.3", check.FullModVersion);
        Assert.Equal("2026-9-29", check.InstalledAmongVersion);
        Assert.Equal("2026-8-18", check.RequiredAmongVersion);
        Assert.Equal(0, context.FullInstaller.InstallCallCount);
        Assert.Equal(0, context.DllInstaller.InstallCallCount);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
    }

    [Fact]
    public async Task CheckRepair_MatchingAmongVersion_ReturnsNotNeeded()
    {
        await using var context = await CreateContextAsync();
        var instance = context.Instances.GetInstance(context.Instance.InstanceId)!;
        instance.AmongVersion = "2026.8.18";
        context.Instances.UpdateInstance(instance);

        var check = await GetRepairCheckAsync(context);

        Assert.False(check.NeedsRepair);
        Assert.False(check.CanRepair);
        Assert.Null(check.ErrorCode);
        Assert.Null(check.CheckToken);
    }

    [Theory]
    [InlineData("latest", "mod_pack_repair_full_version_unknown")]
    [InlineData("1.7.4", "mod_pack_repair_full_version_changed")]
    public async Task CheckRepair_NonExactManifestVersion_DoesNotGuess(string version, string errorCode)
    {
        await using var context = await CreateContextAsync();
        context.Pack.FullMod!.Version = version;

        var check = await context.Installer.CheckRepairAsync(
            context.Instance.InstanceId, context.Pack, TestContext.Current.CancellationToken);

        Assert.False(check.NeedsRepair);
        Assert.False(check.CanRepair);
        Assert.Equal(errorCode, check.ErrorCode);
        Assert.Null(check.CheckToken);
        Assert.Equal(0, context.FullInstaller.InstallCallCount);
    }

    [Fact]
    public async Task CheckRepair_PackCodeMismatch_IsBlocked()
    {
        await using var context = await CreateContextAsync();
        context.Pack.PackCode = "OTHER-PACK";

        var check = await GetRepairCheckAsync(context);

        Assert.False(check.NeedsRepair);
        Assert.False(check.CanRepair);
        Assert.Equal("mod_pack_repair_pack_mismatch", check.ErrorCode);
        Assert.Null(check.CheckToken);
    }

    [Fact]
    public async Task CheckRepair_MapOwnedByAnotherInstance_IsBlocked()
    {
        await using var context = await CreateContextAsync();
        var map = await InstallationMapManager.LoadInstallationMapAsync(context.InstallPath);
        map!.InstanceId = Guid.NewGuid().ToString("D");
        await InstallationMapManager.SaveInstallationMapAsync(context.InstallPath, map);

        var check = await GetRepairCheckAsync(context);

        Assert.True(check.NeedsRepair);
        Assert.False(check.CanRepair);
        Assert.Equal("mod_pack_repair_map_mismatch", check.ErrorCode);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
    }

    [Fact]
    public async Task CheckRepair_FolderWithoutInstallationMap_RequiresReadableMap()
    {
        await using var context = await CreateContextAsync();
        File.Delete(Path.Combine(context.InstallPath, ".susmodder-install.json"));

        var check = await GetRepairCheckAsync(context);

        Assert.True(check.NeedsRepair);
        Assert.False(check.CanRepair);
        Assert.Equal("mod_pack_repair_map_missing", check.ErrorCode);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
    }

    [Fact]
    public async Task CheckRepair_CorruptedInstallationMap_RequiresReadableMap()
    {
        await using var context = await CreateContextAsync();
        await File.WriteAllTextAsync(
            Path.Combine(context.InstallPath, ".susmodder-install.json"),
            "{\"version\":\"2.0\",\"instanceId\":",
            TestContext.Current.CancellationToken);

        var check = await GetRepairCheckAsync(context);

        Assert.True(check.NeedsRepair);
        Assert.False(check.CanRepair);
        Assert.Equal("mod_pack_repair_map_unreadable", check.ErrorCode);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
    }

    [Fact]
    public async Task CheckRepair_InstallationMapWithoutInstanceId_RequiresReadableMap()
    {
        await using var context = await CreateContextAsync();
        var map = await InstallationMapManager.LoadInstallationMapAsync(context.InstallPath);
        map!.InstanceId = null;
        await InstallationMapManager.SaveInstallationMapAsync(context.InstallPath, map);

        var check = await GetRepairCheckAsync(context);

        Assert.True(check.NeedsRepair);
        Assert.False(check.CanRepair);
        Assert.Equal("mod_pack_repair_map_missing", check.ErrorCode);
    }

    [Fact]
    public async Task Repair_MissingInstallationMap_DeletesNeitherFilesNorEntry()
    {
        await using var context = await CreateContextAsync();
        var check = await GetRepairCheckAsync(context);
        File.Delete(Path.Combine(context.InstallPath, ".susmodder-install.json"));

        var result = await context.Installer.RepairAsync(
            context.Instance.InstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_repair_map_missing", result.ErrorMessage);
        Assert.Empty(context.DeletedPaths);
        Assert.Equal(0, context.FullInstaller.InstallCallCount);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
        var instance = context.Instances.GetInstance(context.Instance.InstanceId)!;
        Assert.Equal(ModInstanceOrigins.SharedPack, instance.Origin);
        Assert.DoesNotContain(context.Instances.GetAllInstancesIncludingRepairing(), i => i.InstanceId != context.Instance.InstanceId);
    }

    [Fact]
    public async Task CheckRepair_TargetOutsideManagedLibrary_IsBlocked()
    {
        await using var context = await CreateContextAsync();
        var outsidePath = Path.Combine(Path.GetDirectoryName(context.TempRoot)!, $"outside-{Guid.NewGuid():N}");
        Directory.CreateDirectory(outsidePath);
        var sentinel = Path.Combine(outsidePath, "keep.txt");
        await File.WriteAllTextAsync(sentinel, "keep", TestContext.Current.CancellationToken);
        var instance = context.Instances.GetInstance(context.Instance.InstanceId)!;
        instance.InstallPath = outsidePath;
        context.Instances.UpdateInstance(instance);

        try
        {
            var check = await context.Installer.CheckRepairAsync(
                context.Instance.InstanceId, context.Pack, TestContext.Current.CancellationToken);

            Assert.True(check.NeedsRepair);
            Assert.False(check.CanRepair);
            Assert.Equal("mod_pack_repair_unsafe_path", check.ErrorCode);
            Assert.True(File.Exists(sentinel));
            Assert.Equal(0, context.FullInstaller.InstallCallCount);
        }
        finally
        {
            Directory.Delete(outsidePath, recursive: true);
        }
    }

    [Fact]
    public async Task CheckRepair_SymlinkTarget_IsBlockedWithoutTouchingExternalTree()
    {
        await using var context = await CreateContextAsync();
        var externalPath = Path.Combine(Path.GetDirectoryName(context.TempRoot)!, $"external-{Guid.NewGuid():N}");
        Directory.CreateDirectory(externalPath);
        var sentinel = Path.Combine(externalPath, "keep.txt");
        await File.WriteAllTextAsync(sentinel, "keep", TestContext.Current.CancellationToken);
        var junction = Path.Combine(context.TempRoot, "linked-mira");
        if (!StorageSizeMeasurementServiceTests.TryCreateJunction(externalPath, junction))
        {
            Directory.Delete(externalPath, recursive: true);
            Assert.Skip("System nie pozwala utworzyć junctiona w środowisku testowym.");
            return;
        }

        try
        {
            var instance = context.Instances.GetInstance(context.Instance.InstanceId)!;
            instance.InstallPath = junction;
            context.Instances.UpdateInstance(instance);

            var check = await context.Installer.CheckRepairAsync(
                context.Instance.InstanceId, context.Pack, TestContext.Current.CancellationToken);

            Assert.True(check.NeedsRepair);
            Assert.False(check.CanRepair);
            Assert.Equal("mod_pack_repair_unsafe_path", check.ErrorCode);
            Assert.True(File.Exists(sentinel));
            Assert.Equal(0, context.FullInstaller.InstallCallCount);
        }
        finally
        {
            StorageSizeMeasurementServiceTests.TryDeleteJunction(junction);
            Directory.Delete(externalPath, recursive: true);
        }
    }

    [Fact]
    public async Task CheckRepair_UnsafeExternalDllPath_IsBlocked()
    {
        await using var context = await CreateContextAsync();
        context.Pack.ExternalDlls[0].DllInstallPath = Path.Combine("..", "outside");

        var check = await GetRepairCheckAsync(context);

        Assert.True(check.NeedsRepair);
        Assert.False(check.CanRepair);
        Assert.Equal("mod_pack_repair_unsafe_dll_path", check.ErrorCode);
        Assert.Equal(0, context.FullInstaller.InstallCallCount);
    }

    [Fact]
    public async Task CheckRepair_DllMissingFromCatalog_IsBlocked()
    {
        await using var context = await CreateContextAsync();
        context.Pack.DllMods = [new ModPackDllMod { DllModId = 999, DllModVersion = "1.0.0" }];

        var check = await GetRepairCheckAsync(context);

        Assert.True(check.NeedsRepair);
        Assert.False(check.CanRepair);
        Assert.Equal("mod_pack_repair_dll_not_in_catalog", check.ErrorCode);
        Assert.Equal(0, context.FullInstaller.InstallCallCount);
    }

    [Fact]
    public async Task Repair_WithoutConsent_DoesNothing()
    {
        await using var context = await CreateContextAsync();
        var check = await GetRepairCheckAsync(context);

        var result = await context.Installer.RepairAsync(
            context.Instance.InstanceId, context.Pack, check.CheckToken!, userConsented: false,
            ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_repair_consent_required", result.ErrorMessage);
        Assert.Equal(0, context.FullInstaller.InstallCallCount);
        Assert.Empty(context.DeletedPaths);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
        Assert.Equal("2026-9-29", context.Instances.GetInstance(context.Instance.InstanceId)!.AmongVersion);
    }

    [Fact]
    public async Task Repair_StaleCheckToken_IsRejectedWithoutWrites()
    {
        await using var context = await CreateContextAsync();
        await GetRepairCheckAsync(context);

        var result = await context.Installer.RepairAsync(
            context.Instance.InstanceId, context.Pack, "not-the-checked-token", userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_repair_target_changed", result.ErrorMessage);
        Assert.Equal(0, context.FullInstaller.InstallCallCount);
        Assert.Empty(context.DeletedPaths);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
    }

    [Fact]
    public async Task Repair_ReinstallsFullManifestWithSameNamePlatformSourceAndAllDlls()
    {
        await using var context = await CreateContextAsync();
        var check = await GetRepairCheckAsync(context);
        var oldInstanceId = context.Instance.InstanceId;

        var result = await context.Installer.RepairAsync(
            context.Instance.InstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage + " | failed=" + string.Join(",", result.FailedMods) + " | log=" + string.Join(" || ", context.Log.Messages));
        Assert.Empty(result.FailedMods);
        Assert.Single(context.DeletedPaths);
        Assert.True(PathEquals(context.InstallPath, context.DeletedPaths[0]));

        // Nowa instalacja: ta sama nazwa, platforma i źródło; nowy wpis; stary wpis zniknął.
        Assert.Equal(1, context.FullInstaller.InstallCallCount);
        Assert.Equal("steam", context.FullInstaller.LastPlatform);
        Assert.Equal("1.7.3", context.FullInstaller.LastMod!.ModVersion);
        Assert.NotNull(result.InstanceId);
        Assert.NotEqual(oldInstanceId, result.InstanceId);
        var instance = context.Instances.GetInstance(result.InstanceId!)!;
        Assert.Equal("Mira repair", instance.DisplayName);
        Assert.Equal("steam", instance.Platform);
        Assert.Equal(ModInstanceOrigins.SharedPack, instance.Origin);
        Assert.Equal("TEST-MIRA-REPAIR", instance.SourcePackCode);
        Assert.Equal("2026-8-18", instance.AmongVersion);
        Assert.Equal("keep instance notes", instance.Notes);
        Assert.Null(context.Instances.GetInstance(oldInstanceId));

        // Wszystkie DLL: oba katalogowe (dokładne wersje z manifestu) i oba external (plik + SHA256).
        Assert.Equal(["Alpha", "Beta"], context.DllInstaller.InstalledNames.OrderBy(n => n, StringComparer.Ordinal));
        var map = await InstallationMapManager.LoadInstallationMapAsync(instance.InstallPath);
        Assert.NotNull(map);
        Assert.Equal(result.InstanceId, map!.InstanceId);
        Assert.Equal("TEST-MIRA-REPAIR", map.SourcePackCode);
        // Installation Map zapisuje tylko pełny mod; external DLL (poza mapą) sprawdzamy na plikach.
        Assert.Empty(map.InstalledDlls);
        Assert.True(File.Exists(Path.Combine(instance.InstallPath, "BepInEx", "plugins", "Custom", "custom.dll")));
        Assert.Equal(
            SHA256.HashData(context.ExternalBytes),
            SHA256.HashData(await File.ReadAllBytesAsync(
                Path.Combine(instance.InstallPath, "BepInEx", "plugins", "External", "external.dll"),
                TestContext.Current.CancellationToken)));

        // Snapshot configu (ToU) jest na nowe InstanceId (kopia jak przy każdym replace); stary wpis zniknął z configami.
        Assert.NotEmpty(context.Instances.GetConfigs(result.InstanceId!));
        Assert.Empty(context.Instances.GetConfigs(oldInstanceId));

        // PinnedVersion i AutoUpdateEnabled starego zestawu nie giną: wracają razem z wpisem.
        Assert.Equal("1.7.3", instance.PinnedVersion);
        Assert.True(instance.AutoUpdateEnabled);
        Assert.Null(instance.RepairPausedOrigin);
    }

    [Fact]
    public async Task Repair_DllFailure_DoesNotReportSuccess()
    {
        await using var context = await CreateContextAsync();
        context.DllInstaller.FailuresRemaining = 1;
        var check = await GetRepairCheckAsync(context);

        var failed = await context.Installer.RepairAsync(
            context.Instance.InstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        // Instalacja DLL rzuciła — naprawa nie może twierdzić, że się udała.
        Assert.False(failed.Success);
        Assert.Equal("mod_instance_dll_install_failed", failed.ErrorMessage);

        // Wpis czekający na ponowienie nie udaje gotowego zestawu: origin naprawy, poza listami „Moje zestawy".
        var blocked = Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
        Assert.Equal(ModInstanceOrigins.RepairInProgress, blocked.Origin);
        Assert.Equal(ModInstanceOrigins.SharedPack, blocked.RepairPausedOrigin);
        Assert.DoesNotContain(context.Instances.GetPackInstances(), i => i.InstanceId == blocked.InstanceId);
    }

    [Fact]
    public async Task Repair_SecondAttempt_AfterReinstallRebuildsFromNewInstance()
    {
        await using var context = await CreateContextAsync();
        var check = await GetRepairCheckAsync(context);

        // Pierwsza naprawa odbudowuje zestaw nową instalacją (pełny manifest, wszystkie DLL).
        var first = await context.Installer.RepairAsync(
            context.Instance.InstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);
        Assert.True(first.Success, first.ErrorMessage);
        Assert.Single(context.Instances.GetAllInstances());
        var rebuilt = context.Instance;
        Assert.Equal(first.InstanceId, rebuilt.InstanceId);
        Assert.Equal("TEST-MIRA-REPAIR", rebuilt.SourcePackCode);
        Assert.Equal(ModInstanceOrigins.SharedPack, rebuilt.Origin);

        // Sprawdzenie po udanej instalacji: nic do naprawy, brak drugiego morderstwa folderu.
        var recheck = await context.Installer.CheckRepairAsync(
            rebuilt.InstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.False(recheck.NeedsRepair);
        Assert.Null(recheck.ErrorCode);
        Assert.Single(context.DeletedPaths);
    }

    [Fact]
    public async Task Repair_GameVersionMismatch_DoesNotCommitAndCanRetry()
    {
        await using var context = await CreateContextAsync();
        context.FullInstaller.InstalledAmongVersion = "2026.9.29";
        var check = await GetRepairCheckAsync(context);
        var pausedInstanceId = context.Instance.InstanceId;

        var failed = await context.Installer.RepairAsync(
            pausedInstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(failed.Success);
        Assert.Equal("mod_pack_repair_staged_version_mismatch", failed.ErrorMessage);
        Assert.Equal(ModInstanceOrigins.RepairInProgress, context.Instances.GetInstance(pausedInstanceId)!.Origin);
        Assert.Single(context.Instances.GetConfigs(pausedInstanceId), c => c.ConfigName == "saved");
        Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
        Assert.NotNull(context.FullInstaller.LastTargetPath);
        Assert.False(Directory.Exists(context.FullInstaller.LastTargetPath!));

        context.FullInstaller.InstalledAmongVersion = "2026.8.18";
        var resume = await context.Installer.CheckRepairAsync(
            pausedInstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(resume.CanRepair, resume.ErrorCode);
        var retried = await context.Installer.RepairAsync(
            pausedInstanceId, context.Pack, resume.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.True(retried.Success, retried.ErrorMessage);
        Assert.Equal(pausedInstanceId, retried.InstanceId);
        Assert.Equal(ModInstanceOrigins.SharedPack, context.Instances.GetInstance(pausedInstanceId)!.Origin);
        Assert.Single(context.Instances.GetConfigs(pausedInstanceId), c => c.ConfigName == "saved");
    }

    [Fact]
    public async Task Repair_GameVersionUnknown_KeepsFreshPausedInstallationAndCanRecheck()
    {
        await using var context = await CreateContextAsync();
        context.FullInstaller.InstalledAmongVersion = null;
        var check = await GetRepairCheckAsync(context);
        var oldInstanceId = context.Instance.InstanceId;

        var failed = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(failed.Success);
        Assert.Equal("mod_pack_repair_installed_version_unknown", failed.ErrorMessage);
        Assert.NotNull(failed.InstanceId);
        Assert.NotEqual(oldInstanceId, failed.InstanceId);
        var paused = context.Instances.GetInstance(failed.InstanceId!)!;
        Assert.Equal(ModInstanceOrigins.RepairInProgress, paused.Origin);
        Assert.Equal(ModInstanceOrigins.SharedPack, paused.RepairPausedOrigin);
        Assert.Equal("keep instance notes", paused.Notes);
        Assert.Equal("1.7.3", paused.PinnedVersion);
        Assert.True(paused.AutoUpdateEnabled);
        Assert.Null(context.Instances.GetInstance(oldInstanceId));
        Assert.Single(context.Instances.GetConfigs(paused.InstanceId), c => c.ConfigName == "saved");
        Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
        Assert.True(Directory.Exists(context.InstallPath));
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "Among Us.exe")));
        var map = await InstallationMapManager.LoadInstallationMapAsync(context.InstallPath);
        Assert.NotNull(map);
        Assert.Equal(paused.InstanceId, map!.InstanceId);

        var resume = await context.Installer.CheckRepairAsync(
            paused.InstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(resume.NeedsRepair);
        Assert.True(resume.CanRepair, resume.ErrorCode);
        context.FullInstaller.InstalledAmongVersion = "2026.8.18";
        var retried = await context.Installer.RepairAsync(
            paused.InstanceId, context.Pack, resume.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.True(retried.Success, retried.ErrorMessage);
        Assert.Equal(paused.InstanceId, retried.InstanceId);
        Assert.Equal(ModInstanceOrigins.SharedPack, context.Instances.GetInstance(paused.InstanceId)!.Origin);
        Assert.Single(context.Instances.GetConfigs(paused.InstanceId), c => c.ConfigName == "saved");
        Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
    }

    [Fact]
    public async Task CheckRepair_EpicWithoutEpicVersionManager_FailsClosed()
    {
        await using var context = await CreateContextAsync("epic");
        var installer = CreateInstallerWithoutEpicManager(context, manager: null);

        var check = await installer.CheckRepairAsync(
            context.Instance.InstanceId, context.Pack, TestContext.Current.CancellationToken);

        Assert.True(check.NeedsRepair);
        Assert.False(check.CanRepair);
        Assert.Equal("mod_pack_repair_epic_vanilla_unavailable", check.ErrorCode);
        Assert.Null(check.CheckToken);
        Assert.Empty(context.EpicRunner.Commands);
        Assert.Equal(0, context.FullInstaller.InstallCallCount);
    }

    [Fact]
    public async Task CheckRepair_EpicWithBaseEpicVersionManager_FailsClosed()
    {
        // Bazowy manager nie umie izolować konfiguracji legendary - naprawa Epic nie może go użyć.
        await using var context = await CreateContextAsync("epic");
        var installer = CreateInstallerWithoutEpicManager(context, new EpicVersionManager(context.Log, null!));

        var check = await installer.CheckRepairAsync(
            context.Instance.InstanceId, context.Pack, TestContext.Current.CancellationToken);

        Assert.True(check.NeedsRepair);
        Assert.False(check.CanRepair);
        Assert.Equal("mod_pack_repair_epic_vanilla_unavailable", check.ErrorCode);
        Assert.Empty(context.EpicRunner.Commands);
    }

    [Fact]
    public async Task Repair_Epic_ReinstallsOverlayPinnedGameAndAllDlls()
    {
        await using var context = await CreateContextAsync("epic");
        var check = await GetRepairCheckAsync(context);
        Assert.True(check.CanRepair, check.ErrorCode);

        var result = await context.Installer.RepairAsync(
            context.Instance.InstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);
        Assert.True(result.Success, result.ErrorMessage + " | failed=" + string.Join(",", result.FailedMods) + " | log=" + string.Join(" || ", context.Log.Messages) + " | deleted=" + string.Join(",", context.DeletedPaths) + " | full=" + context.FullInstaller.InstallCallCount);
        Assert.Empty(result.FailedMods);
        Assert.Single(context.DeletedPaths);
        Assert.True(PathEquals(context.InstallPath, context.DeletedPaths[0]));
        Assert.Equal(1, context.FullInstaller.InstallCallCount);
        Assert.Equal("epic", context.FullInstaller.LastPlatform);

        // Gra: przypięta wersja Among Us z manifestu na izolowanej konfiguracji legendary, na której pracuje proces.
        var install = Assert.Single(
            context.EpicRunner.Commands, c => c.Contains(" --manifest ", StringComparison.Ordinal));
        Assert.Contains("--manifest", install);
        Assert.Contains("2026.8.18", install);
        Assert.DoesNotContain(context.EpicRunner.Commands, c => c.StartsWith("uninstall", StringComparison.Ordinal));
        Assert.DoesNotContain(context.EpicRunner.Commands, c => c.StartsWith("import", StringComparison.Ordinal));
        // Operacja na konfiguracji naprawy (poza konfiguracją użytkownika sandboxu).
        Assert.NotNull(context.EpicRunner.LastConfigDirectory);
        Assert.StartsWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.EpicSandbox.Work)),
            context.EpicRunner.LastConfigDirectory);
        Assert.NotEqual(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.EpicSandbox.Root)),
            context.EpicRunner.LastConfigDirectory);
        Assert.NotEqual(RealTeamConfigDirectory, context.EpicRunner.LastConfigDirectory);

        // Właściwa AmongVersion w nowym wpisie + wszystkie DLL manifestu.
        Assert.Equal("2026-8-18", context.Instances.GetInstance(result.InstanceId!)!.AmongVersion);
        Assert.Equal(["Alpha", "Beta"], context.DllInstaller.InstalledNames);
        Assert.Collection(context.ExternalHandler!.RequestUris,
            uri => Assert.Equal(ExternalDllUrl, uri),
            uri => Assert.Equal(CustomDllUrl, uri));
        // Nowa instancja: ścieżka istnieje i ma odtworzoną grę z przypiętego manifestu.
        var newInstance = context.Instances.GetInstance(result.InstanceId!)!;
        Assert.True(File.Exists(EpicInstallPathResolver.GetExpectedGameExePath(newInstance.InstallPath)));
    }

    [Fact]
    public async Task Repair_Epic_VanillaGameDoesNotOverwriteSetOverlay()
    {
        await using var context = await CreateContextAsync("epic");
        // Przypięta gra ma własny winhttp.dll; overlay zestawu (doorstop) jest tym samym plikiem — musi zostać.
        context.EpicSandbox.VanillaConflictsWithOverlay = true;
        var check = await GetRepairCheckAsync(context);
        Assert.True(check.CanRepair, check.ErrorCode);

        var result = await context.Installer.RepairAsync(
            context.Instance.InstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage + " | " + string.Join(" || ", context.Log.Messages));
        var newInstance = context.Instances.GetInstance(result.InstanceId!)!;
        var gamePath = Path.Combine(newInstance.InstallPath, "AmongUs");
        // Gra odtworzona (Among Us.exe z przypiętego manifestu)…
        Assert.True(File.Exists(Path.Combine(gamePath, "Among Us.exe")));
        // …ale plik overlayu zestawu został nietknięty przez grę.
        Assert.Equal("epic overlay", File.ReadAllText(Path.Combine(gamePath, "winhttp.dll")));
    }

    [Fact]
    public async Task Repair_Epic_SeededIsolatedConfigWithoutSession_FailsClosedBeforeDeleting()
    {
        await using var context = await CreateContextAsync("epic");
        context.EpicSandbox.SeedWithoutSession = true;
        var check = await GetRepairCheckAsync(context);
        Assert.True(check.CanRepair, check.ErrorCode);

        var result = await context.Installer.RepairAsync(
            context.Instance.InstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_repair_vanilla_auth_required", result.ErrorMessage);
        Assert.Empty(context.EpicRunner.Commands);
        Assert.Empty(context.DeletedPaths);
        Assert.Equal(0, context.FullInstaller.InstallCallCount);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
        Assert.Equal("2026-9-29", context.Instances.GetInstance(context.Instance.InstanceId)!.AmongVersion);
        Assert.Single(context.Instances.GetAllInstances());
    }

    [Fact]
    public async Task Repair_EpicVanillaFailure_LeavesOriginalUntouched()
    {
        await using var context = await CreateContextAsync("epic");
        context.EpicRunner.FailInstall = true;
        var check = await GetRepairCheckAsync(context);
        Assert.True(check.CanRepair, check.ErrorCode);

        var result = await context.Installer.RepairAsync(
            context.Instance.InstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_repair_vanilla_missing", result.ErrorMessage);
        Assert.Contains("vanilla", result.FailedMods);
        Assert.Empty(context.DeletedPaths);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
        Assert.Equal("old vanilla", File.ReadAllText(Path.Combine(context.InstallPath, "AmongUs", "Among Us.exe")));
        Assert.Equal("2026-9-29", context.Instances.GetInstance(context.Instance.InstanceId)!.AmongVersion);
        Assert.Single(context.Instances.GetAllInstances());
    }

    [Fact]
    public async Task Repair_EpicManagerFalse_PropagatesLastFailureCodeBeforeRemoval()
    {
        await using var context = await CreateContextAsync("epic");
        context.EpicRunner.FailInstall = true;
        // Fake musi dostać rzeczywisty katalog operacji, nie tylko katalog roboczy.
        ModPackInstaller.RepairTestHooks.SetIsolatedEpicManagerFactory(
            context.Installer,
            (_, isolatedConfig, _) => new RepairFakeIsolatedGameInstaller(
                isolatedConfig,
                (version, targetPath) => context.EpicSandbox.SeedIsolatedForInstallAsync(isolatedConfig, version, targetPath))
            {
                FailureCode = DownloadVerificationCodes.ToolDownloadFailed
            });

        var check = await GetRepairCheckAsync(context);
        Assert.True(check.CanRepair, check.ErrorCode);
        var result = await context.Installer.RepairAsync(
            context.Instance.InstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(DownloadVerificationCodes.ToolDownloadFailed, result.ErrorMessage);
        Assert.Contains("vanilla", result.FailedMods);
        Assert.Empty(context.DeletedPaths);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
        Assert.Equal(ModInstanceOrigins.SharedPack, context.Instances.GetInstance(context.Instance.InstanceId)!.Origin);
        Assert.Equal(0, context.FullInstaller.InstallCallCount);
        Assert.Empty(Directory.GetFileSystemEntries(context.EpicSandbox.Work));
    }

    [Fact]
    public async Task Repair_Epic_ResumeWithoutRestartReusesPausedEntry()
    {
        await using var context = await CreateContextAsync("epic");
        context.FullInstaller.FailuresRemaining = 1;
        var check = await GetRepairCheckAsync(context);
        var oldInstanceId = context.Instance.InstanceId;

        var failed = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);
        Assert.False(failed.Success, failed.ErrorMessage);
        Assert.Equal(ModInstanceOrigins.RepairInProgress, context.Instances.GetInstance(oldInstanceId)!.Origin);

        var resume = await context.Installer.CheckRepairAsync(
            oldInstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(resume.CanRepair, resume.ErrorCode);
        var retried = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, resume.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.True(retried.Success, retried.ErrorMessage);
        Assert.Equal("2026-8-18", context.Instances.GetInstance(retried.InstanceId!)!.AmongVersion);
        Assert.Single(context.Instances.GetAllInstances());
    }

    [Fact]
    public async Task Repair_Epic_UserLegendaryConfig_IsReadOnly()
    {
        await using var context = await CreateContextAsync("epic");
        // Konfiguracja użytkownika (poza katalogiem naprawy) ma własną grę zarejestrowaną pod własną ścieżką.
        var userConfig = Path.Combine(context.TempRoot, "outside-user-legendary");
        Directory.CreateDirectory(Path.Combine(userConfig, "metadata"));
        await File.WriteAllTextAsync(
            Path.Combine(userConfig, "metadata", EpicAppId + ".json"),
            """{"app_name":"963137e4c29d4c79a81323b8fab03a40","base_urls":["https://cdn.example.test/user"]}""",
            TestContext.Current.CancellationToken);
        var userInstalled = "{\"" + EpicAppId + "\":{\"install_path\":\"C:\\\\Games\\\\UserAmongUs\",\"base_urls\":[\"https://cdn.example.test/user\"]}}";
        await File.WriteAllTextAsync(Path.Combine(userConfig, "installed.json"), userInstalled, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(
            Path.Combine(userConfig, "user.json"),
            """{"account_id":"user","access_token":"sandbox-token"}""",
            TestContext.Current.CancellationToken);
        var userFilesBefore = SnapshotFiles(userConfig);

        var checker = CreateInstallerWithUserConfig(
            context, userConfig,
            _ => Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes("manifest"))));
        // Globalna zmienna procesu wskazuje wyłącznie na fikcyjny katalog sandboxu; finally ją przywraca.
        Environment.SetEnvironmentVariable("LEGENDARY_CONFIG_PATH", userConfig);
        try
        {
            var check = await checker.CheckRepairAsync(
                context.Instance.InstanceId, context.Pack, TestContext.Current.CancellationToken);
            Assert.True(check.CanRepair, check.ErrorCode);

            var result = await checker.RepairAsync(
                context.Instance.InstanceId, context.Pack, check.CheckToken!, userConsented: true,
                ct: TestContext.Current.CancellationToken);

            Assert.True(result.Success, result.ErrorMessage + " | dirs=" + string.Join(",", context.EpicRunner.ConfigDirectories) + " | work=" + context.EpicSandbox.Work);
            var userFilesAfter = SnapshotFiles(userConfig);
            Assert.Equal(userFilesBefore.Keys.OrderBy(path => path, StringComparer.OrdinalIgnoreCase),
                userFilesAfter.Keys.OrderBy(path => path, StringComparer.OrdinalIgnoreCase));
            foreach (var (relativePath, content) in userFilesBefore)
                Assert.True(content.SequenceEqual(userFilesAfter[relativePath]), relativePath);

            Assert.DoesNotContain(context.EpicRunner.ConfigDirectories, d =>
                IsRealTeamConfigDirectory(d!) ||
                string.Equals(d, Path.TrimEndingDirectorySeparator(Path.GetFullPath(userConfig)), StringComparison.OrdinalIgnoreCase));
            Assert.True(context.EpicRunner.SessionCopiedBeforeInstall);
            Assert.True(context.EpicRunner.MetadataCopiedBeforeInstall);
            Assert.Contains(context.EpicRunner.Commands, c => c.Contains(" --manifest ", StringComparison.Ordinal));
            Assert.DoesNotContain(context.EpicRunner.Commands, c => c.StartsWith("uninstall", StringComparison.Ordinal));
            Assert.DoesNotContain(context.EpicRunner.Commands, c => c.StartsWith("import", StringComparison.Ordinal));
            Assert.Contains(context.EpicRunner.ConfigDirectories, d => d != null && d.StartsWith(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.EpicSandbox.Work)),
                StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            Environment.SetEnvironmentVariable("LEGENDARY_CONFIG_PATH", context.SandboxUserConfig);
        }
    }

    [Fact]
    public async Task Repair_FullInstallerThrowsBeforeNewEntry_KeepsRetriablePausedEntry()
    {
        await using var context = await CreateContextAsync();
        context.FullInstaller.FailuresRemaining = 1;
        var check = await GetRepairCheckAsync(context);
        var oldInstanceId = context.Instance.InstanceId;

        var failed = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        // Awaria przed powstaniem jakiegokolwiek pliku: stary wpis zostaje, ale już nie udaje gotowego zestawu.
        Assert.False(failed.Success, failed.ErrorMessage);
        var paused = context.Instances.GetInstance(oldInstanceId);
        Assert.NotNull(paused);
        Assert.Equal(ModInstanceOrigins.RepairInProgress, paused!.Origin);
        Assert.Equal(ModInstanceOrigins.SharedPack, paused.RepairPausedOrigin);
        Assert.Equal("TEST-MIRA-REPAIR", paused.SourcePackCode);
        Assert.DoesNotContain(context.Instances.GetPackInstances(), i => i.InstanceId == oldInstanceId);
        Assert.Null(context.Instances.GetAllInstances().FirstOrDefault(i => i.InstanceId == oldInstanceId));
        Assert.Single(context.Instances.ConfigRows, row => row.InstanceId == oldInstanceId);

        // Ten sam przycisk: sprawdzenie widzi ponowienie, nie „wszystko gotowe".
        var resume = await context.Installer.CheckRepairAsync(
            oldInstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(resume.NeedsRepair);
        Assert.True(resume.CanRepair, resume.ErrorCode);
        Assert.NotNull(resume.CheckToken);

        var retried = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, resume.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.True(retried.Success, retried.ErrorMessage + " | failed=" + string.Join(",", retried.FailedMods));
        // Ponowienie dokańcza ten sam wpis, zamiast tworzyć kolejny po każdej awarii.
        Assert.Equal(oldInstanceId, retried.InstanceId);
        Assert.Equal(ModInstanceOrigins.SharedPack, context.Instances.GetInstance(oldInstanceId)!.Origin);
        // Wstrzymany wpis wyjaśnił swoją wersję: ponowienie nie zgłupiało na „wersje już zgodne".
        Assert.Equal(2, context.FullInstaller.InstallCallCount);
    }

    [Fact]
    public async Task Repair_MapSaveFailureAfterNewEntryWritesPartialMap_RollsBackOnlyCreatedEntryAndRetries()
    {
        TrackingInstanceRepository? instances = null;
        var maps = new RepairFakeInstallationMapManager(() => instances!);
        await using var context = await CreateContextAsync(saveInstallationMap: maps.SaveAsync);
        instances = context.Instances;
        var foreign = await CreateForeignFolderAsync(context);
        var foreignConfigId = context.Instances.AddConfig(new ModInstanceConfig
        {
            InstanceId = foreign.InstanceId,
            ConfigType = "tou",
            ConfigName = "foreign",
            ConfigJson = "{\"roles\":2}"
        });
        context.Instances.ResetCounters();
        var check = await GetRepairCheckAsync(context);
        var oldInstanceId = context.Instance.InstanceId;

        var failed = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(failed.Success, string.Join(" || ", context.Log.Messages));
        Assert.True(
            string.Equals(failed.ErrorMessage, "map save failed", StringComparison.Ordinal),
            failed.ErrorMessage + " | " + string.Join(" || ", context.Log.Messages));
        Assert.Equal(oldInstanceId, failed.InstanceId);
        Assert.Equal(1, maps.SaveCallCount);
        Assert.True(maps.PartialMapWritten);
        var createdInstanceId = Assert.Single(context.Instances.AddedInstanceIds);
        Assert.Equal(createdInstanceId, maps.LastInstanceId);
        Assert.Null(context.Instances.GetInstance(createdInstanceId));
        Assert.Equal([createdInstanceId], context.Instances.DeletedInstanceIds);
        Assert.False(Directory.Exists(context.InstallPath));

        // Cofnięty został wyłącznie wpis tej próby; stary zestaw i cudze dane pozostają do ponowienia.
        var paused = context.Instances.GetInstance(oldInstanceId)!;
        Assert.Equal(ModInstanceOrigins.RepairInProgress, paused.Origin);
        Assert.Equal(ModInstanceOrigins.SharedPack, paused.RepairPausedOrigin);
        Assert.Single(context.Instances.GetConfigs(oldInstanceId), c => c.ConfigName == "saved");
        Assert.NotNull(context.Instances.GetInstance(foreign.InstanceId));
        Assert.True(File.Exists(Path.Combine(foreign.InstallPath, "keep-foreign.txt")));
        Assert.NotNull(context.Instances.GetConfigs(foreign.InstanceId).SingleOrDefault(c => c.Id == foreignConfigId));

        var resume = await context.Installer.CheckRepairAsync(
            oldInstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(resume.CanRepair, resume.ErrorCode);
        var retried = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, resume.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.True(retried.Success, retried.ErrorMessage);
        Assert.Equal(oldInstanceId, retried.InstanceId);
        Assert.Equal(2, maps.SaveCallCount);
        Assert.Single(context.Instances.GetConfigs(oldInstanceId), c => c.ConfigName == "saved");
        Assert.NotNull(context.Instances.GetInstance(foreign.InstanceId));
        Assert.True(File.Exists(Path.Combine(foreign.InstallPath, "keep-foreign.txt")));
        Assert.NotNull(context.Instances.GetConfigs(foreign.InstanceId).SingleOrDefault(c => c.Id == foreignConfigId));
    }

    [Fact]
    public async Task Repair_FullInstallerWritesPartialFileThenThrows_CleansPlannedFolderAndRetries()
    {
        await using var context = await CreateContextAsync();
        // Dawny wybór ścieżki z nazwy mógłby trafić w ten sąsiedni folder; cleanup naprawy nie może go ruszyć.
        var unrelatedPath = Path.Combine(context.TempRoot, "Mira repair");
        Directory.CreateDirectory(unrelatedPath);
        var unrelatedFile = Path.Combine(unrelatedPath, "keep.txt");
        await File.WriteAllTextAsync(unrelatedFile, "keep", TestContext.Current.CancellationToken);
        context.FullInstaller.CreatePartialFileOnFailure = true;
        context.FullInstaller.FailuresRemaining = 1;
        var check = await GetRepairCheckAsync(context);
        var oldInstanceId = context.Instance.InstanceId;

        var failed = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(failed.Success, failed.ErrorMessage);
        Assert.True(context.FullInstaller.PartialFileWritten);
        Assert.True(PathEquals(context.FullInstaller.LastTargetPath!, context.InstallPath));
        Assert.False(Directory.Exists(context.InstallPath));
        Assert.Single(Directory.GetFileSystemEntries(unrelatedPath));
        Assert.Equal("keep", File.ReadAllText(unrelatedFile));
        var paused = context.Instances.GetInstance(oldInstanceId)!;
        Assert.Equal(ModInstanceOrigins.RepairInProgress, paused.Origin);
        Assert.Equal(ModInstanceOrigins.SharedPack, paused.RepairPausedOrigin);
        Assert.Single(context.Instances.GetConfigs(oldInstanceId), c => c.ConfigName == "saved");
        Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
        Assert.Empty(context.Instances.GetPackInstances());

        var resume = await context.Installer.CheckRepairAsync(
            oldInstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(resume.CanRepair, resume.ErrorCode);
        var retried = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, resume.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.True(retried.Success, retried.ErrorMessage);
        Assert.Equal(oldInstanceId, retried.InstanceId);
        Assert.Equal(ModInstanceOrigins.SharedPack, context.Instances.GetInstance(oldInstanceId)!.Origin);
        Assert.Single(context.Instances.GetConfigs(oldInstanceId), c => c.ConfigName == "saved");
        Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
        Assert.Equal(2, context.FullInstaller.InstallCallCount);
        Assert.False(File.Exists(Path.Combine(context.InstallPath, "partial-install.txt")));
        Assert.Equal("keep", File.ReadAllText(unrelatedFile));
    }

    [Fact]
    public async Task Repair_ResumeWithoutRestart_ReusesPausedEntry()
    {
        await using var context = await CreateContextAsync();
        context.FullInstaller.FailuresRemaining = 1;
        var check = await GetRepairCheckAsync(context);
        var oldInstanceId = context.Instance.InstanceId;

        var failed = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);
        Assert.False(failed.Success, failed.ErrorMessage);

        // UI po nieudanej próbie sprawdza ponownie; nowy token wiąże się z wstrzymanym wpisem.
        var resume = await context.Installer.CheckRepairAsync(
            oldInstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(resume.CanRepair, resume.ErrorCode);
        var retried = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, resume.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.True(retried.Success, retried.ErrorMessage);
        Assert.Equal(2, context.FullInstaller.InstallCallCount);
        Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
        Xunit.Assert.True(
            string.Equals(oldInstanceId, retried.InstanceId, StringComparison.Ordinal),
            "paused=" + oldInstanceId + " new=" + retried.InstanceId + " err=" + retried.ErrorMessage +
            " | " + string.Join(" || ", context.Log.Messages));
        Assert.Equal(ModInstanceOrigins.SharedPack, context.Instances.GetInstance(oldInstanceId)!.Origin);
        // Configi starego wpisu przechodzą na odbudowany: nie ma pustego zestawu, z którego zniknął zapisany config ToU.
        Assert.Single(context.Instances.GetConfigs(oldInstanceId), c => c.ConfigName == "saved");
        Assert.DoesNotContain(context.Instances.GetConfigs(oldInstanceId), c => c.InstanceId != oldInstanceId);
    }

    [Fact]
    public async Task Repair_DllFailureAfterResume_KeepsSolePausedEntryAndConfigsUntilSuccessfulRetry()
    {
        await using var context = await CreateContextAsync();
        context.FullInstaller.FailuresRemaining = 1;
        var check = await GetRepairCheckAsync(context);
        var pausedInstanceId = context.Instance.InstanceId;

        var first = await context.Installer.RepairAsync(
            pausedInstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);
        Assert.False(first.Success, first.ErrorMessage);

        var resume = await context.Installer.CheckRepairAsync(
            pausedInstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(resume.CanRepair, resume.ErrorCode);
        context.DllInstaller.FailuresRemaining = 1;

        var failedResume = await context.Installer.RepairAsync(
            pausedInstanceId, context.Pack, resume.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(failedResume.Success);
        Assert.Equal("mod_instance_dll_install_failed", failedResume.ErrorMessage);
        var paused = context.Instances.GetInstance(pausedInstanceId);
        Assert.NotNull(paused);
        Assert.Equal(ModInstanceOrigins.RepairInProgress, paused!.Origin);
        Assert.Equal(ModInstanceOrigins.SharedPack, paused.RepairPausedOrigin);
        Assert.Single(context.Instances.GetConfigs(pausedInstanceId), c => c.ConfigName == "saved");
        Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
        Assert.False(Directory.Exists(context.InstallPath));

        var retryCheck = await context.Installer.CheckRepairAsync(
            pausedInstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(retryCheck.CanRepair, retryCheck.ErrorCode);
        var retried = await context.Installer.RepairAsync(
            pausedInstanceId, context.Pack, retryCheck.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.True(retried.Success, retried.ErrorMessage);
        Assert.Equal(pausedInstanceId, retried.InstanceId);
        Assert.Equal(ModInstanceOrigins.SharedPack, context.Instances.GetInstance(pausedInstanceId)!.Origin);
        Assert.Single(context.Instances.GetConfigs(pausedInstanceId), c => c.ConfigName == "saved");
        Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
        Assert.Equal(3, context.FullInstaller.InstallCallCount);
    }

    [Fact]
    public async Task Repair_RetryAfterPausedEntryWithoutPackageCode_IsBlocked()
    {
        await using var context = await CreateContextAsync();
        context.FullInstaller.FailuresRemaining = 1;
        var check = await GetRepairCheckAsync(context);
        var oldInstanceId = context.Instance.InstanceId;
        await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        var otherPack = context.Pack;
        otherPack.PackCode = "OTHER-PACK";
        var resume = await context.Installer.CheckRepairAsync(
            oldInstanceId, otherPack, TestContext.Current.CancellationToken);

        Assert.True(resume.NeedsRepair, resume.ErrorCode);
        Assert.False(resume.CanRepair);
        Assert.Equal("mod_pack_repair_pack_mismatch", resume.ErrorCode);
        Assert.Equal(1, context.FullInstaller.InstallCallCount);
    }

    [Fact]
    public async Task Repair_DllFailure_LeavesPausedEntryForRetryUntilReinstall()
    {
        await using var context = await CreateContextAsync();
        context.DllInstaller.FailuresRemaining = 1;
        var check = await GetRepairCheckAsync(context);
        var oldInstanceId = context.Instance.InstanceId;

        var failed = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);
        Assert.False(failed.Success);

        // Awaria po nowym wpisie: wstrzymany wpis nadal czeka, ponowienie znów buduje zestaw od zera.
        Assert.NotNull(context.Instances.GetInstance(oldInstanceId));
        Assert.Equal(ModInstanceOrigins.RepairInProgress, context.Instances.GetInstance(oldInstanceId)!.Origin);

        var resume = await context.Installer.CheckRepairAsync(
            oldInstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(resume.CanRepair, resume.ErrorCode);

        var retried = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, resume.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);
        Assert.True(retried.Success, retried.ErrorMessage);
        Assert.Single(context.Instances.GetAllInstances());
        Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
    }

    [Fact]
    public async Task Repair_AfterCrashOnHalfBuiltEntry_FinishesWithoutDuplicate()
    {
        await using var context = await CreateContextAsync();
        var halfBuilt = await CreateHalfBuiltBlockedEntryAsync(context);

        var check = await context.Installer.CheckRepairAsync(
            halfBuilt.InstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(check.CanRepair, check.ErrorCode);
        var dllsAfterCrash = context.Instances.DllRows.Count(d => d.InstanceId == halfBuilt.InstanceId);

        var result = await context.Installer.RepairAsync(
            halfBuilt.InstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        // Ponowienie dokańcza ten sam wpis zamiast budować drugi: reszta DLL dołoży się do istniejącego zestawu.
        Xunit.Assert.True(string.Equals(halfBuilt.InstanceId, result.InstanceId, StringComparison.Ordinal),
            "paused=" + halfBuilt.InstanceId + " new=" + result.InstanceId + " | " +
            string.Join(" || ", context.Log.Messages));
        Assert.True(context.Instances.DllRows.Count(d => d.InstanceId == halfBuilt.InstanceId) > dllsAfterCrash);
        Assert.Equal(1, context.FullInstaller.InstallCallCount);
        Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
        Assert.Single(context.Instances.GetAllInstances());
        var rebuilt = context.Instances.GetInstance(halfBuilt.InstanceId)!;
        Assert.Equal(ModInstanceOrigins.SharedPack, rebuilt.Origin);
        Assert.Null(rebuilt.RepairPausedOrigin);
        Assert.Equal("1.7.3", rebuilt.PinnedVersion);
        Assert.True(rebuilt.AutoUpdateEnabled);
        Assert.Equal("TEST-MIRA-REPAIR", rebuilt.SourcePackCode);
    }

    [Fact]
    public async Task Repair_ConfigMoveFails_LeavesEntryRetriableWithoutHalfCommit()
    {
        await using var context = await CreateContextAsync();
        // Origin nowego wpisu i przeniesienie snapshotu ToU mają być jedną transakcją: zapis configu pada w środku.
        var failing = new FailingTransactionRepository(context.Instances) { FailConfigWritesFromCall = 1 };
        var installer = CreateInstallerWithoutEpicManager(context, context.IsolatedTool, failing);
        ModPackInstaller.RepairTestHooks.SetRepairTempDirectory(installer, context.EpicSandbox.Work);
        ModPackInstaller.RepairTestHooks.SetIsolatedEpicManagerFactory(
            installer,
            (diagnostics, isolatedConfig, _) => new RepairFakeIsolatedGameInstaller(
                isolatedConfig,
                (version, targetPath) => context.EpicSandbox.SeedIsolatedForInstallAsync(isolatedConfig, version, targetPath)));
        var check = await context.Installer.CheckRepairAsync(
            context.Instance.InstanceId, context.Pack, TestContext.Current.CancellationToken);
        var oldInstanceId = context.Instance.InstanceId;

        var result = await installer.RepairAsync(
            oldInstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        // Transakcja wycofana: żaden config nie trafił w połowie, wpis starego zestawu nadal istnieje z zapisem ToU.
        Assert.False(result.Success);
        Assert.Single(context.Instances.GetConfigs(oldInstanceId), c => c.ConfigName == "saved");
        // Przełączenie wpisu też jest częścią transakcji: nowy wpis nie może zostać odblokowany w połowie.
        var newEntry = context.Instances.GetInstance(result.InstanceId!);
        if (newEntry != null)
        {
            Assert.Equal(ModInstanceOrigins.RepairInProgress, newEntry.Origin);
            Assert.Empty(context.Instances.GetConfigs(newEntry.InstanceId));
        }
        // Nieukończona naprawa jest do ponowienia tym samym przyciskiem.
        var resume = await context.Installer.CheckRepairAsync(
            oldInstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(resume.CanRepair, resume.ErrorCode);
        var retried = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, resume.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);
        Assert.True(retried.Success, retried.ErrorMessage);
        // Po udanym ponowieniu config przechodzi dokładnie raz i nie ma dwóch wpisów zestawu.
        Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
        Assert.Single(context.Instances.GetConfigs(retried.InstanceId!), c => c.ConfigName == "saved");
    }

    [Fact]
    public async Task Repair_RestartWithBlockedEntry_FindsItAndDropsTheStaleOriginal()
    {
        await using var context = await CreateContextAsync();
        var halfBuilt = await CreateHalfBuiltBlockedEntryAsync(context);

        // Restart aplikacji: nowy instalator, to samo repozytorium; pliki półzbudowanego wpisu zostały na dysku.
        var restarted = CreateFreshInstaller(context);
        var check = await restarted.CheckRepairAsync(
            halfBuilt.InstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(check.CanRepair, check.ErrorCode);
        var result = await restarted.RepairAsync(
            halfBuilt.InstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(halfBuilt.InstanceId, result.InstanceId);
        Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
        Assert.Equal(ModInstanceOrigins.SharedPack, context.Instances.GetInstance(halfBuilt.InstanceId)!.Origin);
    }

    [Fact]
    public async Task Repair_FailedBeforeOriginUpdate_RecoversEntryOnRetry()
    {
        await using var context = await CreateContextAsync();
        // Bez managera Epic: start naprawy nie zbliża się do konfiguracji legendary użytkownika.
        // Pierwszy zapis instancji w naprawie to origin „wstrzymany" — baza go nie przyjmuje (crash przed usunięciem).
        var failing = new FailingTransactionRepository(context.Instances) { FailWritesFromCall = 1 };
        var installer = CreateInstallerWithoutEpicManager(context, manager: null, failing);
        ModPackInstaller.RepairTestHooks.SetRepairTempDirectory(installer, context.EpicSandbox.Work);
        var check = await context.Installer.CheckRepairAsync(
            context.Instance.InstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(check.CanRepair, check.ErrorCode);
        var result = await installer.RepairAsync(
            context.Instance.InstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Xunit.Assert.False(result.Success, result.ErrorMessage + " | " + string.Join(" || ", context.Log.Messages));

        // Awaria przed zapisem stanu: nic nie zniknęło, wpis pozostaje normalnym zestawem (nie udaje wstrzymanego),
        // a ponowienie nadal widzi naprawę do wykonania i kończy ją.
        Assert.True(Directory.Exists(context.InstallPath));
        Assert.NotNull(context.Instances.GetInstance(context.Instance.InstanceId));
        var recovered = await context.Installer.CheckRepairAsync(
            context.Instance.InstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(recovered.CanRepair, recovered.ErrorCode);

        var retried = await context.Installer.RepairAsync(
            context.Instance.InstanceId, context.Pack, recovered.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);
        Assert.True(retried.Success, retried.ErrorMessage);
        Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
        Assert.Equal(ModInstanceOrigins.SharedPack, context.Instances.GetInstance(retried.InstanceId!)!.Origin);
    }

    [Fact]
    public async Task Repair_PausedEntryOwnedByAnotherInstance_LeavesOtherInstanceUntouched()
    {
        await using var context = await CreateContextAsync();
        context.FullInstaller.FailuresRemaining = 1;
        var check = await GetRepairCheckAsync(context);
        var oldInstanceId = context.Instance.InstanceId;
        await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);
        Assert.Equal(ModInstanceOrigins.RepairInProgress, context.Instances.GetInstance(oldInstanceId)!.Origin);

        // Folder przejęty przez inny zestaw (np. dane użytkownika): naprawa nie usunie cudzych plików.
        var foreign = await CreateForeignFolderAsync(context);
        // Stary folder oryginału zmienił właściciela (mapa wskazuje obcy zestaw).
        Directory.CreateDirectory(context.InstallPath);
        await InstallationMapManager.SaveInstallationMapAsync(context.InstallPath, new InstallationMap
        {
            Version = "2.0",
            InstanceId = foreign.InstanceId,
            DisplayName = foreign.DisplayName,
            Origin = foreign.Origin
        });
        await File.WriteAllTextAsync(
            Path.Combine(context.InstallPath, "keep-foreign.txt"), "keep", TestContext.Current.CancellationToken);

        var retried = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(retried.Success);
        Assert.Equal("mod_pack_repair_map_mismatch", retried.ErrorMessage);
        // Cudze pliki i wpis nietknięte; wstrzymany wpis czeka dalej na swoją kolej.
        Assert.NotNull(context.Instances.GetInstance(foreign.InstanceId));
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "keep-foreign.txt")));
        Assert.Equal(ModInstanceOrigins.RepairInProgress, context.Instances.GetInstance(oldInstanceId)?.Origin);
    }

    [Fact]
    public async Task CheckRepair_CustomFullPack_RemembersCustomFullOrigin()
    {
        await using var context = await CreateContextAsync();

        // Zestaw z własnym modem głównym paczki: dokładna wersja i wersja gry biorą się z artefaktu paczki.
        var pack = context.Pack;
        pack.FullMod = null;
        pack.CustomFullMod = new ModPackCustomArtifact
        {
            ArtifactId = "full-1",
            SourceKind = "uploaded_full",
            ModType = "full",
            FileName = "mira-full.zip",
            DisplayName = "Town of Us Mira",
            Version = "1.7.3",
            AmongVersion = "2026.8.18",
            Status = "clean",
            DownloadUrl = "https://api.example.test/v2/modpacks/TEST-MIRA-REPAIR/full"
        };
        var instance = context.Instances.GetInstance(context.Instance.InstanceId)!;
        instance.BaseModId = 0;
        instance.BaseModName = "Town of Us Mira";
        instance.Origin = ModInstanceOrigins.SharedPackCustomFull;
        context.Instances.UpdateInstance(instance);

        var check = await context.Installer.CheckRepairAsync(
            context.Instance.InstanceId, pack, TestContext.Current.CancellationToken);
        Assert.True(check.CanRepair, check.ErrorCode);

        var result = await context.Installer.RepairAsync(
            context.Instance.InstanceId, pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        var rebuilt = context.Instances.GetInstance(result.InstanceId!)!;
        Assert.Equal(ModInstanceOrigins.SharedPackCustomFull, rebuilt.Origin);
        Assert.Contains(rebuilt.Origin, context.Instances.GetPackInstances().Select(i => i.Origin));
    }

    [Fact]
    public async Task CheckRepair_CustomFullInstanceWithCatalogPack_IsBlocked()
    {
        await using var context = await CreateContextAsync();
        // Wpis z własnym modem głównym paczki nie może zostać „naprawiony" paczką o innym kształcie.
        var instance = context.Instances.GetInstance(context.Instance.InstanceId)!;
        instance.RepairPausedOrigin = ModInstanceOrigins.SharedPackCustomFull;
        instance.Origin = ModInstanceOrigins.RepairInProgress;
        context.Instances.UpdateInstance(instance);

        var check = await GetRepairCheckAsync(context);

        Assert.False(check.CanRepair);
        Assert.Equal("mod_pack_repair_pack_mismatch", check.ErrorCode);
    }

    [Theory]
    [InlineData("../cache/2345678901")]
    [InlineData("../../evil")]
    [InlineData(@"C:\evil")]
    [InlineData("2026-8-18-extra")]
    [InlineData("prefix-2026-8-18")]
    [InlineData("2026-0-18")]
    [InlineData("2030-1-1/../../../outside")]
    [InlineData("latest")]
    [InlineData("")]
    [InlineData("20260818")]
    [InlineData("2026--8--18")]
    [InlineData("2026-8-18..")]
    public async Task CheckRepair_NonExactGameVersion_IsBlockedForEveryPlatform(string amongVersion)
    {
        // Ta sama walidacja poza Epic: wersja trafia do zapisu wpisu i do porównania po naprawie, więc zgadywanie
        // jej byłoby fałszywym potwierdzeniem. Źródłem są dane katalogu (releases) dla pinu paczki.
        await using var context = await CreateContextAsync();
        var catalog = context.ConfigService.LoadConfig().First(c => c.Id == 13);
        catalog.AvailableReleases = [new ModRelease { Version = "1.7.3", AmongVersion = amongVersion }];
        context.ConfigService.SaveConfig(context.ConfigService.LoadConfig());

        var check = await context.Installer.CheckRepairAsync(
            context.Instance.InstanceId, context.Pack, TestContext.Current.CancellationToken);

        Assert.False(check.CanRepair);
        Assert.Null(check.CheckToken);
        Assert.Equal("mod_pack_full_mod_among_version_unresolved", check.ErrorCode);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
    }

    [Theory]
    [InlineData("../cache/2345678901")]
    [InlineData("../../evil")]
    [InlineData(@"C:\evil")]
    [InlineData("2026-8-18-extra")]
    [InlineData("prefix-2026-8-18")]
    [InlineData("2026-0-18")]
    [InlineData("")]
    [InlineData("20260818")]
    [InlineData("2026--8--18")]
    [InlineData("2026-8-18..")]
    public async Task CheckRepair_EpicUnsafeCustomAmongVersion_IsBlockedBeforeAnyWrite(string amongVersion)
    {
        // Epic: wersja z artefaktu paczki staje się opcjonalnym elementem i celuje w nazwę pliku manifestu.
        await using var context = await CreateContextAsync("epic");
        var pack = context.Pack;
        pack.FullMod = null;
        pack.CustomFullMod = new ModPackCustomArtifact
        {
            ArtifactId = "full-1",
            SourceKind = "uploaded_full",
            ModType = "full",
            FileName = "mira-full.zip",
            DisplayName = "Town of Us Mira",
            Version = "1.7.3",
            AmongVersion = amongVersion,
            Status = "clean",
            DownloadUrl = "https://api.example.test/v2/modpacks/TEST-MIRA-REPAIR/full"
        };
        var instance = context.Instances.GetInstance(context.Instance.InstanceId)!;
        instance.BaseModId = 0;
        instance.Origin = ModInstanceOrigins.SharedPackCustomFull;
        context.Instances.UpdateInstance(instance);

        var check = await context.Installer.CheckRepairAsync(
            context.Instance.InstanceId, pack, TestContext.Current.CancellationToken);

        // Wersja nie jest dokładną datą: nikt jej nie zgaduje, a nazwa pliku manifestu nigdy jej nie dostaje.
        // Produkcja odrzuca surowy artefakt w ścisłym budowaniu configu i zgłasza brak wersji (fail-closed).
        Assert.False(check.CanRepair);
        Assert.Null(check.CheckToken);
        Assert.Equal("custom_full_among_version_missing", check.ErrorCode);
        Assert.Empty(context.EpicRunner.Commands);
        Assert.Equal(0, context.FullInstaller.InstallCallCount);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
    }

    [Fact]
    public async Task CheckRepair_EpicCustomAmongVersion_TraversalNeverReachesManifestFile()
    {
        await using var context = await CreateContextAsync("epic");
        var pack = context.Pack;
        pack.FullMod = null;
        pack.CustomFullMod = new ModPackCustomArtifact
        {
            ArtifactId = "full-1",
            SourceKind = "uploaded_full",
            ModType = "full",
            FileName = "mira-full.zip",
            DisplayName = "Town of Us Mira",
            Version = "1.7.3",
            AmongVersion = "2030-1-1/../../../outside",
            Status = "clean",
            DownloadUrl = "https://api.example.test/v2/modpacks/TEST-MIRA-REPAIR/full"
        };
        var instance = context.Instances.GetInstance(context.Instance.InstanceId)!;
        instance.BaseModId = 0;
        instance.Origin = ModInstanceOrigins.SharedPackCustomFull;
        context.Instances.UpdateInstance(instance);

        var check = await context.Installer.CheckRepairAsync(
            context.Instance.InstanceId, pack, TestContext.Current.CancellationToken);

        Assert.False(check.CanRepair);
        Assert.Empty(context.EpicRunner.Commands);
        var manifestRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.SandboxManifestDirectory));
        var manifestParent = Path.TrimEndingDirectorySeparator(Directory.GetParent(manifestRoot)!.FullName);
        Assert.False(File.Exists(Path.Combine(manifestParent, "outside.manifest")));
    }

    [Theory]
    [InlineData("20260818")]
    [InlineData("2026--8--18")]
    [InlineData("2026-8-18..")]
    [InlineData(" 2026-8-18")]
    public async Task CheckRepair_RawValuesThatNormalize_AreBlockedBeforeAnyWrite(string rawAmongVersion)
    {
        // Naprawa sprawdza surowe dane paczki przy granicy: scalanie `20260818` / `2026--8--18` / `2026-8-18..` w datę
        // zgadywałoby wersję gry, a odstająca spacja przechodziłaby normalizację. Wpis zgodny co do wersji z formą
        // znormalizowaną nie może tego gdzieś po drodze ominąć. Źródłem jest katalog (releases).
        await using var context = await CreateContextAsync();
        context.Instance.AmongVersion = "2026-8-18";
        var catalog = context.ConfigService.LoadConfig().First(c => c.Id == 13);
        catalog.AvailableReleases = [new ModRelease { Version = "1.7.3", AmongVersion = rawAmongVersion }];
        context.ConfigService.SaveConfig(context.ConfigService.LoadConfig());

        var check = await context.Installer.CheckRepairAsync(
            context.Instance.InstanceId, context.Pack, TestContext.Current.CancellationToken);

        Assert.False(check.CanRepair);
        Assert.Null(check.CheckToken);
        Assert.Equal("mod_pack_full_mod_among_version_unresolved", check.ErrorCode);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
    }

    [Theory]
    [InlineData("2026-8-18", "2026-8-18")]
    [InlineData("2026.08.18", "2026-8-18")]
    [InlineData("2026-08-18", "2026-8-18")]
    public async Task CheckRepair_ExactRawGameVersion_OffersRepairWithNormalizedValue(
        string rawAmongVersion, string expectedRequired)
    {
        // Dokładna data w dowolnym z dwóch dopuszczonych zapisów przechodzi i trafia do wpisu/pary w postaci R-M-D.
        // Źródłem jest katalog (releases) dla pinu paczki.
        await using var context = await CreateContextAsync();
        var catalog = context.ConfigService.LoadConfig().First(c => c.Id == 13);
        catalog.AvailableReleases = [new ModRelease { Version = "1.7.3", AmongVersion = rawAmongVersion }];
        context.ConfigService.SaveConfig(context.ConfigService.LoadConfig());

        var check = await context.Installer.CheckRepairAsync(
            context.Instance.InstanceId, context.Pack, TestContext.Current.CancellationToken);

        Assert.True(check.CanRepair, check.ErrorCode);
        Assert.NotNull(check.CheckToken);
        Assert.Equal(expectedRequired, check.RequiredAmongVersion);
    }

    [Theory]
    [InlineData("20260818")]
    [InlineData("2026--8--18")]
    [InlineData("2026-8-18..")]
    public async Task InstallPack_AsNewInstance_RawGameVersion_StillNormalizesLikeBefore(string rawAmongVersion)
    {
        // Zwykła instalacja (nie naprawa): katalog daje AmongVersion przez normalizację jak dotąd — bez zmian.
        var catalogMod = new ModConfiguration
        {
            Id = 23,
            ModName = "Town of Us Mira",
            ModType = "full",
            ModVersion = "1.7.9-beta2",
            AmongVersion = "2026-9-29",
            AvailableReleases =
            [
                new ModRelease { Version = "1.7.3", AmongVersion = rawAmongVersion }
            ]
        };
        var context = await CreateVersionResolutionInstallerAsync(catalogMod);
        await using var db = context.Database;
        var pack = new ModPack
        {
            PackCode = "TEST-MIRA-RAW",
            FullMod = new ModPackFullMod { Id = 23, Version = "1.7.3" }
        };

        var result = await context.Installer.InstallPackAsync(
            pack, "steam", ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal("2026-8-18", context.FullInstaller.LastMod!.AmongVersion);
    }

    [Theory]
    [InlineData("2026-8-18")]
    [InlineData("2026.8.18")]
    [InlineData("2026-08-18")]
    public async Task CheckRepair_CatalogRawExactAmongVersion_OffersRepairForEveryPlatform(string rawAmongVersion)
    {
        // Katalog (current + releases) niesie dokładną datę w jednym zapisie: naprawa działa na Steam i Epic bez
        // zmian; wymagana wartość to znormalizowana data, a źródłem jest surowa wartość tuż przed normalizacją.
        const string expectedNormalized = "2026-8-18";
        await using var steam = await CreateContextAsync();
        var steamCatalog = steam.ConfigService.LoadConfig().First(c => c.Id == 13);
        steamCatalog.AvailableReleases = [new ModRelease { Version = "1.7.3", AmongVersion = rawAmongVersion }];
        steam.ConfigService.SaveConfig(steam.ConfigService.LoadConfig());
        var steamCheck = await GetRepairCheckAsync(steam);
        Assert.True(steamCheck.CanRepair, steamCheck.ErrorCode);
        Assert.Equal(expectedNormalized, steamCheck.RequiredAmongVersion);
        Assert.NotNull(steamCheck.CheckToken);

        await using var epic = await CreateContextAsync("epic");
        var epicCatalog = epic.ConfigService.LoadConfig().First(c => c.Id == 13);
        epicCatalog.AvailableReleases = [new ModRelease { Version = "1.7.3", AmongVersion = rawAmongVersion }];
        epic.ConfigService.SaveConfig(epic.ConfigService.LoadConfig());
        var epicCheck = await GetRepairCheckAsync(epic);
        Assert.True(epicCheck.CanRepair, epicCheck.ErrorCode);
        Assert.Equal(expectedNormalized, epicCheck.RequiredAmongVersion);
        Assert.NotNull(epicCheck.CheckToken);
    }

    [Theory]
    [InlineData(" 2026-8-18")]
    [InlineData("2026-8-18 ")]
    [InlineData("2026-8-18-extra")]
    [InlineData("20260818")]
    public async Task CheckRepair_CatalogRawOutlyingAmongVersion_IsBlockedForEveryPlatform(string rawAmongVersion)
    {
        // Surowe odchylenie (spacja / wariant, który normalizacja by skleiła / nie-data) tuż przed normalizacją
        // nie może zostać zgadnięte. Wykrycie zależy wyłącznie od wersji katalogu, nie od platformy.
        await using var steam = await CreateContextAsync();
        var steamCatalog = steam.ConfigService.LoadConfig().First(c => c.Id == 13);
        steamCatalog.AvailableReleases = [new ModRelease { Version = "1.7.3", AmongVersion = rawAmongVersion }];
        steam.ConfigService.SaveConfig(steam.ConfigService.LoadConfig());
        var steamCheck = await GetRepairCheckAsync(steam);
        Assert.False(steamCheck.CanRepair);
        Assert.Null(steamCheck.CheckToken);
        Assert.Equal("mod_pack_full_mod_among_version_unresolved", steamCheck.ErrorCode);
        Assert.True(File.Exists(Path.Combine(steam.InstallPath, "old-only.txt")));

        await using var epic = await CreateContextAsync("epic");
        var epicCatalog = epic.ConfigService.LoadConfig().First(c => c.Id == 13);
        epicCatalog.AvailableReleases = [new ModRelease { Version = "1.7.3", AmongVersion = rawAmongVersion }];
        epic.ConfigService.SaveConfig(epic.ConfigService.LoadConfig());
        var epicCheck = await GetRepairCheckAsync(epic);
        Assert.False(epicCheck.CanRepair);
        Assert.Null(epicCheck.CheckToken);
        Assert.Equal("mod_pack_full_mod_among_version_unresolved", epicCheck.ErrorCode);
        Assert.Empty(epic.EpicRunner.Commands);
    }

    [Theory]
    [InlineData(" 2026-8-18")]
    [InlineData("2026-8-18-extra")]
    [InlineData("20260818")]
    public async Task CheckRepair_CatalogInvalidWithValidHistory_DoesNotFallBackToHistory(string badCatalogValue)
    {
        // Katalog ma wartość dla pinu, ale nieścisłą. Historia z poprawną datą nie może jej przykryć: naprawa
        // instalowałaby wersję, której katalog nie wskazuje — błąd przed jakimkolwiek zapisem.
        await using var context = await CreateContextAsync();
        var catalog = context.ConfigService.LoadConfig().First(c => c.Id == 13);
        catalog.AvailableReleases = [new ModRelease { Version = "1.7.3", AmongVersion = badCatalogValue }];
        context.ConfigService.SaveConfig(context.ConfigService.LoadConfig());
        context.Api!.Setup(x => x.GetCatalogVersionsAsync(
                It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogVersionsDto>
            {
                StatusCode = 200,
                Data = new CatalogVersionsDto
                {
                    Versions =
                    [
                        new CatalogVersionEntryDto { VersionId = 500, Version = "1.7.3", AmongVersion = "2026-8-18" }
                    ]
                }
            });
        context.VersionService.ClearCache(13);

        var check = await GetRepairCheckAsync(context);

        Assert.False(check.CanRepair);
        Assert.Null(check.CheckToken);
        Assert.Equal("mod_pack_full_mod_among_version_unresolved", check.ErrorCode);
        // Historia nie jest nawet pytana: obecny, ale wadliwy katalog kończy sprawdzanie.
        context.Api.Verify(x => x.GetCatalogVersionsAsync(
            It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
    }

    [Fact]
    public async Task CheckRepair_CatalogConflictWithValidHistory_DoesNotFallBackToHistory()
    {
        // Ten sam pin w katalogu ma dwie różne dokładne daty: sprzeczne źródło, więc poprawna historia nie może
        // rozstrzygnąć za nie. Fail-closed zamiast wyboru jednej z wartości.
        await using var context = await CreateContextAsync();
        var catalog = context.ConfigService.LoadConfig().First(c => c.Id == 13);
        catalog.AvailableReleases =
        [
            new ModRelease { Version = "1.7.3", AmongVersion = "2026-8-18" },
            new ModRelease { Version = "1.7.3", AmongVersion = "2026-8-19" }
        ];
        context.ConfigService.SaveConfig(context.ConfigService.LoadConfig());
        context.Api!.Setup(x => x.GetCatalogVersionsAsync(
                It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogVersionsDto>
            {
                StatusCode = 200,
                Data = new CatalogVersionsDto
                {
                    Versions =
                    [
                        new CatalogVersionEntryDto { VersionId = 500, Version = "1.7.3", AmongVersion = "2026-8-18" }
                    ]
                }
            });
        context.VersionService.ClearCache(13);

        var check = await GetRepairCheckAsync(context);

        Assert.False(check.CanRepair);
        Assert.Null(check.CheckToken);
        Assert.Equal("mod_pack_full_mod_among_version_unresolved", check.ErrorCode);
        context.Api.Verify(x => x.GetCatalogVersionsAsync(
            It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
    }

    [Theory]
    [InlineData("2026-8-18")]
    [InlineData("2026.8.18")]
    public async Task CheckRepair_HistoryRawExactAmongVersion_ResolvesWhenCatalogHasNoRelease(
        string rawHistoryAmongVersion)
    {
        // Katalog bez wydania dla pinu (legacy): jednoznaczna historia daje wersję gry; surowa wartość historii
        // przechodzi walidację dokładnej daty.
        await using var context = await CreateContextAsync();
        ClearCatalogReleaseForPin(context);
        context.Api!.Setup(x => x.GetCatalogVersionsAsync(
                It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogVersionsDto>
            {
                StatusCode = 200,
                Data = new CatalogVersionsDto
                {
                    Versions =
                    [
                        new CatalogVersionEntryDto
                        {
                            VersionId = 500,
                            Version = "1.7.3",
                            AmongVersion = rawHistoryAmongVersion
                        }
                    ]
                }
            });
        context.VersionService.ClearCache(13);

        var check = await GetRepairCheckAsync(context);

        Assert.True(check.CanRepair, check.ErrorCode);
        Assert.Equal("2026-8-18", check.RequiredAmongVersion);
        Assert.NotNull(check.CheckToken);
    }

    [Theory]
    [InlineData(" 2026-8-18")]
    [InlineData("2026-8-18 ")]
    [InlineData("20260818")]
    public async Task CheckRepair_HistoryRawOutlyingAmongVersion_IsBlocked(string rawHistoryAmongVersion)
    {
        // Historia z odstającą spacją albo nie-datą również nie ufa zgadywaniu: fail-closed przed jakimkolwiek zapisem.
        await using var context = await CreateContextAsync();
        ClearCatalogReleaseForPin(context);
        context.Api!.Setup(x => x.GetCatalogVersionsAsync(
                It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogVersionsDto>
            {
                StatusCode = 200,
                Data = new CatalogVersionsDto
                {
                    Versions =
                    [
                        new CatalogVersionEntryDto
                        {
                            VersionId = 500,
                            Version = "1.7.3",
                            AmongVersion = rawHistoryAmongVersion
                        }
                    ]
                }
            });
        context.VersionService.ClearCache(13);

        var check = await GetRepairCheckAsync(context);

        Assert.False(check.CanRepair);
        Assert.Null(check.CheckToken);
        Assert.Equal("mod_pack_full_mod_among_version_unresolved", check.ErrorCode);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
    }

    [Theory]
    [InlineData("2026-8-18")]
    [InlineData("2026.8.18")]
    public async Task CheckRepair_HistoryRawAmbiguousAmongVersions_IsBlocked(string firstAmongVersion)
    {
        // Dwa różne warianty tej samej wersji w historii (normalizacja złączyłaby je w jedną datę): naprawa tego nie
        // zgaduje, bo surowe źródła nie są jednoznaczne.
        await using var context = await CreateContextAsync();
        ClearCatalogReleaseForPin(context);
        context.Api!.Setup(x => x.GetCatalogVersionsAsync(
                It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogVersionsDto>
            {
                StatusCode = 200,
                Data = new CatalogVersionsDto
                {
                    Versions =
                    [
                        new CatalogVersionEntryDto { VersionId = 501, Version = "1.7.3", AmongVersion = firstAmongVersion },
                        new CatalogVersionEntryDto { VersionId = 502, Version = "1.7.3", AmongVersion = "2026-8-19" }
                    ]
                }
            });
        context.VersionService.ClearCache(13);

        var check = await GetRepairCheckAsync(context);

        Assert.False(check.CanRepair);
        Assert.Equal("mod_pack_full_mod_among_version_unresolved", check.ErrorCode);
    }

    [Theory]
    [InlineData("2026-8-18")]
    [InlineData("2026.8.18")]
    public async Task CheckRepair_CustomFullMetadataRawExactAmongVersion_OffersRepairForEveryPlatform(
        string metadataAmongVersion)
    {
        // Własny mod główny bez AmongVersion w artefakcie: naprawa bierze surową wartość z metadata paczki (bez Trim)
        // i przyjmuje dokładną datę na Steam i Epic.
        await using var steam = await CreateContextAsync();
        await SetupCustomFullFromMetadataAsync(steam, metadataAmongVersion);
        var steamCheck = await GetRepairCheckAsync(steam);
        Assert.True(steamCheck.CanRepair, steamCheck.ErrorCode);
        Assert.Equal("2026-8-18", steamCheck.RequiredAmongVersion);

        await using var epic = await CreateContextAsync("epic");
        await SetupCustomFullFromMetadataAsync(epic, metadataAmongVersion);
        var epicCheck = await GetRepairCheckAsync(epic);
        Assert.True(epicCheck.CanRepair, epicCheck.ErrorCode);
        Assert.Equal("2026-8-18", epicCheck.RequiredAmongVersion);
    }

    [Theory]
    [InlineData(" 2026-8-18")]
    [InlineData("2026-8-18 ")]
    [InlineData("20260818")]
    [InlineData("2026-8-18-extra")]
    public async Task CheckRepair_CustomFullMetadataSloppyWhitespace_IsBlockedForEveryPlatform(string metadataAmongVersion)
    {
        // Metadata przycinająca spacje ukrywałaby odstającą wartość; naprawa czyta surowe metadata i odrzuca ją,
        // zanim cokolwiek zostanie zapisane (także dla Epic, gdzie wartość trafia do nazwy manifestu).
        await using var steam = await CreateContextAsync();
        await SetupCustomFullFromMetadataAsync(steam, metadataAmongVersion);
        var steamCheck = await GetRepairCheckAsync(steam);
        Assert.False(steamCheck.CanRepair);
        Assert.Null(steamCheck.CheckToken);
        Assert.Equal("custom_full_among_version_missing", steamCheck.ErrorCode);
        Assert.True(File.Exists(Path.Combine(steam.InstallPath, "old-only.txt")));

        await using var epic = await CreateContextAsync("epic");
        await SetupCustomFullFromMetadataAsync(epic, metadataAmongVersion);
        var epicCheck = await GetRepairCheckAsync(epic);
        Assert.False(epicCheck.CanRepair);
        Assert.Null(epicCheck.CheckToken);
        Assert.Equal("custom_full_among_version_missing", epicCheck.ErrorCode);
        Assert.Empty(epic.EpicRunner.Commands);
    }

    [Fact]
    public async Task CheckRepair_CustomFullArtifactRawWhitespace_IsBlocked()
    {
        // Odstająca spacja w AmongVersion artefaktu też jest odrzucana (nie jest przycinana) — niezależnie od platformy.
        await using var context = await CreateContextAsync();
        var pack = context.Pack;
        pack.FullMod = null;
        pack.CustomFullMod = new ModPackCustomArtifact
        {
            ArtifactId = "full-1",
            SourceKind = "uploaded_full",
            ModType = "full",
            FileName = "mira-full.zip",
            DisplayName = "Town of Us Mira",
            Version = "1.7.3",
            AmongVersion = " 2026-8-18",
            Status = "clean",
            DownloadUrl = "https://api.example.test/v2/modpacks/TEST-MIRA-REPAIR/full"
        };
        var instance = context.Instances.GetInstance(context.Instance.InstanceId)!;
        instance.BaseModId = 0;
        instance.Origin = ModInstanceOrigins.SharedPackCustomFull;
        context.Instances.UpdateInstance(instance);

        var check = await context.Installer.CheckRepairAsync(
            context.Instance.InstanceId, pack, TestContext.Current.CancellationToken);

        Assert.False(check.CanRepair);
        Assert.Null(check.CheckToken);
        Assert.Equal("custom_full_among_version_missing", check.ErrorCode);
    }

    /// <summary>Własny mod główny bez AmongVersion w artefakcie; wersja gry wyłącznie z metadata paczki.</summary>
    private static Task SetupCustomFullFromMetadataAsync(RepairTestContext context, string metadataAmongVersion)
    {
        var pack = context.Pack;
        pack.FullMod = null;
        pack.CustomFullMod = new ModPackCustomArtifact
        {
            ArtifactId = "full-1",
            SourceKind = "uploaded_full",
            ModType = "full",
            FileName = "mira-full.zip",
            DisplayName = "Town of Us Mira",
            Version = "1.7.3",
            AmongVersion = null,
            Status = "clean",
            DownloadUrl = "https://api.example.test/v2/modpacks/TEST-MIRA-REPAIR/full"
        };
        pack.Metadata = JsonDocument.Parse(
            "{\"amongVersion\":\"" + metadataAmongVersion.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"}").RootElement.Clone();
        var instance = context.Instances.GetInstance(context.Instance.InstanceId)!;
        instance.BaseModId = 0;
        instance.BaseModName = "Town of Us Mira";
        instance.Origin = ModInstanceOrigins.SharedPackCustomFull;
        context.Instances.UpdateInstance(instance);
        return Task.CompletedTask;
    }

    /// <summary>
    /// Instalator rozstrzygania wersji jak produkcja, ale z fakeiem pełnego moda tej klasy: źródłem pinu jest
    /// katalog SQLite (releases/current) albo mock historii. Żadnej instalacji gry, sieci ani prawdziwego legendary.
    /// </summary>
    private async Task<VersionResolveContext> CreateVersionResolutionInstallerAsync(ModConfiguration catalogMod)
    {
        var root = Path.Combine(_tempRoot, "library");
        Directory.CreateDirectory(root);
        PathSettings.SetCustomPath(root);
        var db = new DatabaseService(Path.Combine(root, Guid.NewGuid().ToString("N"), "susmodder.db"));
        await db.InitializeAsync();

        var api = new Mock<ISUSModderApiClient>();
        api.Setup(x => x.GetCatalogVersionsAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogVersionsDto>
            {
                StatusCode = 200,
                Data = new CatalogVersionsDto { Versions = [] }
            });
        var modRepo = new ModRepository(db, api.Object);
        ConfigManager.SetRepository(modRepo);
        modRepo.SaveAllMods([catalogMod]);
        var configService = new ConfigService();

        var instances = new TrackingInstanceRepository(new ModInstanceRepository(db));
        var fullInstaller = new RepairFakeFullModInstaller();
        var instanceInstaller = new ModInstanceInstaller(instances, fullInstaller, new RepairFakeDllInstaller());
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Configuration:ApiV2BaseUrl"] = "https://api.example.test/v2"
            })
            .Build();
        var log = new TestDiagnosticsOutput();
        var versionService = new ModVersionService(log, api.Object);
        versionService.ClearCache(catalogMod.Id);
        var installer = new ModPackInstaller(
            configuration,
            configService,
            new DllModificationService(configService, log),
            log,
            instanceInstaller,
            instances,
            versionService);
        return new VersionResolveContext(db, configService, fullInstaller, installer);
    }

    private sealed record VersionResolveContext(
        DatabaseService Database,
        ConfigService ConfigService,
        RepairFakeFullModInstaller FullInstaller,
        ModPackInstaller Installer);

    [Fact]
    public async Task Repair_DoesNotReadOrWriteGlobalTou_EvenWhenPackHasTouConfig()
    {
        await using var context = await CreateContextAsync();
        context.Pack.TouConfig = JsonDocument.Parse("{\"roles\":2}").RootElement.Clone();
        // Profil jest podstawiony na sandbox w konstruktorze: ścieżka ToU leży w katalogu testu, ale test i tak
        // sprawdza, że naprawa w ogóle jej nie dotyka (osobne CLI/inny proces mogłyby mieć inny profil).
        var globalPath = ModInstanceTouConfigService.GetGlobalTouSettingsPath();
        AssertSandboxTouPath(context, globalPath);

        // Stan symulowanego „globalnego” configu ustawiamy jawnie w sandboxie (nie w profilu użytkownika).
        Directory.CreateDirectory(Path.GetDirectoryName(globalPath)!);
        var original = System.Text.Encoding.UTF8.GetBytes("{\"roles\":77}");
        File.WriteAllBytes(globalPath, original);

        var check = await GetRepairCheckAsync(context);
        var result = await context.Installer.RepairAsync(
            context.Instance.InstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        // Config zestawu zapisany w bazie jako snapshot ToU…
        Assert.Contains(
            context.Instances.GetConfigs(result.InstanceId!),
            c => c.ConfigType == ModInstanceTouConfigService.ConfigType && c.ConfigJson == "{\"roles\":2}");
        // …a globalny plik ToU gry został nietknięty (naprawa nie nadpisuje ustawień użytkownika).
        Assert.Equal(original, File.ReadAllBytes(globalPath));
    }

    [Fact]
    public async Task Repair_SnapshotReplaceFails_KeepsPreviousSnapshotAndFailsRetriable()
    {
        await using var context = await CreateContextAsync();
        context.Pack.TouConfig = JsonDocument.Parse("{\"roles\":2}").RootElement.Clone();
        var failing = new FailingTransactionRepository(context.Instances) { FailConfigWritesFromCall = 1 };
        var installer = CreateInstallerWithoutEpicManager(context, context.IsolatedTool, failing);
        ModPackInstaller.RepairTestHooks.SetRepairTempDirectory(installer, context.EpicSandbox.Work);
        var check = await context.Installer.CheckRepairAsync(
            context.Instance.InstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(check.CanRepair, check.ErrorCode);

        var result = await installer.RepairAsync(
            context.Instance.InstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success, result.ErrorMessage);
        // Transakcja końcowa wycofana: poprzedni snapshot zostaje w jednym egzemplarzu (nie ginie, nie dubluje).
        // Stary wstrzymany wpis nie istnieje (naprawa od nowa), więc snapshot sprawdzamy na jedynym wpisie.
        var only = Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
        Assert.Single(context.Instances.GetConfigs(only.InstanceId), c => c.ConfigName == "saved");
    }

    [Fact]
    public async Task Repair_SnapshotWriteFails_KeepsOldPausedSnapshot()
    {
        await using var context = await CreateContextAsync();
        context.Pack.TouConfig = JsonDocument.Parse("{\"roles\":2}").RootElement.Clone();
        // Poprzednia próba jest wstrzymana i ma już własny snapshot — ten nie może zostać podmieniony przy porażce.
        var paused = context.Instance;
        paused.Origin = ModInstanceOrigins.RepairInProgress;
        paused.RepairPausedOrigin = ModInstanceOrigins.SharedPack;
        context.Instances.UpdateInstance(paused);

        var failing = new FailingTransactionRepository(context.Instances) { FailConfigWritesFromCall = 1 };
        var installer = CreateInstallerWithoutEpicManager(context, context.IsolatedTool, failing);
        ModPackInstaller.RepairTestHooks.SetRepairTempDirectory(installer, context.EpicSandbox.Work);
        var check = await installer.CheckRepairAsync(
            context.Instance.InstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(check.CanRepair, check.ErrorCode);

        var result = await installer.RepairAsync(
            context.Instance.InstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success, result.ErrorMessage);
        // Porażka po weryfikacji (w zapisie snapshota) nie podmienia snapshotu starej, wstrzymanej instancji.
        Assert.Single(context.Instances.GetConfigs(paused.InstanceId), c => c.ConfigName == "saved");
        Assert.DoesNotContain(
            context.Instances.GetConfigs(paused.InstanceId),
            c => c.ConfigJson.Contains("roles", StringComparison.Ordinal) && c.ConfigJson.Contains('2'));
    }

    [Fact]
    public async Task Repair_DllFailure_DoesNotTouchGlobalTouOrPreviousSnapshot()
    {
        await using var context = await CreateContextAsync();
        context.Pack.TouConfig = JsonDocument.Parse("{\"roles\":2}").RootElement.Clone();
        var globalPath = ModInstanceTouConfigService.GetGlobalTouSettingsPath();
        AssertSandboxTouPath(context, globalPath);
        Directory.CreateDirectory(Path.GetDirectoryName(globalPath)!);
        var original = System.Text.Encoding.UTF8.GetBytes("{\"roles\":77}");
        File.WriteAllBytes(globalPath, original);

        context.DllInstaller.FailuresRemaining = 1;
        var check = await GetRepairCheckAsync(context);

        var failed = await context.Installer.RepairAsync(
            context.Instance.InstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(failed.Success, failed.ErrorMessage);
        // Nieudana próba nie dotyka globalnego pliku ToU gry ani poprzedniego snapshotu.
        Assert.Equal(original, File.ReadAllBytes(globalPath));
        var paused = Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
        Assert.Equal(ModInstanceOrigins.RepairInProgress, paused.Origin);
        Assert.Single(context.Instances.GetConfigs(paused.InstanceId), c => c.ConfigName == "saved");
    }

    [Fact]
    public void IsolatedEpicManager_OnlyExactDateReachesManifestFileName()
    {
        Assert.True(IsolatedEpicVersionManager.TryFormatExactManifestVersion("2026-8-18", out var formatted));
        Assert.Equal("2026.8.18", formatted);
        // Rok, miesiąc i dzień zawsze bez zer wiodących, niezależnie od separatora wejścia.
        Assert.True(IsolatedEpicVersionManager.TryFormatExactManifestVersion("2026.08.18", out var dotted));
        Assert.Equal("2026.8.18", dotted);
        Assert.True(IsolatedEpicVersionManager.TryFormatExactManifestVersion("2026.8.08", out var padded));
        Assert.Equal("2026.8.8", padded);
        Assert.True(IsolatedEpicVersionManager.TryFormatExactManifestVersion("2026-8-18", out var dashed));
        Assert.Equal("2026.8.18", dashed);
        // Realna data: 29 lutego roku przestępnego i dni krótkich miesięcy wchodzą, wszystko poza liczbą dni nie.
        Assert.True(IsolatedEpicVersionManager.TryFormatExactManifestVersion("2024-2-29", out var leap), leap);
        Assert.Equal("2024.2.29", leap);
        Assert.True(IsolatedEpicVersionManager.TryFormatExactManifestVersion("2026-4-30", out var shortMonth), shortMonth);
        Assert.Equal("2026.4.30", shortMonth);
        foreach (var invalidDate in new[] { "2023-2-29", "2026-4-31", "2026-2-30", "2026-00-10", "2026-6-0", "2026-6-00" })
            Assert.False(IsolatedEpicVersionManager.TryFormatExactManifestVersion(invalidDate, out _), invalidDate);

        foreach (var unsafeVersion in new[]
                 {
                     "../cache/2345678901", "2026-8-18/../x", @"C:\evil", "2026-8-18-extra",
                     "prefix-2026-8-18", "20260818", "latest", "", "2026-13-40-1", "2026-0-1",
                     "2026--8--18", "2026.08-18", "2026-8.18", "2026.08.18.1", " 2026-8-18", "2026-8-18 ",
                     "2026-8-18\n", "٢٠٢٦-8-18", "2026-８-18", "＋2026-8-18",
                     // Rok musi mieć dokładnie 4 cyfry: 1–2 (stara reguła) albo 5+ = odmowa.
                     "26-8-18", "202-8-18", "20266-8-18", "02026-8-18"
                 })
        {
            Assert.False(IsolatedEpicVersionManager.TryFormatExactManifestVersion(unsafeVersion, out var rejected));
            Assert.Equal(string.Empty, rejected);
            Assert.DoesNotContain("..", rejected);
            Assert.DoesNotContain('/', rejected);
            Assert.DoesNotContain('\\', rejected);
        }
    }

    [Fact]
    public async Task Repair_CancelledBeforeRemoval_LeavesOriginalUntouched()
    {
        await using var context = await CreateContextAsync();
        var oldInstanceId = context.Instance.InstanceId;
        var check = await GetRepairCheckAsync(context);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, check.CheckToken!, userConsented: true, ct: cts.Token);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_repair_cancelled", result.ErrorMessage);
        Assert.Equal(ModInstanceOrigins.SharedPack, context.Instances.GetInstance(oldInstanceId)!.Origin);
        Assert.Empty(context.DeletedPaths);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
        Assert.Equal(0, context.FullInstaller.InstallCallCount);
    }

    [Fact]
    public async Task Repair_CancelledAfterRemoval_KeepsPausedEntryAndCanRetry()
    {
        await using var context = await CreateContextAsync();
        var oldInstanceId = context.Instance.InstanceId;
        var check = await GetRepairCheckAsync(context);
        using var cts = new CancellationTokenSource();
        var reported = new List<int>();
        var progress = new CallbackProgress<(int percent, string message)>(value =>
        {
            reported.Add(value.percent);
            // Anulowanie po usunięciu starej instalacji (25), a przed pierwszym plikiem nowej instalacji (30).
            if (value.percent == 30)
                cts.Cancel();
        });

        var result = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, check.CheckToken!, userConsented: true, progress, ct: cts.Token);

        // Anulowanie po usunięciu starej instalacji: wpis wstrzymany, pliki starej instalacji zniknęły,
        // a nieukończona nowa instalacja nie została.
        Assert.False(result.Success, string.Join(",", reported) + " | " + result.ErrorMessage);
        Assert.Equal("mod_pack_repair_cancelled", result.ErrorMessage);
        var paused = context.Instances.GetInstance(oldInstanceId);
        Assert.NotNull(paused);
        Assert.Equal(ModInstanceOrigins.RepairInProgress, paused!.Origin);
        Assert.False(Directory.Exists(context.InstallPath));
        Assert.Equal(0, context.FullInstaller.InstallCallCount);
        Assert.DoesNotContain(context.Instances.GetPackInstances(), i => i.SourcePackCode == context.Pack.PackCode);
        Assert.DoesNotContain(context.Instances.GetAllInstances(), i => i.InstanceId == oldInstanceId);
        Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());

        var resume = await context.Installer.CheckRepairAsync(
            oldInstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(resume.CanRepair, resume.ErrorCode);
        var retried = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, resume.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);
        Assert.True(retried.Success, retried.ErrorMessage);
        // Ponowienie dokańcza ten sam wstrzymany wpis — bez drugiego wpisu ani osieroconej „naprawy".
        Assert.Equal(oldInstanceId, retried.InstanceId);
        Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
        Assert.Single(context.Instances.GetAllInstances());
    }

    [Fact]
    public async Task Repair_FilesLockedDuringRemoval_KeepsPausedEntryAndCanRetry()
    {
        await using var context = await CreateContextAsync();
        var oldInstanceId = context.Instance.InstanceId;
        var check = await GetRepairCheckAsync(context);

        // Uruchomiona gra trzyma plik zestawu: usunięcie folderu kończy się częściowym błędem.
        using var locked = new FileStream(
            Path.Combine(context.InstallPath, "old-only.txt"), FileMode.Open, FileAccess.Read, FileShare.None);
        var failed = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(failed.Success, failed.ErrorMessage);
        // Wpis zostaje widoczny i wstrzymany — ponowienie ma co pokazać i co dokończyć.
        var paused = context.Instances.GetInstance(oldInstanceId);
        Assert.NotNull(paused);
        Assert.Equal(ModInstanceOrigins.RepairInProgress, paused!.Origin);
        Assert.True(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
        Assert.Equal(0, context.FullInstaller.InstallCallCount);

        locked.Dispose();
        var resume = await context.Installer.CheckRepairAsync(
            oldInstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(resume.CanRepair, resume.ErrorCode + " | first=" + failed.ErrorMessage);
        var retried = await context.Installer.RepairAsync(
            oldInstanceId, context.Pack, resume.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);
        Assert.True(retried.Success, retried.ErrorMessage);
        Assert.False(context.FullInstaller.OldOnlyFileExistedAtInstall);
        Assert.False(File.Exists(Path.Combine(context.InstallPath, "old-only.txt")));
        Assert.Single(context.Instances.GetAllInstancesIncludingRepairing());
    }

    /// <summary>Instalator bez managera Epic (lub z wstrzykniętym) — produkcja aplikacji nie przekazuje managera.</summary>
    private static ModPackInstaller CreateInstallerWithoutEpicManager(
        RepairTestContext context,
        EpicVersionManager? manager,
        IModInstanceRepository? instances = null)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Configuration:ApiV2BaseUrl"] = "https://api.example.test/v2"
            })
            .Build();
        return new ModPackInstaller(
            configuration,
            new ConfigService(),
            new DllModificationService(new ConfigService(), context.Log, context.HttpClient!),
            context.Log,
            context.InstanceInstaller,
            instances ?? context.Instances,
            context.VersionService,
            manager,
            context.HttpClient,
            context.EpicRunner.RunAsync);
    }

    private static ModPackInstaller CreateInstallerWithUserConfig(
        RepairTestContext context,
        string userConfig,
        Func<string, Task<Stream>>? manifestContentFactory = null)
    {
        var installer = CreateInstallerWithoutEpicManager(context, context.IsolatedTool);
        // Naprawa Epic korzysta z realnego managera izolowanego (fake runner) — sprawdzamy, że nie zapisuje do user config.
        // Konfiguracja użytkownika ustawiana jest wokół samego wywołania naprawy (env tylko w katalogu sandboxu).
        // Prywatny katalog naprawy jest w sandboxie (jak fabryka produkcyjna z menedżerem), żeby test nie pisał do %TEMP%.
        ModPackInstaller.RepairTestHooks.SetRepairTempDirectory(installer, context.EpicSandbox.Work);
        ModPackInstaller.RepairTestHooks.SetIsolatedEpicManagerFactory(
            installer,
            (diagnostics, configDirectory, _) =>
            {
                if (!PathEquals(userConfig, LegendaryBaseUrlState.ResolveConfigDirectory()))
                    throw new InvalidOperationException("Fabryka naprawy otrzymałaby inną konfigurację użytkownika niż sandbox.");

                // Produkcyjna fabryka sama kopiuje fikcyjną sesję i metadane przez guard; test nie seeduje stanu operacji.
                context.EpicRunner.OperationConfigFactoryDirectory = configDirectory;
                context.EpicRunner.ProcessConfigDirectory = configDirectory;
                var isolated = context.IsolatedTool.CreateIsolatedGameInstallerWithRunner(
                    configDirectory,
                    (executablePath, arguments, timeout, onOutput, processConfig) =>
                        context.EpicRunner.RunConfigAsync(executablePath, arguments, timeout, onOutput, processConfig));
                if (manifestContentFactory != null)
                    ((EpicVersionManager)isolated).ContentFetcher = manifestContentFactory;
                return isolated;
            });
        return installer;
    }

    /// <summary>Zwykła (niewstrzymana) naprawa od nowa: `check` musi być świeży po podmianie, bo cel ma własny token.</summary>
    private static async Task CheckFreshAsync(RepairTestContext context)
    {
        var check = await context.Installer.CheckRepairAsync(
            context.Instance.InstanceId, context.Pack, TestContext.Current.CancellationToken);
        Assert.True(check.CanRepair, check.ErrorCode);
        context.FreshCheckToken = check.CheckToken;
    }

    /// <summary>Instalator po restarcie aplikacji: nowy obiekt, to samo repozytorium i te same fakei.</summary>
    private static ModPackInstaller CreateFreshInstaller(RepairTestContext context)
    {
        var installer = CreateInstallerWithoutEpicManager(context, context.IsolatedTool);
        ModPackInstaller.RepairTestHooks.SetRepairTempDirectory(installer, context.EpicSandbox.Work);
        ModPackInstaller.RepairTestHooks.SetIsolatedEpicManagerFactory(
            installer,
            (diagnostics, isolatedConfig, _) => new RepairFakeIsolatedGameInstaller(
                isolatedConfig,
                (version, targetPath) => context.EpicSandbox.SeedIsolatedForInstallAsync(isolatedConfig, version, targetPath)));
        return installer;
    }

    /// <summary>
/// Stan po crashu w trakcie naprawy: zablokowany wpis (origin naprawy) z modem głównym, mapą i pierwszym DLL,
/// oraz usunięty wpis oryginału. Reszta DLL jeszcze nie powstała.
/// </summary>
    private static async Task<ModInstance> CreateHalfBuiltBlockedEntryAsync(RepairTestContext context)
    {
        Directory.CreateDirectory(context.InstallPath);
        await File.WriteAllTextAsync(
            Path.Combine(context.InstallPath, "Among Us.exe"), "fresh vanilla", TestContext.Current.CancellationToken);
        var instance = new ModInstance
        {
            DisplayName = "Mira repair",
            BaseModId = 13,
            BaseModName = "Town of Us Mira",
            FullModVersion = "1.7.3",
            AmongVersion = "2026-8-18",
            Platform = "steam",
            InstallPath = context.InstallPath,
            Origin = ModInstanceOrigins.RepairInProgress,
            RepairPausedOrigin = ModInstanceOrigins.SharedPack,
            SourcePackCode = "TEST-MIRA-REPAIR",
            PinnedVersion = "1.7.3",
            AutoUpdateEnabled = true,
            Notes = "keep instance notes"
        };
        context.Instances.AddInstance(instance);
        await InstallationMapManager.SaveInstallationMapAsync(context.InstallPath, new InstallationMap
        {
            Version = "2.0",
            InstanceId = instance.InstanceId,
            DisplayName = instance.DisplayName,
            Origin = instance.Origin,
            SourcePackCode = instance.SourcePackCode,
            Platform = instance.Platform,
            FullMod = new FullModInstallation
            {
                ModId = 13,
                ModName = instance.BaseModName,
                ModVersion = instance.FullModVersion,
                AmongVersion = instance.AmongVersion,
                InstallPath = instance.InstallPath
            }
        });
        context.Instances.AddDll(new ModInstanceDll
        {
            InstanceId = instance.InstanceId,
            DllModId = 20,
            DllName = "Alpha",
            DllVersion = "1.2.3",
            Source = "catalog",
            InstalledPath = Path.Combine("BepInEx", "plugins", "Alpha.dll")
        });
        context.Instances.DeleteInstance(context.Instance.InstanceId);
        return instance;
    }

    /// <summary>Zestaw użytkownika, którego folder leży w docelowym katalogu naprawy (symulacja „cudzych plików").</summary>
    private static async Task<ModInstance> CreateForeignFolderAsync(RepairTestContext context)
    {
        var path = Path.Combine(context.TempRoot, "foreign");
        Directory.CreateDirectory(path);
        await File.WriteAllTextAsync(
            Path.Combine(path, "keep-foreign.txt"), "keep", TestContext.Current.CancellationToken);
        var foreign = new ModInstance
        {
            DisplayName = "Someone else",
            Origin = ModInstanceOrigins.Manual,
            Platform = "steam",
            InstallPath = path,
            AmongVersion = "2026-8-18"
        };
        context.Instances.AddInstance(foreign);
        await InstallationMapManager.SaveInstallationMapAsync(path, new InstallationMap
        {
            Version = "2.0",
            InstanceId = foreign.InstanceId,
            DisplayName = foreign.DisplayName,
            Origin = foreign.Origin
        });
        return foreign;
    }

    private static bool PathEquals(string left, string right) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            StringComparison.OrdinalIgnoreCase);

    /// <summary>Wstrzyknięta ścieżka ToU musi leżeć w sandboxie kontekstu — inaczej test pisałby w prawdziwy profilu.</summary>
    private static void AssertSandboxTouPath(RepairTestContext context, string path)
    {
        // Sandbox ToU to `_tempRoot/LocalLow/...`, a nie podkatalog biblioteki (`_tempRoot/library`), więc kotwicą
        // jest cały katalog testu. Pełna kanoniczna ścieżka override musi pokrywać się z odczytaną ścieżką ToU.
        Assert.Equal(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(ModInstanceTouConfigService.SettingsPathOverride!)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
        Assert.StartsWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())),
            Path.GetFullPath(path),
            StringComparison.OrdinalIgnoreCase);
        Assert.StartsWith(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(context.SandboxRoot)),
            Path.GetFullPath(path),
            StringComparison.OrdinalIgnoreCase);
    }

    private static void WriteFakeGameVersion(string installPath, string platform, string? amongVersion)
    {
        if (string.IsNullOrWhiteSpace(amongVersion))
            return;

        var gamePath = string.Equals(platform, "epic", StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(installPath, "AmongUs")
            : installPath;
        var dataPath = Path.Combine(gamePath, "Among Us_Data");
        Directory.CreateDirectory(dataPath);
        File.WriteAllBytes(
            Path.Combine(dataPath, "globalgamemanagers"),
            Encoding.ASCII.GetBytes("\0" + amongVersion.Replace('-', '.') + "\0"));
    }

    private static Dictionary<string, byte[]> SnapshotFiles(string root) => Directory
        .GetFiles(root, "*", SearchOption.AllDirectories)
        .ToDictionary(path => Path.GetRelativePath(root, path), File.ReadAllBytes, StringComparer.OrdinalIgnoreCase);

    private static Task<ModPackRepairCheckResult> GetRepairCheckAsync(RepairTestContext context) =>
        context.Installer.CheckRepairAsync(context.Instance.InstanceId, context.Pack, TestContext.Current.CancellationToken);

    /// <summary>
    /// Usuwa wydanie katalogu dla pinu (1.7.3), żeby naprawa naprawdę sięgnęła do historii wersji (legacy, brak
    /// wpisu w katalogu). Bez tego domyślne releases rozstrzygają sprawdzenie i historia nie jest konsultowana.
    /// </summary>
    private static void ClearCatalogReleaseForPin(RepairTestContext context)
    {
        var catalog = context.ConfigService.LoadConfig().First(c => c.Id == 13);
        catalog.AvailableReleases = [];
        context.ConfigService.SaveConfig(context.ConfigService.LoadConfig());
    }

    private async Task<RepairTestContext> CreateContextAsync(
        string platform = "steam",
        Func<string, InstallationMap, Task>? saveInstallationMap = null)
    {
        var root = Path.Combine(_tempRoot, "library");
        Directory.CreateDirectory(root);
        PathSettings.SetCustomPath(root);
        var db = new DatabaseService(Path.Combine(root, Guid.NewGuid().ToString("N"), "susmodder.db"));
        await db.InitializeAsync();

        var api = new Mock<ISUSModderApiClient>();
        api.Setup(x => x.GetCatalogVersionsAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogVersionsDto>
            {
                StatusCode = 200,
                Data = new CatalogVersionsDto { Versions = [] }
            });
        var modRepo = new ModRepository(db, api.Object);
        ConfigManager.SetRepository(modRepo);
        modRepo.SaveAllMods(
        [
            new ModConfiguration
            {
                Id = 13,
                ModName = "Town of Us Mira",
                ModType = "full",
                ModVersion = "1.7.9-beta2",
                AmongVersion = "2026-9-29",
                AvailableReleases = [new ModRelease { Version = "1.7.3", AmongVersion = "2026-8-18" }]
            },
            new ModConfiguration
            {
                Id = 20,
                ModName = "Alpha",
                ModType = "dll",
                ModVersion = "9.0.0",
                DllInstallPath = Path.Combine("BepInEx", "plugins"),
                GitHubRepoOrLink = "https://example.test/Alpha.dll",
                EpicGitHubRepoOrLink = "https://example.test/EpicAlpha.dll"
            },
            new ModConfiguration
            {
                Id = 21,
                ModName = "Beta",
                ModType = "dll",
                ModVersion = "8.0.0",
                DllInstallPath = Path.Combine("BepInEx", "plugins", "Team"),
                GitHubRepoOrLink = "https://example.test/Beta.dll",
                EpicGitHubRepoOrLink = "https://example.test/EpicBeta.dll"
            }
        ]);

        var externalBytes = Encoding.UTF8.GetBytes("manifest external dll");
        var customBytes = Encoding.UTF8.GetBytes("manifest custom dll");
        var instances = new TrackingInstanceRepository(new ModInstanceRepository(db));
        // Kazda instancja leży w ŚWIEŻYM podkatalogu biblioteki (nazwa instancji to nazwa folderu): cel naprawy nie
        // może trafić w katalog wybrany przez klasę równoległą, a folder dostaje mapę tego wpisu.
        var installPath = Path.Combine(root, "Mira", Guid.NewGuid().ToString("N"));
        var instance = new ModInstance
        {
            InstanceId = Guid.NewGuid().ToString("D"),
            DisplayName = "Mira repair",
            BaseModId = 13,
            BaseModName = "Town of Us Mira",
            FullModVersion = "1.7.3",
            AmongVersion = "2026-9-29",
            Platform = platform,
            InstallPath = installPath,
            Origin = ModInstanceOrigins.SharedPack,
            SourcePackCode = "TEST-MIRA-REPAIR",
            PinnedVersion = "1.7.3",
            AutoUpdateEnabled = true,
            Notes = "keep instance notes"
        };
        instances.AddInstance(instance);
        instances.AddConfig(new ModInstanceConfig
        {
            InstanceId = instance.InstanceId,
            ConfigType = "tou",
            ConfigName = "saved",
            ConfigJson = "{\"roles\":1}"
        });
        await CreateManagedTargetAsync(new RepairTestContext
        {
            TempRoot = root,
            SandboxRoot = _tempRoot,
            Database = db,
            Instances = instances,
            Instance = instance,
            InstallPath = installPath,
            ExternalBytes = externalBytes,
            CustomBytes = customBytes
        }, installPath);
        instances.AddDll(new ModInstanceDll
        {
            InstanceId = instance.InstanceId, DllModId = 20, DllName = "Alpha", DllVersion = "1.2.3",
            Source = "catalog", InstalledPath = Path.Combine("BepInEx", "plugins", "Alpha.dll")
        });
        instances.AddDll(new ModInstanceDll
        {
            InstanceId = instance.InstanceId, DllModId = 21, DllName = "Beta", DllVersion = "2.0.0",
            Source = "catalog", InstalledPath = Path.Combine("BepInEx", "plugins", "Team", "Beta.dll")
        });
        instances.AddDll(new ModInstanceDll
        {
            InstanceId = instance.InstanceId, DllName = "external.dll", DllVersion = "4.5.6",
            Source = "external", Sha256 = Sha256Verifier.ComputeHex(externalBytes), VtStatus = "clean",
            InstalledPath = Path.Combine("BepInEx", "plugins", "External", "external.dll")
        });
        instances.AddDll(new ModInstanceDll
        {
            InstanceId = instance.InstanceId, DllName = "custom.dll", DllVersion = "3.0",
            Source = "external", Sha256 = Sha256Verifier.ComputeHex(customBytes), VtStatus = "clean",
            InstalledPath = Path.Combine("BepInEx", "plugins", "Custom", "custom.dll")
        });
        instances.ResetCounters();

        var pack = new ModPack
        {
            PackCode = "TEST-MIRA-REPAIR",
            ModName = "Mira repair pack",
            FullMod = new ModPackFullMod { Id = 13, Version = "1.7.3" },
            DllMods =
            [
                new ModPackDllMod { DllModId = 20, DllModVersion = "1.2.3" },
                new ModPackDllMod { DllModId = 21, DllModVersion = "2.0.0" }
            ],
            ExternalDlls =
            [
                new ModPackExternalDll
                {
                    Id = 1,
                    FileName = "external.dll",
                    Sha256 = Sha256Verifier.ComputeHex(externalBytes),
                    FileSize = externalBytes.Length,
                    VtStatus = "clean",
                    DownloadUrl = ExternalDllUrl,
                    DllInstallPath = Path.Combine("BepInEx", "plugins", "External"),
                    Version = "4.5.6"
                }
            ],
            // Oba adresy trafiają wyłącznie do wstrzykniętego fake handlera; rozróżniamy je adresem.
            CustomArtifacts =
            [
                new ModPackCustomArtifact
                {
                    ArtifactId = "custom-1",
                    SourceKind = "uploaded_dll",
                    ModType = "dll",
                    FileName = "custom.dll",
                    Sha256 = Sha256Verifier.ComputeHex(customBytes),
                    FileSize = customBytes.Length,
                    Status = "clean",
                    DownloadUrl = CustomDllUrl,
                    DllInstallPath = Path.Combine("BepInEx", "plugins", "Custom"),
                    Version = "3.0"
                }
            ]
        };

        var fullInstaller = new RepairFakeFullModInstaller();
        var dllInstaller = new RepairFakeDllInstaller();
        dllInstaller.EpicLayout = platform == "epic";
        var instanceInstaller = saveInstallationMap == null
            ? new ModInstanceInstaller(instances, fullInstaller, dllInstaller)
            : new ModInstanceInstaller(instances, fullInstaller, dllInstaller, saveInstallationMap);
        var epicSandbox = new RepairEpicSandbox(_tempRoot);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Configuration:ApiV2BaseUrl"] = "https://api.example.test/v2"
            })
            .Build();
        var log = new TestDiagnosticsOutput();
        var versionService = new ModVersionService(log, api.Object);
        versionService.ClearCache(13);
        var handler = new RepairHttpHandler();
        handler.Response = request => Task.FromResult(request.RequestUri?.AbsoluteUri switch
        {
            CustomDllUrl => CreateServedResponse(customBytes, customBytes.Length),
            ExternalDllUrl => CreateServedResponse(externalBytes, externalBytes.Length),
            _ => throw new InvalidOperationException("Nieoczekiwane żądanie HTTP w teście naprawy.")
        });
        if (IsRealTeamConfigDirectory(epicSandbox.Root) || IsRealTeamConfigDirectory(_tempRoot))
            throw new InvalidOperationException("Sandbox testu wskazuje rzeczywistą konfigurację legendary — test przerwany.");
        var isolatedTool = new IsolatedEpicVersionManager(
            log,
            epicSandbox.Runner.ManifestDirectory,
            (arguments, timeout, onOutput) => epicSandbox.Runner.RunAsync(arguments, timeout, onOutput, null),
            epicSandbox.Root);
        var testHttpClient = new HttpClient(handler);
        // Manifest przypiętej gry pobiera produkcyjna ścieżka menedżera naprawy: transport instancji dostaje zawartość
        // bez sieci (fabryka kopiuje go do menedżera operacji), a plik zapisuje produkcja. Menedżer operacji powstaje
        // dopiero w fabryce, więc transport dostaje menedżer przekazany instalatorowi jako źródło.
        isolatedTool.ContentFetcher = _ => Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes("manifest")));
        // Ten sam magazyn konfiguracji, który dostaje instalator: testy modyfikują katalog (current/releases) przez
        // `context.ConfigService`, więc naprawa musi czytać dokładnie te dane.
        var configService = new ConfigService();
        var installer = new ModPackInstaller(
            configuration,
            configService,
            new DllModificationService(new ConfigService(), log, testHttpClient),
            log,
            instanceInstaller,
            instances,
            versionService,
            isolatedTool,
            testHttpClient,
            epicSandbox.Runner.RunAsync);
        // Runner configa procesu (seed) też jest symulacją: żadna gałąź nie uruchomi prawdziwego legendary.
        ModPackInstaller.RepairTestHooks.SetRepairTempDirectory(installer, epicSandbox.Work);
        epicSandbox.Runner.ProcessConfigDirectory = epicSandbox.Root;
        epicSandbox.Runner.InstallTargetRoot = epicSandbox.Work;
        // Katalog operacji naprawy jest wskazywany jawnie przez plan: fake procesu dostaje go od instalatora
        // (w aplikacji menedżer naprawy tworzy CreateIsolatedGameInstaller, który tylko kopiuje pliki).
        epicSandbox.Runner.SeededConfigDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(epicSandbox.Work));
        // Runner instalatora jest symulacją: wrappery fake'a (product factory) wołają go bezpośrednio.
        // Przypięta wersja planu naprawy ma przygotowany manifest (test nie pobiera go z sieci).
        epicSandbox.Runner.SeedManifest("2026.8.18");
        // Manifest checku pobiera produkcja do katalogu managera, zanim powstanie prywatny katalog operacji; fake
        // akceptuje prywatne katalogi operacji pod katalogiem roboczym naprawy (każda próba ma własny).
        epicSandbox.Runner.AllowedConfigRoots(Path.Combine(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(epicSandbox.Work)),
            RepairSessionCopyGuard.RootPrefix));
        // Naprawa Epic: fake managera izolowanej gry — sesja użytkownika tylko czytana (seed), zero realnego legendary.
        ModPackInstaller.RepairTestHooks.SetIsolatedEpicManagerFactory(
            installer,
            (diagnostics, isolatedConfig, _) => new RepairFakeIsolatedGameInstaller(
                isolatedConfig,
                (version, targetPath) => epicSandbox.SeedIsolatedForInstallAsync(isolatedConfig, version, targetPath)));

        var context = new RepairTestContext
        {
            TempRoot = root,
            SandboxRoot = _tempRoot,
            Database = db,
            Instances = instances,
            Instance = instance,
            InstallPath = installPath,
            Pack = pack,
            FullInstaller = fullInstaller,
            DllInstaller = dllInstaller,
            Installer = installer,
            Api = api,
            ExternalBytes = externalBytes,
            CustomBytes = customBytes,
            EpicRunner = epicSandbox.Runner,
            EpicSandbox = epicSandbox,
            SandboxManifestDirectory = epicSandbox.Runner.ManifestDirectory,
            Log = log,
            ExternalHandler = handler,
            HttpClient = testHttpClient,
            InstanceInstaller = instanceInstaller,
            VersionService = versionService,
            IsolatedTool = isolatedTool,
            SandboxUserConfig = _sandboxConfigPath,
            ConfigService = configService
        };
        return context;
    }

    private static async Task CreateManagedTargetAsync(RepairTestContext context, string installPath)
    {
        Directory.CreateDirectory(installPath);
        await File.WriteAllTextAsync(Path.Combine(installPath, "old-only.txt"), "old", TestContext.Current.CancellationToken);
        var gamePath = Path.Combine(installPath, "AmongUs");
        Directory.CreateDirectory(gamePath);
        await File.WriteAllTextAsync(Path.Combine(gamePath, "Among Us.exe"), "old vanilla", TestContext.Current.CancellationToken);
        var plugins = Path.Combine(gamePath, "BepInEx", "plugins");
        Directory.CreateDirectory(plugins);
        await File.WriteAllTextAsync(Path.Combine(plugins, "Alpha.dll"), "old alpha", TestContext.Current.CancellationToken);

        var map = new InstallationMap
        {
            Version = "2.0",
            InstanceId = context.Instance.InstanceId,
            DisplayName = context.Instance.DisplayName,
            Origin = context.Instance.Origin,
            SourcePackCode = context.Instance.SourcePackCode,
            InstalledAt = DateTime.Now,
            InstalledBy = "SUSModder",
            Platform = context.Instance.Platform,
            FullMod = new FullModInstallation
            {
                ModId = context.Instance.BaseModId,
                ModName = context.Instance.BaseModName,
                ModVersion = context.Instance.FullModVersion,
                AmongVersion = context.Instance.AmongVersion,
                InstallPath = installPath,
                InstalledFrom = "https://example.test/mira.zip",
                LastUpdated = DateTime.Now,
                AutoUpdateEnabled = context.Instance.AutoUpdateEnabled,
                PinnedInstallVersion = context.Instance.PinnedVersion
            },
            InstalledDlls =
            [
                new DllModInstallation
                {
                    ModId = 20,
                    ModName = "Alpha",
                    ModVersion = "1.2.3",
                    InstallPath = Path.Combine("BepInEx", "plugins", "Alpha.dll"),
                    InstalledFrom = "https://example.test/Alpha.dll",
                    InstalledAt = DateTime.Now,
                    LastUpdated = DateTime.Now
                }
            ],
            Metadata = new InstallationMetadata { Notes = "keep these notes" }
        };
        await InstallationMapManager.SaveInstallationMapAsync(installPath, map);
    }

    public void Dispose()
    {
        ModInstanceTouConfigService.SettingsPathOverride = _previousTouSettingsPathOverride;
        ModRepositoryField.SetValue(null, _previousModRepository);
        PathSettings.SetCustomPath(_previousModsInstallPath);
        Environment.SetEnvironmentVariable("LEGENDARY_CONFIG_PATH", _previousLegendaryConfigPath);
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", _previousXdgConfigHome);
        Environment.SetEnvironmentVariable("USERPROFILE", _previousUserProfile);
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // best-effort cleanup
        }
    }

    private sealed class RepairTestContext : IAsyncDisposable
    {
        public string TempRoot { get; init; } = string.Empty;
        /// <summary>Cały katalog testu (rodzic biblioteki i `LocalLow`) — kotwica sandboxu globalnego configu ToU.</summary>
        public string SandboxRoot { get; init; } = string.Empty;
        public DatabaseService Database { get; init; } = null!;
        public TrackingInstanceRepository Instances { get; init; } = null!;
        public ModInstance Instance
        {
            get => Instances.GetAllInstances().FirstOrDefault(i => i.DisplayName == "Mira repair") ?? _instance;
            init => _instance = value;
        }

        private ModInstance _instance = null!;
        public string InstallPath { get; init; } = string.Empty;
        public ModPack Pack { get; set; } = null!;
        public RepairFakeFullModInstaller FullInstaller { get; init; } = null!;
        public RepairFakeDllInstaller DllInstaller { get; init; } = null!;
        public ModPackInstaller Installer { get; init; } = null!;
        public Mock<ISUSModderApiClient>? Api { get; init; }
        public byte[] ExternalBytes { get; init; } = [];
        public byte[] CustomBytes { get; init; } = [];
        public RepairFakeLegendaryRunner EpicRunner { get; init; } = null!;
        public RepairEpicSandbox EpicSandbox { get; init; } = null!;
        /// <summary>Testowy katalog manifestów (poza sandboxem, sprzątany razem z kontekstem).</summary>
        public string SandboxManifestDirectory { get; init; } = string.Empty;

        public TestDiagnosticsOutput Log { get; init; } = null!;
        public RepairHttpHandler? ExternalHandler { get; init; }
        public HttpClient? HttpClient { get; init; }
        public ModInstanceInstaller InstanceInstaller { get; init; } = null!;
        public ModVersionService VersionService { get; init; } = null!;
        public ConfigService ConfigService { get; init; } = null!;
        public IsolatedEpicVersionManager IsolatedTool { get; init; } = null!;
        public string SandboxUserConfig { get; init; } = string.Empty;
        public string? FreshCheckToken { get; set; }

        public IReadOnlyList<string> DeletedPaths => Instances.DeletedPaths;

        public async ValueTask DisposeAsync()
        {
            HttpClient?.Dispose();
            await Database.DisposeAsync();
            // Manifesty testowe leżą w %TEMP% poza sandboxem: bez tego każdy przebieg zostawiałby katalog.
            try
            {
                if (!string.IsNullOrWhiteSpace(SandboxManifestDirectory) && Directory.Exists(SandboxManifestDirectory))
                    Directory.Delete(SandboxManifestDirectory, recursive: true);
            }
            catch
            {
                // best-effort cleanup
            }
        }
    }

    /// <summary>Repozytorium instancji, które notuje katalogi usunięte przez istniejący mechanizm odinstalowania.</summary>
    private sealed class TrackingInstanceRepository(IModInstanceRepository inner) : IModInstanceRepository
    {
        public List<string> DeletedPaths { get; } = [];
        public List<string> AddedInstanceIds { get; } = [];
        public List<string> DeletedInstanceIds { get; } = [];
        public List<ModInstanceConfig> ConfigRows { get; } = [];
        public List<ModInstanceDll> DllRows { get; } = [];

        public void ResetCounters()
        {
            DeletedPaths.Clear();
            AddedInstanceIds.Clear();
            DeletedInstanceIds.Clear();
        }

        public ModInstance? GetInstance(string instanceId) => inner.GetInstance(instanceId);
        public List<ModInstance> GetAllInstances() => inner.GetAllInstances();
        public List<ModInstance> GetAllInstancesIncludingRepairing() => inner.GetAllInstancesIncludingRepairing();
        public List<ModInstance> GetPackInstances() => inner.GetPackInstances();
        public List<ModInstance> GetInstancesForBaseMod(int baseModId) => inner.GetInstancesForBaseMod(baseModId);
        public void AddInstance(ModInstance instance)
        {
            inner.AddInstance(instance);
            AddedInstanceIds.Add(instance.InstanceId);
        }
        public void UpdateInstance(ModInstance instance) => inner.UpdateInstance(instance);

        public void DeleteInstance(string instanceId)
        {
            var instance = inner.GetInstance(instanceId);
            if (instance != null)
                DeletedPaths.Add(instance.InstallPath);
            DeletedInstanceIds.Add(instanceId);
            inner.DeleteInstance(instanceId);
        }

        public void RenameInstance(string instanceId, string displayName) => inner.RenameInstance(instanceId, displayName);
        public void UpdateLastLaunched(string instanceId) => inner.UpdateLastLaunched(instanceId);
        public List<ModInstanceDll> GetDlls(string instanceId) => inner.GetDlls(instanceId);
        public long AddDll(ModInstanceDll dll)
        {
            DllRows.Add(dll);
            return inner.AddDll(dll);
        }
        public void RemoveDll(long rowId) => inner.RemoveDll(rowId);
        public List<ModInstanceConfig> GetConfigs(string instanceId) => inner.GetConfigs(instanceId);
        public long AddConfig(ModInstanceConfig config)
        {
            ConfigRows.Add(config);
            return inner.AddConfig(config);
        }
        public void UpdateConfig(ModInstanceConfig config) => inner.UpdateConfig(config);
        public void DeleteConfig(long configId) => inner.DeleteConfig(configId);
        public bool RunInTransaction(Func<bool> action) => inner.RunInTransaction(action);
    }

    private sealed class RepairFakeInstallationMapManager(Func<IModInstanceRepository> instances)
    {
        public int SaveCallCount { get; private set; }
        public string? LastInstanceId { get; private set; }
        public bool PartialMapWritten { get; private set; }

        public async Task SaveAsync(string installPath, InstallationMap map)
        {
            SaveCallCount++;
            LastInstanceId = map.InstanceId;
            // Awaria mapy musi nastąpić dopiero po utworzeniu nowego wpisu przez instalator.
            Assert.NotNull(instances().GetInstance(map.InstanceId!));
            if (SaveCallCount == 1)
            {
                await File.WriteAllTextAsync(
                    Path.Combine(installPath, ".susmodder-install.json"),
                    $"{{\"version\":\"2.0\",\"instanceId\":\"{map.InstanceId}\",");
                PartialMapWritten = true;
                Assert.Null(await InstallationMapManager.LoadInstallationMapAsync(installPath));
                throw new IOException("map save failed");
            }
            await InstallationMapManager.SaveInstallationMapAsync(installPath, map);
        }
    }

    private sealed class RepairFakeFullModInstaller : IFullModInstanceInstaller
    {
        public int InstallCallCount { get; private set; }
        public string? LastDisplayName { get; private set; }
        public string? LastTargetPath { get; private set; }
        public string? LastPlatform { get; private set; }
        public ModConfiguration? LastMod { get; private set; }
        public int FailuresRemaining { get; set; }
        public bool CreatePartialFileOnFailure { get; set; }
        public bool PartialFileWritten { get; private set; }
        public string? InstalledAmongVersion { get; set; } = "2026.8.18";
        public bool OldOnlyFileExistedAtInstall { get; private set; }

        public Task<ModInstallResult> InstallAsync(
            ModConfiguration modConfig,
            string targetInstallPath,
            string platform,
            IProgressReporter progress,
            IDiagnosticsOutput log,
            ModManagerUserCallbacks userCallbacks,
            Action<string>? onSpeedUpdate = null)
        {
            InstallCallCount++;
            LastTargetPath = targetInstallPath;
            LastMod = modConfig;
            LastPlatform = platform;
            OldOnlyFileExistedAtInstall = File.Exists(Path.Combine(targetInstallPath, "old-only.txt"));
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                if (CreatePartialFileOnFailure)
                {
                    Directory.CreateDirectory(targetInstallPath);
                    File.WriteAllText(Path.Combine(targetInstallPath, "partial-install.txt"), "partial");
                    PartialFileWritten = true;
                }
                throw new InvalidOperationException("mod_instance_install_failed");
            }

            Directory.CreateDirectory(targetInstallPath);
            if (string.Equals(platform, "epic", StringComparison.OrdinalIgnoreCase))
            {
                // Epic payload jest tylko overlayem (BepInEx/doorstop/winhttp) - gra pochodzi z legendary.
                var overlayPath = Path.Combine(targetInstallPath, "AmongUs");
                Directory.CreateDirectory(overlayPath);
                File.WriteAllText(Path.Combine(overlayPath, "winhttp.dll"), "epic overlay");
            }
            else
            {
                File.WriteAllText(Path.Combine(targetInstallPath, "Among Us.exe"), "fresh vanilla");
            }
            WriteFakeGameVersion(targetInstallPath, platform, InstalledAmongVersion);
            return Task.FromResult(ModInstallResult.Succeeded());
        }
    }

    private sealed class RepairEpicSandbox
    {
        public RepairEpicSandbox(string tempRoot)
        {
            Root = Path.Combine(tempRoot, "legendary-config");
            Work = Path.Combine(tempRoot, "repair-work");
            Repairs = Path.Combine(Work, "repairs");
            if (IsRealTeamConfigDirectory(Root) || IsRealTeamConfigDirectory(Work))
            {
                // Klasa równoległa trzyma własną (sandboxową) wartość zmiennej procesu: nie oceniamy cudzej konfiguracji.
                throw SkipException.ForSkip("Proces testów ma aktywne nadpisanie konfiguracji legendary przez inną klasę.");
            }

            Directory.CreateDirectory(Path.Combine(Root, "metadata"));
            Directory.CreateDirectory(Work);
            // Konfiguracja użytkownika: zarejestrowana gra pod jego ścieżką (cudza instalacja - nie wolno jej tknąć).
            File.WriteAllText(
                Path.Combine(Root, "installed.json"),
                """{"963137e4c29d4c79a81323b8fab03a40":{"install_path":"C:\\Games\\AmongUs","base_urls":["https://cdn.example.test/build"]}}""");
            // Sesja Epic użytkownika: naprawa może ją przeczytać (jak przygotowanie przy uruchomieniu), ale nigdy zapisać.
            File.WriteAllText(
                Path.Combine(Root, "user.json"),
                """{"account_id":"sandbox-user","access_token":"sandbox-token"}""");
        }

        public string Root { get; }
        public string Work { get; }
        public string Repairs { get; }
        public RepairFakeLegendaryRunner Runner { get; } = new();

        public uint SeedCount { get; private set; }

        /// <summary>Gra zadeklarowana u użytkownika w konfiguracji sandboxu (jego własna instalacja).</summary>
        public string? SessionFile => Path.Combine(Root, "user.json");

        /// <summary>Bez pliku sesji izolowana instalacja nie może pobrać buildów — naprawa musi się zatrzymać.</summary>
        public bool SeedWithoutSession { get; set; }

        /// <summary>Przypięta gra zawiera plik overlayu (winhttp.dll) — repair nie może go nadpisać plikiem gry.</summary>
        public bool VanillaConflictsWithOverlay { get; set; }

        public void SeedIsolated(string isolatedConfigDirectory)
        {
            Runner.SeededConfigDirectory = isolatedConfigDirectory;
            Directory.CreateDirectory(Path.Combine(isolatedConfigDirectory, "metadata"));
            File.WriteAllText(
                Path.Combine(isolatedConfigDirectory, "metadata", EpicAppId + ".json"),
                """{"app_name":"963137e4c29d4c79a81323b8fab03a40","base_urls":["https://cdn.example.test/build"]}""");
            // Produkcja pobiera manifest do katalogu managera (w naprawie: pod prywatnym katalogiem operacji);
            // runner odrzuca katalog poza konfiguracją operacji, więc fake pisze go tam.
            var manifestDirectory = Path.Combine(isolatedConfigDirectory, "manifests");
            Directory.CreateDirectory(manifestDirectory);
            File.WriteAllText(Path.Combine(manifestDirectory, EpicAppId + "_2026.8.18.manifest"), "manifest");
            SeedCount++;
        }

        public void CopyUserSession(string isolatedConfigDirectory)
        {
            if (!SeedWithoutSession && File.Exists(SessionFile))
                File.Copy(SessionFile, Path.Combine(isolatedConfigDirectory, "user.json"), overwrite: true);
        }

        /// <summary>
        /// Metadane gry w katalogu operacji — testowa fabryka nie kopiuje ich z konfiguracji użytkownika, a produkcja
        /// base_urls bierze właśnie stamtąd (bez nich przypięty install nie pobierze buildów).
        /// </summary>
        public void SeedMetadataOnly(string isolatedConfigDirectory)
        {
            Directory.CreateDirectory(Path.Combine(isolatedConfigDirectory, "metadata"));
            File.WriteAllText(
                Path.Combine(isolatedConfigDirectory, "metadata", EpicAppId + ".json"),
                """{"app_name":"963137e4c29d4c79a81323b8fab03a40","base_urls":["https://cdn.example.test/build"]}""");
        }

        /// <summary>
        /// Symulacja produkcyjnej instalacji przypiętej gry: przygotowanie konfiguracji (sesja tylko czytana),
        /// komenda <c>install</c> przez fake runner i weryfikacja pliku gry. Zero realnego legendary.
        /// </summary>
        public async Task<RepairSeedOutcome> SeedIsolatedForInstallAsync(string isolatedConfig, string amongVersion, string targetPath)
        {
            if (SeedWithoutSession)
            {
                // Bez sesji użytkownika install nie może pobrać buildów — naprawa musi się zatrzymać.
                return RepairSeedOutcome.NoSession;
            }

            // Sesja w konfiguracji operacji dowodzi kopii z konfiguracji użytkownika; metadane gry dostarcza testowy seed
            // (jak seed konfiguracji użytkownika w produkcji), bo fake ich nie kopiuje.
            var operation = Path.TrimEndingDirectorySeparator(Path.GetFullPath(isolatedConfig));
            if (!operation.StartsWith(Work + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Operacja naprawy poza katalogiem operacji wskazanym przez test.");
            SeedMetadataOnly(isolatedConfig);
            // Manifest w katalogu operacji — tak jak menedżer operacji zapisuje go w produkcji (runner odrzuca inne
            // katalogi, a instalacja czyta plik wskazany ścieżką w komendzie).
            var manifestDirectory = Path.Combine(isolatedConfig, "manifests");
            Directory.CreateDirectory(manifestDirectory);
            File.WriteAllText(Path.Combine(manifestDirectory, EpicAppId + "_" + amongVersion + ".manifest"), "manifest");
            // Symulacja komendy `install <appId> --manifest ... --base-path <target>` z przypiętej grą.
            Runner.RecordIsolatedInstall(configDirectory: isolatedConfig);
            if (Runner.FailInstall)
                return RepairSeedOutcome.InstallFailed;
            Directory.CreateDirectory(Path.Combine(targetPath, "AmongUs"));
            await File.WriteAllTextAsync(Path.Combine(targetPath, "AmongUs", "Among Us.exe"), "epic vanilla " + amongVersion);
            WriteFakeGameVersion(targetPath, "epic", amongVersion);
            // Konflikt z overlayem: przypięta gra ma własny plik o tej samej nazwie co overlay (winhttp.dll).
            if (VanillaConflictsWithOverlay)
                await File.WriteAllTextAsync(Path.Combine(targetPath, "AmongUs", "winhttp.dll"), "vanilla winhttp");
            return RepairSeedOutcome.Success;
        }
    }

    /// <summary>Fake managera naprawy: tylko symulacja install/seed; katalog operacji musi być katalogiem naprawy.</summary>
    private sealed class RepairFakeIsolatedGameInstaller(string configDirectory, Func<string, string, Task<RepairSeedOutcome>> seed)
        : IIsolatedEpicGameInstaller
    {
        public string LegendaryConfigDirectory => configDirectory;
        public string? LastFailureCode { get; private set; }
        public string? FailureCode { get; set; }

        public async Task<bool?> InstallIsolatedPinnedGameAsync(
            string amongVersion,
            string targetInstallPath,
            string isolatedConfigDirectory,
            CancellationToken ct = default)
        {
            if (!string.Equals(Path.GetFullPath(isolatedConfigDirectory), Path.GetFullPath(configDirectory), StringComparison.OrdinalIgnoreCase))
                return false;
            var outcome = await seed(amongVersion, targetInstallPath);
            if (outcome == RepairSeedOutcome.Success)
                return true;
            LastFailureCode = FailureCode ??
                (outcome == RepairSeedOutcome.NoSession ? DownloadVerificationCodes.IsolatedSessionMissing : null);
            return false;
        }
    }

    private enum RepairSeedOutcome
    {
        Success,
        NoSession,
        InstallFailed
    }

    private sealed class RepairFakeLegendaryRunner
    {
        public List<string> Commands { get; } = [];
        public List<string?> ConfigDirectories { get; } = [];
        public string? LastConfigDirectory { get; private set; }
        public bool FailInstall { get; set; }
        public bool? SessionCopiedBeforeInstall { get; private set; }
        public bool? MetadataCopiedBeforeInstall { get; private set; }
        public string? InstallTargetRoot { get; set; }
        public string? ProcessConfigDirectory { get; set; }

        public RepairFakeLegendaryRunner()
        {
            // Katalog per instancja: równoległe klasy testowe nie mogą dzielić jednego pliku manifestu.
            ManifestDirectory = Path.Combine(
                Path.GetTempPath(), "SUSModder.Core.Tests", "manifests", Guid.NewGuid().ToString("N"));
            if (IsRealTeamConfigDirectory(ManifestDirectory))
                throw new InvalidOperationException("Katalog manifestów testów wskazywałby konfigurację użytkownika.");
        }

        public string ManifestDirectory { get; }

        public void RecordIsolatedInstall(string configDirectory)
        {
            Commands.Add($"install {EpicAppId} -y --manifest \"{Path.Combine(ManifestDirectory, EpicAppId + "_2026.8.18.manifest")}\" --base-path \"x\"");
            ConfigDirectories.Add(configDirectory);
            LastConfigDirectory = configDirectory;
        }

        public Task<LegendaryRunResult> RunAsync(string arguments, TimeSpan? timeout, Action<string, bool>? onOutput)
            => Task.FromResult(new LegendaryRunResult(-1, ["brak jawnie wstrzykniętej konfiguracji procesu"]));

        public Task<LegendaryRunResult> RunConfigAsync(
            string executablePath, string arguments, TimeSpan? timeout, Action<string, bool>? onOutput, string? legendaryConfigPath)
        {
            // Runner instalatora i menedżera naprawy dostają tutaj ten sam fake: menedżer woła go bez własnego katalogu
            // (konfigurację procesu dostaje legendary w otoczeniu), więc podstawiamy katalog operacji wskazany przez fabrykę.
            return RunConfiguredAsync(
                arguments, timeout, onOutput, legendaryConfigPath ?? OperationConfigFactoryDirectory);
        }

        private Task<LegendaryRunResult> RunConfiguredAsync(
            string arguments, TimeSpan? timeout, Action<string, bool>? onOutput, string? legendaryConfigPath)
        {
            if (arguments.Contains("epic/manifests/", StringComparison.Ordinal))
            {
                // Pobranie manifestu przypiętej gry: bez sieci. Wersja wynika z URL, a plik trafia do katalogu
                // manifestów managera — dokładnie tam, gdzie produkcja go odczyta przy instalacji.
                var name = arguments[(arguments.LastIndexOf('/') + 1)..];
                var version = name[(name.IndexOf('_') + 1)..name.LastIndexOf(".manifest", StringComparison.Ordinal)];
                SeedManifest(version);
                return Task.FromResult(LegendaryRunResult.Success());
            }

            return RunAsync(arguments, timeout, onOutput, legendaryConfigPath);
        }

        /// <summary>
        /// Produkcja: katalog operacji, który menedżer naprawy dostał jawnie (kopia sesji). Test podstawia go, bo
        /// instaluje przez pojedynczą instancję managera (w aplikacji menedżer naprawy tworzy
        /// <c>CreateIsolatedGameInstaller</c>, który tylko kopiuje pliki i żadnej komendy nie wykonuje).
        /// </summary>
        public string? SeededConfigDirectory { get; set; }

        /// <summary>
        /// Katalog operacji wskazany przez fabrykę pakietu naprawy: runner instalatora i menedżera naprawy dostają ten
        /// sam fake, a menedżer woła go bez własnego katalogu — wtedy podstawiamy katalog operacji.
        /// </summary>
        public string? OperationConfigFactoryDirectory { get; set; }

        /// <summary>
        /// Prefiksy prywatnych katalogów operacji naprawy: każda próba dostaje nowy katalog pod tym prefiksem, więc
        /// fake akceptuje konfigurację operacji, która dopiero powstanie (check też pobiera manifest przypiętej wersji).
        /// </summary>
        public void AllowedConfigRoots(params string[] prefixes) => _allowedConfigPrefixes = prefixes;

        private string[] _allowedConfigPrefixes = [];

        private readonly Dictionary<string, string> _seededManifests = new(StringComparer.Ordinal);

        /// <summary>Instalacja przypiętej wersji czyta manifest wskazany ścieżką — musi istnieć w katalogu operacji.</summary>
        private bool HasManifest(string arguments)
        {
            const string marker = "--manifest \"";
            var start = arguments.IndexOf(marker, StringComparison.Ordinal);
            if (start < 0)
                return false;
            start += marker.Length;
            var end = arguments.IndexOf('"', start);
            return end > start && File.Exists(arguments[start..end]);
        }

        /// <summary>Manifest przypiętej wersji przygotowany z góry (testowy fake nie pobiera go z sieci).</summary>
        public void SeedManifest(string amongVersion)
        {
            amongVersion = amongVersion.Replace('-', '.');
            _seededManifests[amongVersion] =
                $"install {EpicAppId} -y --manifest \"{Path.Combine(ManifestDirectory, EpicAppId + "_" + amongVersion + ".manifest")}\" --base-path \"x\"";
            Directory.CreateDirectory(ManifestDirectory);
            File.WriteAllText(Path.Combine(ManifestDirectory, EpicAppId + "_" + amongVersion + ".manifest"), "manifest");
        }

        public void ResetRecording()
        {
            Commands.Clear();
            ConfigDirectories.Clear();
            LastConfigDirectory = null;
        }

        /// <summary>Usuwa własny katalog manifestów testu (test nie zostawia śmieci w %TEMP%).</summary>
        public void DisposeManifests()
        {
            try
            {
                if (Directory.Exists(ManifestDirectory))
                    Directory.Delete(ManifestDirectory, recursive: true);
            }
            catch
            {
                // best effort cleanup
            }
        }

        public Task<LegendaryRunResult> RunAsync(
            string arguments,
            TimeSpan? timeout,
            Action<string, bool>? onOutput,
            string? legendaryConfigPath)
        {
            // Katalog operacji naprawy leży pod biblioteką modów, pod katalogiem roboczym naprawy albo jest prywatnym
            // katalogiem operacji (zadeklarowanym prefiksem); konfiguracja użytkownika nigdy nie jest celem.
            var library = Path.TrimEndingDirectorySeparator(Path.GetFullPath(PathSettings.ModsInstallPath));
            var configPath = legendaryConfigPath == null
                ? null
                : Path.TrimEndingDirectorySeparator(Path.GetFullPath(legendaryConfigPath));
            var isAllowed =
                configPath != null &&
                (string.Equals(configPath, Path.TrimEndingDirectorySeparator(Path.GetFullPath(ProcessConfigDirectory ?? string.Empty)), StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(configPath, Path.TrimEndingDirectorySeparator(Path.GetFullPath(SeededConfigDirectory ?? string.Empty)), StringComparison.OrdinalIgnoreCase) ||
                 configPath.StartsWith(library + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                 _allowedConfigPrefixes.Any(prefix => configPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)));
            if (!isAllowed)
                return Task.FromResult(new LegendaryRunResult(
                    -1, ["symulacja odmawia pracy z konfiguracją użytkownika"]));

            Commands.Add(arguments);
            ConfigDirectories.Add(legendaryConfigPath);
            LastConfigDirectory = legendaryConfigPath;
            if (arguments.StartsWith("install", StringComparison.Ordinal) &&
                arguments.Contains(" --manifest ", StringComparison.Ordinal))
            {
                SessionCopiedBeforeInstall = File.Exists(Path.Combine(configPath!, "user.json"));
                MetadataCopiedBeforeInstall = File.Exists(Path.Combine(configPath!, "metadata", EpicAppId + ".json"));
            }
            if (FailInstall)
                return Task.FromResult(new LegendaryRunResult(1, ["ERROR: install failed"]));

            // legalny test nie zostawia pustego pliku: install z manifestem czyta plik ze ścieżki w komendzie.
            if (arguments.StartsWith("install", StringComparison.Ordinal) && !HasManifest(arguments))
                return Task.FromResult(new LegendaryRunResult(1, ["ERROR: manifest file not found"]));

            if (arguments.StartsWith("install", StringComparison.Ordinal))
            {
                var basePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ExtractQuotedAfter(arguments, "--base-path")));
                if (string.IsNullOrWhiteSpace(InstallTargetRoot))
                    return Task.FromResult(new LegendaryRunResult(1, ["ERROR: install target outside sandbox"]));
                var targetRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(InstallTargetRoot));
                if (!basePath.StartsWith(targetRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return Task.FromResult(new LegendaryRunResult(1, ["ERROR: install target outside sandbox"]));
                var gameRoot = Path.Combine(basePath, "AmongUs");
                Directory.CreateDirectory(gameRoot);
                File.WriteAllText(Path.Combine(gameRoot, "Among Us.exe"), "fiction vanilla");
                WriteFakeGameVersion(basePath, "epic", "2026.8.18");
            }

            // Wynik install = przyjęcie przypiętej wersji do rejestru (jak fake seedu); plik gry nie jest częścią
            // tej warstwy, więc przetestowany happy path instalacji Epic zostaje bez zmian.
            foreach (var seed in _seededManifests.Keys)
            {
                if (arguments.Contains(EpicAppId + "_" + seed + ".manifest", StringComparison.Ordinal))
                {
                    // Zarejestrowana komenda niesie ścieżkę przygotowanego manifestu (ta sama, której użyje produkcja).
                    Commands.Remove(arguments);
                    Commands.Add(_seededManifests[seed]);
                    break;
                }
            }

            return Task.FromResult(LegendaryRunResult.Success());
        }

        private static string ExtractQuotedAfter(string arguments, string flag)
        {
            var flagIndex = arguments.IndexOf(flag, StringComparison.Ordinal);
            var start = arguments.IndexOf('"', flagIndex);
            var end = arguments.IndexOf('"', start + 1);
            return arguments[(start + 1)..end];
        }
    }

    private sealed class RepairFakeDllInstaller : IDllModInstanceInstaller
    {
        public int InstallCallCount { get; private set; }
        public int FailuresRemaining { get; set; }
        public List<string?> InstalledNames { get; } = [];
        public bool EpicLayout { get; set; }

        /// <summary>Hak wstrzykiwany w trakcie instalacji DLL (symulacja innego procesu w newralgicznym momencie).</summary>
        public Action? OnInstall { get; set; }

        public Task<string?> InstallAsync(ModConfiguration dllMod, ModConfiguration targetMod, string platform)
        {
            InstallCallCount++;
            InstalledNames.Add(dllMod.ModName);
            OnInstall?.Invoke();
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                throw new InvalidOperationException("mod_instance_dll_install_failed");
            }

            var fileName = ModDownloadUrlBuilder.GetDllFileName(dllMod, platform);
            var root = EpicLayout ? Path.Combine(targetMod.InstallPath!, "AmongUs") : targetMod.InstallPath!;
            var directory = Path.Combine(root, dllMod.DllInstallPath ?? string.Empty);
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, fileName);
            File.WriteAllText(path, $"new:{dllMod.ModName}:{dllMod.ModVersion}");
            return Task.FromResult<string?>(path);
        }
    }

    /// <summary>Serwuje odpowiedź w stylu chunked: bez Content-Length, więc limit działa na strumieniu.</summary>
    private HttpResponseMessage CreateServedResponse(byte[] body, int? contentLength)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            RequestMessage = new HttpRequestMessage(HttpMethod.Get, "https://api.example.test/v2/resource")
        };
        response.Content = new StreamContent(new MemoryStream(body));
        response.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        if (contentLength.HasValue)
            response.Content.Headers.ContentLength = contentLength.Value;
        return response;
    }

    /// <summary>Synchronous progress reporting (Progress&lt;T&gt; posts to the sync context and would fire after the repair).</summary>
    private sealed class CallbackProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    private sealed class RepairHttpHandler : HttpMessageHandler
    {
        private int _requests;
        public Func<HttpRequestMessage, Task<HttpResponseMessage>> Response { get; set; } = null!;
        public int Requests => _requests;
        public List<string> RequestUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref _requests);
            RequestUris.Add(request.RequestUri?.AbsoluteUri ?? string.Empty);
            return Response(request);
        }
    }
}
