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
/// SUS-72 transza 5: ModInstanceInstaller.UpdateInstanceAsync, scenariusze SM-PCK-424, 431, 432, 433
/// (walidacja, wiersze DLL bez wydania, nieudane przywrócenie, nieudane usunięcie kopii).
/// Wszystko w katalogu tymczasowym, bez prawdziwej gry i bez AppData.
/// </summary>
public class ModInstanceInstallerUpdateGapTests : IDisposable
{
    private readonly TempDirectory _temp = new("update-gap");
    private readonly List<string> _locked = new();

    public void Dispose()
    {
        foreach (var path in _locked)
            Unlock(path);
        _temp.Dispose();
    }

    private async Task<(DatabaseService Db, ModInstanceRepository Repo)> OpenAsync()
    {
        var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        return (db, new ModInstanceRepository(db));
    }

    private string AddInstance(ModInstanceRepository repo, string id, string? installPath = null, bool createDir = true,
        string version = "old", string amongVersion = "old-game")
    {
        var path = installPath ?? Path.Combine(_temp.Path, id);
        if (createDir && !string.IsNullOrWhiteSpace(path))
        {
            Directory.CreateDirectory(path);
            File.WriteAllText(Path.Combine(path, "user.txt"), "keep");
        }
        repo.AddInstance(new ModInstance
        {
            InstanceId = id, DisplayName = "Instancja", BaseModId = 10, BaseModName = "Town of Us",
            FullModVersion = version, AmongVersion = amongVersion, Platform = "steam", InstallPath = path ?? string.Empty,
            Origin = "manual", CreatedAt = DateTime.UtcNow.ToString("O"), UpdatedAt = "2020-01-01T00:00:00.0000000Z"
        });
        return path!;
    }

    private static ModConfiguration NewFull(string? version = "5.6.0", string? among = "new-game")
    {
        var mod = ModInstanceInstallerTestsHelpers.CreateFullMod();
        mod.ModVersion = version;
        mod.AmongVersion = among;
        return mod;
    }

    private static Task Update(ModInstanceInstaller installer, string id, ModConfiguration? mod = null,
        IReadOnlyList<ModConfiguration>? catalog = null, string platform = "steam", IProgressReporter? progress = null,
        IDiagnosticsOutput? log = null) =>
        installer.UpdateInstanceAsync(id, mod ?? NewFull(), catalog ?? Array.Empty<ModConfiguration>(), platform, progress, log);

    // ---- SM-PCK-432: niepoprawna instancja odrzucona przed zmianą plików ----

    [Theory]
    [InlineData("dll")]
    [InlineData("Vanilla")]
    [InlineData("")]
    public async Task NonFullMod_IsRejectedBeforeAnyFileChange_SM_PCK_432(string modType)
    {
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        var path = AddInstance(repo, "a");
        var mod = NewFull();
        mod.ModType = modType;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Update(new ModInstanceInstaller(repo, new FakeFullModInstaller()), "a", mod));

        Assert.Equal("mod_instance_requires_full_mod", ex.Message);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(path, "user.txt")));
        Assert.Empty(Directory.GetDirectories(_temp.Path, "a.backup-*"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BlankPlatform_IsRejectedBeforeAnyFileChange_SM_PCK_432(string? platform)
    {
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        var path = AddInstance(repo, "a");

        var ex = await Assert.ThrowsAsync<ArgumentException>(() =>
            Update(new ModInstanceInstaller(repo, new FakeFullModInstaller()), "a", platform: platform!));

        Assert.Contains("mod_instance_platform_required", ex.Message);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(path, "user.txt")));
    }

    [Fact]
    public async Task NullUpdatedMod_Throws()
    {
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        AddInstance(repo, "a");

        await Assert.ThrowsAsync<ArgumentNullException>(() => new ModInstanceInstaller(repo, new FakeFullModInstaller())
            .UpdateInstanceAsync("a", null!, Array.Empty<ModConfiguration>(), "steam"));
    }

    [Fact]
    public async Task UnknownInstance_IsRejected_SM_PCK_432()
    {
        var (db, repo) = await OpenAsync();
        await using var _ = db;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Update(new ModInstanceInstaller(repo, new FakeFullModInstaller()), "nie-ma"));

        Assert.Equal("mod_instance_not_found", ex.Message);
    }

    [Fact]
    public async Task InstanceWithoutInstallPath_IsRejected_SM_PCK_432()
    {
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        AddInstance(repo, "a", installPath: "   ", createDir: false);
        var installer = new FakeFullModInstaller();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Update(new ModInstanceInstaller(repo, installer), "a"));

        Assert.Equal("mod_instance_missing_install_path", ex.Message);
        Assert.Equal(0, installer.InstallCallCount);
    }

    [Fact]
    public async Task InstallPathThatIsAFile_IsRejectedWithoutTouchingIt_SM_PCK_432()
    {
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        var filePath = Path.Combine(_temp.Path, "to-plik");
        File.WriteAllText(filePath, "dane");
        AddInstance(repo, "a", installPath: filePath, createDir: false);
        var installer = new FakeFullModInstaller();

        var ex = await Assert.ThrowsAsync<IOException>(() => Update(new ModInstanceInstaller(repo, installer), "a"));

        Assert.Equal("mod_instance_target_is_file", ex.Message);
        Assert.Equal("dane", File.ReadAllText(filePath));
        Assert.Equal(0, installer.InstallCallCount);
        Assert.Equal("old", repo.GetInstance("a")!.FullModVersion);
    }

    [Fact]
    public async Task FailedValidation_DoesNotLeaveTheInstanceLocked()
    {
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        var path = AddInstance(repo, "a");
        var installer = new ModInstanceInstaller(repo, new FakeFullModInstaller());
        var bad = NewFull();
        bad.ModType = "dll";
        await Assert.ThrowsAsync<InvalidOperationException>(() => Update(installer, "a", bad));

        await Update(installer, "a");

        Assert.Equal("5.6.0", repo.GetInstance("a")!.FullModVersion);
        Assert.False(File.Exists(Path.Combine(path, "user.txt")));
    }

    // ---- poprawna aktualizacja: wartości domyślne i porządki ----

    [Fact]
    public async Task MissingInstallDirectory_IsCreatedWithoutBackupOrJournal()
    {
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        var path = AddInstance(repo, "a", createDir: false);

        await Update(new ModInstanceInstaller(repo, new FakeFullModInstaller()), "a");

        Assert.True(File.Exists(Path.Combine(path, "Among Us.exe")));
        Assert.Empty(Directory.GetDirectories(_temp.Path, "a.backup-*"));
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));
        Assert.Equal("5.6.0", repo.GetInstance("a")!.FullModVersion);
    }

    [Fact]
    public async Task SuccessfulUpdate_RemovesBackupAndJournalAndStampsUpdatedAt()
    {
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        var path = AddInstance(repo, "a");

        await Update(new ModInstanceInstaller(repo, new FakeFullModInstaller()), "a");

        Assert.Empty(Directory.GetDirectories(_temp.Path, "a.backup-*"));
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));
        var stored = repo.GetInstance("a")!;
        Assert.Equal(("5.6.0", "new-game"), (stored.FullModVersion, stored.AmongVersion));
        Assert.NotEqual("2020-01-01T00:00:00.0000000Z", stored.UpdatedAt);
    }

    [Fact]
    public async Task UpdatedModWithoutVersion_FailsOnMapAndRollsBackEverything_BUG()
    {
        // BUG?: kod ma zapasowe "updatedFullMod.ModVersion ?? instance.FullModVersion", ale zapis mapy v2
        // (ModDownloadUrlBuilder.Build) rzuca ArgumentNullException dla moda bez wersji, więc zapas jest nieosiągalny.
        // Skutek jest bezpieczny (pełne wycofanie), a wpis katalogu bez wersji nie powinien istnieć, więc nie zmieniam kodu.
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        var path = AddInstance(repo, "a", version: "1.2.3", amongVersion: "game-1");
        // Budowanie adresu pobrania zależy od globalnego klienta API; test odtwarza stan bez niego.
        var previousClient = SUSModderApiClientProvider.TryGetDefault();
        SUSModderApiClientProvider.ResetForTests();
        try
        {
            await Assert.ThrowsAsync<ArgumentNullException>(() =>
                Update(new ModInstanceInstaller(repo, new FakeFullModInstaller()), "a", NewFull(version: null, among: null)));
        }
        finally
        {
            if (previousClient != null) SUSModderApiClientProvider.SetDefault(previousClient);
        }

        var stored = repo.GetInstance("a")!;
        Assert.Equal(("1.2.3", "game-1"), (stored.FullModVersion, stored.AmongVersion));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(path, "user.txt")));
        Assert.Empty(Directory.GetDirectories(_temp.Path, "a.backup-*"));
    }

    [Fact]
    public async Task UpdatedModWithoutGameVersion_KeepsStoredGameVersion()
    {
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        AddInstance(repo, "a", version: "1.2.3", amongVersion: "game-1");

        await Update(new ModInstanceInstaller(repo, new FakeFullModInstaller()), "a", NewFull(among: null));

        var stored = repo.GetInstance("a")!;
        Assert.Equal(("5.6.0", "game-1"), (stored.FullModVersion, stored.AmongVersion));
    }

    [Fact]
    public async Task SuccessfulUpdate_WritesInstallationMapV2WithNewVersion()
    {
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        var path = AddInstance(repo, "a");

        await Update(new ModInstanceInstaller(repo, new FakeFullModInstaller()), "a");

        var map = await InstallationMapManager.LoadInstallationMapAsync(path);
        Assert.NotNull(map);
        Assert.Equal("a", map!.InstanceId);
        Assert.Equal("5.6.0", map.FullMod.ModVersion);
        Assert.Equal("2.0", map.Version);
    }

    [Fact]
    public async Task Progress_StartsAtPreparingAndEndsAtDone()
    {
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        AddInstance(repo, "a");
        var reports = new List<(int Percent, string? Message)>();
        var progress = new Mock<IProgressReporter>();
        progress.Setup(p => p.Report(It.IsAny<int>(), It.IsAny<string?>())).Callback<int, string?>((p, m) => reports.Add((p, m)));

        await Update(new ModInstanceInstaller(repo, new FakeFullModInstaller()), "a", progress: progress.Object);

        Assert.Equal((5, "preparing"), reports.First());
        Assert.Equal((100, "done"), reports.Last());
    }

    // ---- instalator zgłasza sukces bez plików albo porażkę ----

    private sealed class ScriptedInstaller(Func<string, ModInstallResult> script) : IFullModInstanceInstaller
    {
        public int Calls { get; private set; }

        public Task<ModInstallResult> InstallAsync(ModConfiguration modConfig, string targetInstallPath, string platform,
            IProgressReporter progress, IDiagnosticsOutput log, ModManagerUserCallbacks userCallbacks,
            Action<string>? onSpeedUpdate = null)
        {
            Calls++;
            return Task.FromResult(script(targetInstallPath));
        }
    }

    [Fact]
    public async Task SuccessWithoutAnyFiles_IsRolledBackAsEmptyInstall()
    {
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        var path = AddInstance(repo, "a");
        var installer = new ModInstanceInstaller(repo, new ScriptedInstaller(_ => ModInstallResult.Succeeded()));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Update(installer, "a"));

        Assert.Equal("mod_instance_install_empty", ex.Message);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(path, "user.txt")));
        Assert.Equal("old", repo.GetInstance("a")!.FullModVersion);
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));
    }

    [Fact]
    public async Task FailureWithoutMessage_UsesGenericErrorCode()
    {
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        AddInstance(repo, "a");
        var installer = new ModInstanceInstaller(repo, new ScriptedInstaller(_ => new ModInstallResult { Success = false }));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Update(installer, "a"));

        Assert.Equal("mod_instance_install_failed", ex.Message);
    }

    [Fact]
    public async Task FailureMessageFromInstaller_IsPropagated_AndJournalIsRemoved()
    {
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        var path = AddInstance(repo, "a");
        var installer = new ModInstanceInstaller(repo, new ScriptedInstaller(_ => ModInstallResult.Failed("brak miejsca")));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Update(installer, "a"));

        Assert.Equal("brak miejsca", ex.Message);
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));
        Assert.Empty(Directory.GetDirectories(_temp.Path, "a.backup-*"));
    }

    [Fact]
    public async Task UpdateAfterAFailedUpdate_Succeeds()
    {
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        var path = AddInstance(repo, "a");
        var attempt = 0;
        var installer = new ModInstanceInstaller(repo, new ScriptedInstaller(target =>
        {
            if (++attempt == 1)
                return ModInstallResult.Failed("pierwsza próba");
            File.WriteAllText(Path.Combine(target, "Among Us.exe"), "");
            return ModInstallResult.Succeeded();
        }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Update(installer, "a"));

        await Update(installer, "a");

        Assert.Equal("5.6.0", repo.GetInstance("a")!.FullModVersion);
        Assert.True(File.Exists(Path.Combine(path, "Among Us.exe")));
    }

    // ---- SM-PCK-431 i 433: błędy sprzątania i przywracania ----

    private static bool RunningAsRoot => !OperatingSystem.IsWindows() && Environment.UserName == "root";

    /// <summary>Plik, którego nie da się skasować: zablokowany podkatalog (Linux) albo atrybut tylko do odczytu (Windows).</summary>
    private void Lock(string dir)
    {
        var file = Path.Combine(dir, "locked.txt");
        File.WriteAllText(file, "x");
        if (OperatingSystem.IsWindows())
            File.SetAttributes(file, FileAttributes.ReadOnly);
        else
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        _locked.Add(dir);
    }

    private static void Unlock(string dir)
    {
        try
        {
            foreach (var d in Directory.Exists(dir) ? Directory.GetDirectories(dir, "*", SearchOption.AllDirectories).Prepend(dir) : [])
            {
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(d, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                foreach (var f in Directory.GetFiles(d))
                    File.SetAttributes(f, FileAttributes.Normal);
            }
        }
        catch (Exception)
        {
            // best effort: sprzątanie katalogu tymczasowego
        }
    }

    [Fact]
    public async Task FailedRestore_ReportsBackupLocationAndKeepsBackupOnDisk_SM_PCK_431()
    {
        if (RunningAsRoot) return; // root omija blokadę uprawnień, scenariusz nie do odtworzenia
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        var path = AddInstance(repo, "a");
        var locked = Path.Combine(path, "ignored");
        // Instalator zostawia po sobie plik, którego nie da się skasować przy wycofaniu, i zgłasza porażkę.
        var installer = new ModInstanceInstaller(repo, new ScriptedInstaller(target =>
        {
            var dir = Path.Combine(target, "partial");
            Directory.CreateDirectory(dir);
            Lock(dir);
            return ModInstallResult.Failed("przerwano");
        }));

        var ex = await Assert.ThrowsAsync<IOException>(() => Update(installer, "a"));

        Assert.StartsWith("mod_instance_restore_failed: backup=", ex.Message);
        Assert.Contains("cause=przerwano", ex.Message);
        var backup = Assert.Single(Directory.GetDirectories(_temp.Path, "a.backup-*"));
        Assert.Contains(backup, ex.Message);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(backup, "user.txt")));
        Assert.IsType<AggregateException>(ex.InnerException);
        Assert.True(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));
        Assert.False(Directory.Exists(locked));
        // Baza nie dostała nowej wersji, więc nie było czego cofać.
        Assert.Equal("old", repo.GetInstance("a")!.FullModVersion);
    }

    [Fact]
    public async Task FailedBackupDeletion_AfterSuccess_OnlyLogsAWarning_SM_PCK_433()
    {
        if (RunningAsRoot) return;
        var (db, repo) = await OpenAsync();
        await using var _ = db;
        var path = AddInstance(repo, "a");
        var locked = Path.Combine(path, "zablokowane");
        Directory.CreateDirectory(locked);
        Lock(locked); // po przeniesieniu do kopii skasowanie tej kopii się nie uda
        var log = new RecordingDiagnosticsOutput();

        await Update(new ModInstanceInstaller(repo, new FakeFullModInstaller()), "a", log: log);

        Assert.Equal("5.6.0", repo.GetInstance("a")!.FullModVersion);
        Assert.True(File.Exists(Path.Combine(path, "Among Us.exe")));
        Assert.Contains(log.Lines, l => l.Contains("Nie udało się usunąć kopii"));
        Assert.Single(Directory.GetDirectories(_temp.Path, "a.backup-*"));
    }

    // ---- SM-PCK-424: wiersze DLL bez zgodnego wydania ----

    private async Task<(ModInstanceRepository Repo, string Path, ModInstanceInstallerTestsHelpers.FakeDllInstaller Dll, DatabaseService Db)>
        InstanceWithDllRowAsync(string id = "a")
    {
        var (db, repo) = await OpenAsync();
        var path = AddInstance(repo, id);
        repo.AddDll(new ModInstanceDll
        {
            InstanceId = id, DllModId = 20, DllName = "AleLuduMod", DllVersion = "2.0",
            InstalledPath = Path.Combine("BepInEx", "plugins", "AleLuduMod.dll"), CreatedAt = DateTime.UtcNow.ToString("O")
        });
        return (repo, path, new ModInstanceInstallerTestsHelpers.FakeDllInstaller(), db);
    }

    private static DllReleaseResolver Resolver(int status, string? version = "2.5", string? relation = "upgrade")
    {
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(a => a.ResolveDllReleaseAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string?>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<DllResolveDto>
            {
                StatusCode = status,
                Data = status == 200 && version != null ? new DllResolveDto { Version = version } : null,
                Meta = new SusModderApiMeta { Relation = relation }
            });
        return new DllReleaseResolver(api.Object);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(500)]
    public async Task DllRowWithoutCompatibleRelease_IsRemovedAndBackupKept_SM_PCK_424(int status)
    {
        var (repo, path, dll, db) = await InstanceWithDllRowAsync();
        await using var _ = db;
        var installer = new ModInstanceInstaller(repo, new FakeFullModInstaller(), dll,
            InstallationMapManager.SaveInstallationMapAsync, Resolver(status));

        await Update(installer, "a", catalog: [ModInstanceInstallerTestsHelpers.CreateDllMod()]);

        Assert.Empty(repo.GetDlls("a"));
        Assert.Equal(0, dll.InstallCallCount);
        Assert.Equal("5.6.0", repo.GetInstance("a")!.FullModVersion);
        // Kopia poprzedniej wersji jest jedynym źródłem niepowrócionych dodatków.
        Assert.Single(Directory.GetDirectories(_temp.Path, "a.backup-*"));
    }

    [Fact]
    public async Task DllResolvedAndInstalled_RowIsRestoredAndBackupRemoved()
    {
        var (repo, path, dll, db) = await InstanceWithDllRowAsync();
        await using var _ = db;
        var installer = new ModInstanceInstaller(repo, new FakeFullModInstaller(), dll,
            InstallationMapManager.SaveInstallationMapAsync, Resolver(200, "2.5"));

        await Update(installer, "a", catalog: [ModInstanceInstallerTestsHelpers.CreateDllMod()]);

        Assert.Equal(1, dll.InstallCallCount);
        Assert.Equal("2.5", Assert.Single(repo.GetDlls("a")).DllVersion);
        Assert.Empty(Directory.GetDirectories(_temp.Path, "a.backup-*"));
    }

    private sealed class ThrowingDllInstaller : IDllModInstanceInstaller
    {
        public Task<string?> InstallAsync(ModConfiguration dllMod, ModConfiguration targetMod, string platform) =>
            throw new IOException("dysk pełny");
    }

    [Fact]
    public async Task DllInstallThrows_RowIsRemovedBackupKeptAndUpdateStillSucceeds()
    {
        var (repo, path, _, db) = await InstanceWithDllRowAsync();
        await using var _ = db;
        var log = new RecordingDiagnosticsOutput();
        var installer = new ModInstanceInstaller(repo, new FakeFullModInstaller(), new ThrowingDllInstaller(),
            InstallationMapManager.SaveInstallationMapAsync, Resolver(200, "2.5"));

        await Update(installer, "a", catalog: [ModInstanceInstallerTestsHelpers.CreateDllMod()], log: log);

        Assert.Empty(repo.GetDlls("a"));
        Assert.Equal("5.6.0", repo.GetInstance("a")!.FullModVersion);
        Assert.Single(Directory.GetDirectories(_temp.Path, "a.backup-*"));
        Assert.Contains(log.Lines, l => l.Contains("dysk pełny"));
    }

    [Fact]
    public async Task WithoutDllInstaller_RowsStayAndBackupIsDeleted_BUG()
    {
        // BUG?: bez instalatora DLL (konstruktor testowy, w aplikacji instalator jest zawsze wstrzykiwany)
        // wiersze dodatków zostają w bazie, mimo że pliki DLL nie wróciły, a kopia poprzedniej wersji jest kasowana.
        // W produkcji gałąź jest nieosiągalna, więc nie zmieniam kodu; test opisuje stan obecny.
        var (repo, path, _, db) = await InstanceWithDllRowAsync();
        await using var _ = db;
        var installer = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        await Update(installer, "a", catalog: [ModInstanceInstallerTestsHelpers.CreateDllMod()]);

        Assert.Single(repo.GetDlls("a"));
        Assert.Empty(Directory.GetDirectories(_temp.Path, "a.backup-*"));
    }
}
