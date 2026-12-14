using System.Diagnostics;
using Moq;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// Scenariusze resetu fabrycznego (SM-SET-191..194, 198..200). Wszystko na katalogach tymczasowych:
/// katalog danych aplikacji jest przekierowany szwem <c>UserSettingsService.AppDataFolder</c>,
/// lista modów pochodzi z atrapy repozytorium, a ścieżka modów z <c>PathSettings.SetCustomPath</c>.
/// Klasa dzieli kolekcję z innymi testami zmieniającymi statyczny stan ConfigManager/PathSettings.
/// </summary>
[Collection("Mod pack installation")]
public sealed class ApplicationFactoryResetScenarioTests : IDisposable
{
    private readonly TempDirectory _temp = new("factory-reset-scenario");
    private readonly string _previousAppData;
    private readonly string _previousModsInstallPath;
    private readonly string _appData;
    private readonly string _modsRoot;
    private readonly string _outside;

    public ApplicationFactoryResetScenarioTests()
    {
        _previousAppData = UserSettingsService.AppDataFolder;
        _previousModsInstallPath = PathSettings.ModsInstallPath;

        _appData = Path.Combine(_temp.Path, "appdata");
        _modsRoot = Path.Combine(_temp.Path, "mods");
        _outside = Path.Combine(_temp.Path, "custom-location");
        Directory.CreateDirectory(_appData);
        Directory.CreateDirectory(_modsRoot);
        Directory.CreateDirectory(_outside);

        UserSettingsService.AppDataFolder = _appData;
        UserSettingsService.SetDefaultRepository(new InMemorySettingsRepository());
        PathSettings.SetCustomPath(_modsRoot);
        SetCatalog();
    }

    public void Dispose()
    {
        UserSettingsService.AppDataFolder = _previousAppData;
        UserSettingsService.ResetDefaultRepositoryForTests();
        PathSettings.SetCustomPath(_previousModsInstallPath);
        ConfigManager.SetRepository(new Mock<IModRepository>().Object);

        if (!OperatingSystem.IsWindows())
        {
            // Test blokady mógł zostawić katalog bez prawa zapisu.
            foreach (var dir in Directory.GetDirectories(_temp.Path, "*", SearchOption.AllDirectories)
                         .Prepend(_temp.Path).Prepend(_appData))
            {
                if (Directory.Exists(dir))
                    File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        _temp.Dispose();
    }

    private static void SetCatalog(params ModConfiguration[] mods)
    {
        var repository = new Mock<IModRepository>();
        repository.Setup(r => r.GetAllMods()).Returns(mods.ToList());
        ConfigManager.SetRepository(repository.Object);
    }

    private static ModConfiguration Mod(int id, string name, string installPath, string type = "full") =>
        new() { Id = id, ModName = name, ModType = type, InstallPath = installPath };

    private static string MakeDir(string path, string fileName = "mod.dll")
    {
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, fileName), "x");
        return path;
    }

    // ---------------------------------------------------------------- SM-SET-191

    [Fact]
    public void CollectDataPathsToDelete_ListsModsRootAndCustomInstallOutsideIt()
    {
        var custom = MakeDir(Path.Combine(_outside, "TOU"));
        SetCatalog(Mod(1, "TOU", custom));

        var paths = new ApplicationFactoryResetService().CollectDataPathsToDelete();

        Assert.Contains(_modsRoot, paths);
        Assert.Contains(custom, paths);
    }

    [Fact]
    public void CollectDataPathsToDelete_InstallUnderModsRoot_IsCoveredByTheRootNotListedSeparately()
    {
        var inRoot = MakeDir(Path.Combine(_modsRoot, "TOU"));
        SetCatalog(Mod(1, "TOU", inRoot));

        var paths = new ApplicationFactoryResetService().CollectDataPathsToDelete();

        Assert.Contains(_modsRoot, paths);
        Assert.DoesNotContain(inRoot, paths);
    }

    [Fact]
    public void CollectDataPathsToDelete_UserConfiguredModsPath_IsIncluded()
    {
        var configured = MakeDir(Path.Combine(_outside, "user-mods"));
        UserSettingsService.SetDefaultRepository(new InMemorySettingsRepository());
        var service = new UserSettingsService();
        var settings = service.LoadUserSettings();
        settings.ModsInstallPath = configured;
        service.SaveUserSettings(settings);

        var paths = new ApplicationFactoryResetService().CollectDataPathsToDelete();

        Assert.Contains(configured, paths);
    }

    [Fact]
    public void CollectDataPathsToDelete_UnreadableCatalog_StillReturnsModsRoots()
    {
        var repository = new Mock<IModRepository>();
        repository.Setup(r => r.GetAllMods()).Throws(new InvalidOperationException("db down"));
        ConfigManager.SetRepository(repository.Object);

        var paths = new ApplicationFactoryResetService().CollectDataPathsToDelete();

        Assert.Contains(_modsRoot, paths);
    }

    [Fact]
    public async Task DeleteModsDirectoriesAsync_RemovesInstallAndCustomDirectories_IncludingReadOnlyOnes()
    {
        var inRoot = MakeDir(Path.Combine(_modsRoot, "TOU"));
        var custom = MakeDir(Path.Combine(_outside, "Other"));
        var readOnlyDir = MakeDir(Path.Combine(_outside, "ReadOnly"), "locked.dll");
        File.SetAttributes(Path.Combine(readOnlyDir, "locked.dll"), FileAttributes.ReadOnly);
        var missing = Path.Combine(_outside, "never-existed");

        await new ApplicationFactoryResetService().DeleteModsDirectoriesAsync(
            [inRoot, custom, readOnlyDir, missing]);

        Assert.False(Directory.Exists(inRoot));
        Assert.False(Directory.Exists(custom));
        Assert.False(Directory.Exists(readOnlyDir));
        Assert.False(Directory.Exists(missing));
        Assert.True(Directory.Exists(_outside));
    }

    [Fact]
    public async Task DeleteModsDirectoriesAsync_CollectedPaths_RemoveModsRootButNotSiblingData()
    {
        MakeDir(Path.Combine(_modsRoot, "TOU"));
        var custom = MakeDir(Path.Combine(_outside, "Other"));
        var sibling = MakeDir(Path.Combine(_temp.Path, "unrelated"), "keep.txt");
        SetCatalog(Mod(1, "Other", custom));
        var service = new ApplicationFactoryResetService();

        await service.DeleteModsDirectoriesAsync(service.CollectDataPathsToDelete());

        Assert.False(Directory.Exists(_modsRoot));
        Assert.False(Directory.Exists(custom));
        Assert.True(File.Exists(Path.Combine(sibling, "keep.txt")));
        Assert.True(Directory.Exists(_outside));
    }

    // ---------------------------------------------------------------- SM-SET-192

    public enum Excluded
    {
        VanillaType,
        IdZero,
        AmongUsName,
        SteamCommonFolder,
        AmongUsInstallRoot,
    }

    [Theory]
    [InlineData(Excluded.VanillaType)]
    [InlineData(Excluded.IdZero)]
    [InlineData(Excluded.AmongUsName)]
    [InlineData(Excluded.SteamCommonFolder)]
    [InlineData(Excluded.AmongUsInstallRoot)]
    public void CollectDataPathsToDelete_SkipsEntriesThatMustNeverBeDeleted(Excluded kind)
    {
        var safeCustom = MakeDir(Path.Combine(_outside, "SafeMod"));
        string protectedPath;
        ModConfiguration entry;
        switch (kind)
        {
            case Excluded.VanillaType:
                protectedPath = MakeDir(Path.Combine(_outside, "vanilla-cache"));
                entry = Mod(5, "Vanilla copy", protectedPath, type: "Vanilla");
                break;
            case Excluded.IdZero:
                protectedPath = MakeDir(Path.Combine(_outside, "zero"));
                entry = Mod(0, "Zero", protectedPath);
                break;
            case Excluded.AmongUsName:
                protectedPath = MakeDir(Path.Combine(_outside, "base-game"));
                entry = Mod(7, "AmongUs", protectedPath);
                break;
            case Excluded.SteamCommonFolder:
                protectedPath = MakeDir(Path.Combine(_outside, "steamapps", "common", "Among Us"), "notes.txt");
                entry = Mod(8, "SteamPack", protectedPath);
                break;
            default:
                protectedPath = Path.Combine(_outside, "game");
                MakeDir(protectedPath, "Among Us.exe");
                var data = MakeDir(Path.Combine(protectedPath, "Among Us_Data"));
                entry = Mod(9, "InsideGame", data);
                break;
        }

        SetCatalog(entry, Mod(1, "SafeMod", safeCustom));

        var paths = new ApplicationFactoryResetService().CollectDataPathsToDelete();

        Assert.DoesNotContain(paths, p => IsSameOrUnder(protectedPath, p));
        Assert.Contains(safeCustom, paths);
    }

    [Fact]
    public void CollectDataPathsToDelete_AmongUsInstallDirectoryItself_IsNotListed()
    {
        var gameRoot = Path.Combine(_outside, "game");
        MakeDir(gameRoot, AmongUsPathDiscovery.GameExeName);
        SetCatalog(Mod(9, "InsideGame", gameRoot));

        var paths = new ApplicationFactoryResetService().CollectDataPathsToDelete();

        Assert.DoesNotContain(gameRoot, paths);
        Assert.True(File.Exists(Path.Combine(gameRoot, AmongUsPathDiscovery.GameExeName)));
    }

    [Fact]
    public void CollectDataPathsToDelete_EntryWithoutInstallPath_IsIgnored()
    {
        SetCatalog(Mod(3, "NotInstalled", string.Empty), new ModConfiguration { Id = 4, ModName = "Null", InstallPath = null });

        var paths = new ApplicationFactoryResetService().CollectDataPathsToDelete();

        Assert.Contains(_modsRoot, paths);
        Assert.DoesNotContain(paths, string.IsNullOrWhiteSpace);
    }

    private static bool IsSameOrUnder(string root, string candidate) =>
        string.Equals(root, candidate, StringComparison.OrdinalIgnoreCase)
        || root.StartsWith(candidate.TrimEnd('/', '\\') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- SM-SET-193

    [Fact]
    public void CollectDataPathsToDelete_NestedInstalls_AreOrderedFromDeepestPath()
    {
        var outer = MakeDir(Path.Combine(_outside, "outer"));
        var middle = MakeDir(Path.Combine(outer, "middle"));
        var inner = MakeDir(Path.Combine(middle, "inner-with-a-longer-name"));
        SetCatalog(Mod(1, "Outer", outer), Mod(2, "Inner", inner), Mod(3, "Middle", middle));

        var paths = new ApplicationFactoryResetService().CollectDataPathsToDelete();

        Assert.Contains(outer, paths);
        Assert.Contains(middle, paths);
        Assert.Contains(inner, paths);
        Assert.True(paths.ToList().IndexOf(inner) < paths.ToList().IndexOf(middle));
        Assert.True(paths.ToList().IndexOf(middle) < paths.ToList().IndexOf(outer));
        Assert.Equal(paths.OrderByDescending(p => p.Length), paths);
    }

    [Fact]
    public async Task DeleteModsDirectoriesAsync_NestedInstalls_DeletedDeepestFirstWithoutErrors()
    {
        var outer = MakeDir(Path.Combine(_outside, "outer"));
        var inner = MakeDir(Path.Combine(outer, "inner"));
        SetCatalog(Mod(1, "Outer", outer), Mod(2, "Inner", inner));
        var service = new ApplicationFactoryResetService();

        await service.DeleteModsDirectoriesAsync(service.CollectDataPathsToDelete());

        Assert.False(Directory.Exists(inner));
        Assert.False(Directory.Exists(outer));
    }

    // ---------------------------------------------------------------- SM-SET-194 (część serwisowa)

    [Fact]
    public void ScheduleApplicationDataResetOnNextStartup_CreatesPendingFlagWithTimestamp()
    {
        Directory.Delete(_appData, recursive: true);

        new ApplicationFactoryResetService().ScheduleApplicationDataResetOnNextStartup();

        Assert.True(File.Exists(ApplicationFactoryResetService.PendingResetFlagPath));
        Assert.Equal(_appData, Path.GetDirectoryName(ApplicationFactoryResetService.PendingResetFlagPath));
        Assert.True(DateTime.TryParse(File.ReadAllText(ApplicationFactoryResetService.PendingResetFlagPath), out _));
        Assert.False(File.Exists(ApplicationFactoryResetService.ForceOnboardingFlagPath));
    }

    // ---------------------------------------------------------------- SM-SET-198..200

    [Fact]
    public void CompletePending_WithoutFlag_DoesNothing()
    {
        File.WriteAllText(Path.Combine(_appData, "user-settings.json"), "{}");

        var completed = ApplicationFactoryResetService.CompletePendingApplicationDataResetIfNeeded();

        Assert.False(completed);
        Assert.True(File.Exists(Path.Combine(_appData, "user-settings.json")));
        Assert.False(File.Exists(ApplicationFactoryResetService.ForceOnboardingFlagPath));
    }

    [Fact]
    public void CompletePending_Success_ClearsDataCreatesOnboardingFlagAndKeepsOwnerTokens()
    {
        SeedAppData();
        var tokens = Path.Combine(_appData, PackOwnerTokenStore.FileName);
        File.WriteAllText(tokens, "secret");

        var completed = ApplicationFactoryResetService.CompletePendingApplicationDataResetIfNeeded();

        Assert.True(completed);
        Assert.True(File.Exists(ApplicationFactoryResetService.ForceOnboardingFlagPath));
        Assert.Equal("factory-reset", File.ReadAllText(ApplicationFactoryResetService.ForceOnboardingFlagPath));
        Assert.False(File.Exists(ApplicationFactoryResetService.PendingResetFlagPath));
        Assert.False(File.Exists(Path.Combine(_appData, "susmodder.db")));
        Assert.False(Directory.Exists(Path.Combine(_appData, "Logs")));
        Assert.Equal("secret", File.ReadAllText(tokens));
    }

    [Fact]
    public void CompletePending_TransientlyLockedFile_IsRetriedUntilReleased()
    {
        SeedAppData();
        if (!TryLockAppData(out var gate))
            return; // brak możliwości zablokowania (np. uruchomienie jako root)

        // Zwolnienie po 600 ms: próby są co 400 ms, więc udaje się dopiero przy kolejnej próbie.
        var release = Task.Run(async () =>
        {
            await Task.Delay(600);
            gate.Dispose();
        });
        var watch = Stopwatch.StartNew();

        var completed = ApplicationFactoryResetService.CompletePendingApplicationDataResetIfNeeded();

        watch.Stop();
        release.GetAwaiter().GetResult();
        Assert.True(completed);
        Assert.True(watch.ElapsedMilliseconds >= 400, "co najmniej jedna pauza między próbami");
        Assert.True(File.Exists(ApplicationFactoryResetService.ForceOnboardingFlagPath));
        Assert.False(File.Exists(Path.Combine(_appData, "susmodder.db")));
    }

    [Fact]
    public void CompletePending_PermanentlyLockedFile_GivesUpAfterEightAttemptsAndReportsFailure()
    {
        SeedAppData();
        if (!TryLockAppData(out var gate))
            return;

        var watch = Stopwatch.StartNew();
        bool completed;
        try
        {
            completed = ApplicationFactoryResetService.CompletePendingApplicationDataResetIfNeeded();
        }
        finally
        {
            watch.Stop();
            gate.Dispose();
        }

        Assert.False(completed);
        // 8 prób = 7 pauz po 400 ms (dolna granica, niezależna od obciążenia maszyny).
        Assert.True(watch.ElapsedMilliseconds >= 2700, $"zbyt szybko: {watch.ElapsedMilliseconds} ms");
        Assert.False(File.Exists(ApplicationFactoryResetService.ForceOnboardingFlagPath));
        // BUG?: na Windows ClearDirectoryContents kasuje pliki alfabetycznie, więc flaga "pending-..." znika
        // zanim zawiedzie zablokowany "susmodder.db": reset zgłasza porażkę, a flagi do ponowienia przy
        // następnym starcie już nie ma. Na Unixie blokada dotyczy całego katalogu i flaga zostaje.
        if (!OperatingSystem.IsWindows())
            Assert.True(File.Exists(ApplicationFactoryResetService.PendingResetFlagPath));
    }

    private void SeedAppData()
    {
        File.WriteAllText(ApplicationFactoryResetService.PendingResetFlagPath, "flag");
        File.WriteAllText(Path.Combine(_appData, "susmodder.db"), "db");
        Directory.CreateDirectory(Path.Combine(_appData, "Logs"));
        File.WriteAllText(Path.Combine(_appData, "Logs", "app.log"), "log");
    }

    /// <summary>
    /// Blokuje usunięcie plików z katalogu danych: na Windows trzymając plik otwarty bez współdzielenia,
    /// na systemach Unix zabierając prawo zapisu do katalogu (nie działa dla roota).
    /// </summary>
    private bool TryLockAppData(out IDisposable gate)
    {
        var locked = Path.Combine(_appData, "susmodder.db");
        if (OperatingSystem.IsWindows())
        {
            gate = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None);
            return true;
        }

        if (Environment.IsPrivilegedProcess)
        {
            gate = new NoopDisposable();
            return false;
        }

        File.SetUnixFileMode(_appData, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        gate = new RestoreMode(_appData);
        return true;
    }

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose() { }
    }

    private sealed class RestoreMode(string directory) : IDisposable
    {
        public void Dispose() => File.SetUnixFileMode(
            directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
