using System.Text.Json;
using Moq;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Services;

/// <summary>SUS-4: współbieżność i odzysk aktualizacji instancji zestawu.</summary>
public class ModInstanceInstallerUpdateRecoveryTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    [Fact]
    public async Task SecondUpdateOfSameInstanceIsRefusedWhileFirstRuns()
    {
        await using var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var repo = new ModInstanceRepository(db);
        var installPath = CreateInstance(repo, "concurrent", "old");
        var installer = new GatedInstaller();
        var service = new ModInstanceInstaller(repo, installer);

        var first = service.UpdateInstanceAsync("concurrent", NewVersion(), Array.Empty<ModConfiguration>(), "steam");
        await installer.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateInstanceAsync("concurrent", NewVersion(), Array.Empty<ModConfiguration>(), "steam"));
        Assert.Equal("mod_instance_update_in_progress", ex.Message);

        installer.Release.SetResult();
        await first;
        Assert.Equal(1, installer.Calls);
        Assert.Equal("5.6.0", repo.GetInstance("concurrent")!.FullModVersion);
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(installPath)));

        // Po zakończeniu blokada jest zwolniona.
        await service.UpdateInstanceAsync("concurrent", NewVersion(), Array.Empty<ModConfiguration>(), "steam");
        Assert.Equal(2, installer.Calls);
    }

    [Fact]
    public async Task InterruptedUncommittedUpdateRestoresBackupAndKeepsPartialFiles()
    {
        await using var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var repo = new ModInstanceRepository(db);
        var installPath = CreateInstance(repo, "crashed", "old");
        var backup = SimulateCrash(installPath, "crashed", phase: "installing", newVersion: "5.6.0");
        var service = new ModInstanceInstaller(repo, new FailingInstaller());

        // Nowa próba też się nie uda - dzięki temu widać stan po domknięciu przerwanej aktualizacji.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateInstanceAsync("crashed", NewVersion(), Array.Empty<ModConfiguration>(), "steam"));

        Assert.Equal("old", File.ReadAllText(Path.Combine(installPath, "user.txt")));
        Assert.False(Directory.Exists(backup));
        var recovery = Assert.Single(Directory.GetDirectories(_temp.Path, "crashed.recovery-*"));
        Assert.Equal("partial", File.ReadAllText(Path.Combine(recovery, "partial.txt")));
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(installPath)));
        Assert.Equal("old", repo.GetInstance("crashed")!.FullModVersion);
    }

    [Theory]
    [InlineData("committed")]
    [InlineData("installing")] // crash między zapisem w bazie a zapisem fazy
    public async Task InterruptedCommittedUpdateKeepsNewFilesAndBackup(string phase)
    {
        await using var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var repo = new ModInstanceRepository(db);
        var installPath = CreateInstance(repo, "committed", "5.6.0");
        var backup = SimulateCrash(installPath, "committed", phase, newVersion: "5.6.0", oldVersion: "old");
        var service = new ModInstanceInstaller(repo, new FailingInstaller());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.UpdateInstanceAsync("committed", NewVersion(), Array.Empty<ModConfiguration>(), "steam"));

        // Pliki nowej wersji wróciły po nieudanej próbie, a kopia przerwanej aktualizacji nie zniknęła.
        Assert.Equal("partial", File.ReadAllText(Path.Combine(installPath, "partial.txt")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(backup, "user.txt")));
        Assert.Empty(Directory.GetDirectories(_temp.Path, "committed.recovery-*"));
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(installPath)));
    }

    [Fact]
    public async Task UnreadableJournalBlocksUpdateWithoutTouchingFiles()
    {
        await using var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var repo = new ModInstanceRepository(db);
        var installPath = CreateInstance(repo, "corrupt", "old");
        File.WriteAllText(Path.Combine(installPath, "user.txt"), "current");
        File.WriteAllText(ModInstanceInstaller.UpdateJournalPath(installPath), "{not json");
        var installer = new GatedInstaller();
        installer.Release.SetResult();
        var service = new ModInstanceInstaller(repo, installer);

        var ex = await Assert.ThrowsAsync<IOException>(() =>
            service.UpdateInstanceAsync("corrupt", NewVersion(), Array.Empty<ModConfiguration>(), "steam"));

        Assert.StartsWith("mod_instance_update_recovery_required", ex.Message);
        Assert.Equal(0, installer.Calls);
        Assert.Equal("current", File.ReadAllText(Path.Combine(installPath, "user.txt")));
        Assert.Empty(Directory.GetDirectories(_temp.Path, "corrupt.backup-*"));
    }

    [Fact]
    public async Task JournalPointingOutsideInstanceIsRejected()
    {
        await using var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var repo = new ModInstanceRepository(db);
        var installPath = CreateInstance(repo, "foreign", "old");
        var foreign = Path.Combine(_temp.Path, "someone-else");
        Directory.CreateDirectory(foreign);
        File.WriteAllText(ModInstanceInstaller.UpdateJournalPath(installPath), JsonSerializer.Serialize(
            new { InstanceId = "foreign", BackupPath = foreign, OldVersion = "old", Phase = "installing" }));
        var service = new ModInstanceInstaller(repo, new FailingInstaller());

        await Assert.ThrowsAsync<IOException>(() =>
            service.UpdateInstanceAsync("foreign", NewVersion(), Array.Empty<ModConfiguration>(), "steam"));

        Assert.True(Directory.Exists(foreign));
        Assert.Equal("old", File.ReadAllText(Path.Combine(installPath, "user.txt")));
    }

    [Fact]
    public async Task MissingDllInCatalogKeepsBackupOfPreviousVersion()
    {
        await using var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var repo = new ModInstanceRepository(db);
        var installPath = CreateInstance(repo, "dll-missing", "old");
        repo.AddDll(new ModInstanceDll
        {
            InstanceId = "dll-missing", DllModId = 20, DllName = "AleLuduMod", DllVersion = "2.0",
            InstalledPath = "old.dll", CreatedAt = DateTime.UtcNow.ToString("O")
        });
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller(),
            new ModInstanceInstallerTestsHelpers.FakeDllInstaller());

        await service.UpdateInstanceAsync("dll-missing", NewVersion(), Array.Empty<ModConfiguration>(), "steam");

        var backup = Assert.Single(Directory.GetDirectories(_temp.Path, "dll-missing.backup-*"));
        Assert.Equal("old", File.ReadAllText(Path.Combine(backup, "user.txt")));
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(installPath)));
        Assert.Equal("5.6.0", repo.GetInstance("dll-missing")!.FullModVersion);
    }

    [Fact]
    public async Task CompensatingWriteRestoresOriginalUpdatedAt()
    {
        await using var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var real = new ModInstanceRepository(db);
        CreateInstance(real, "stamp", "old");
        var originalUpdatedAt = real.GetInstance("stamp")!.UpdatedAt;
        var repo = new Mock<IModInstanceRepository>();
        repo.Setup(r => r.GetInstance("stamp")).Returns(() => real.GetInstance("stamp"));
        repo.Setup(r => r.GetDlls("stamp")).Returns(() => real.GetDlls("stamp"));
        // Zapis dochodzi do bazy, ale wywołanie kończy się błędem (np. zerwane połączenie po commicie).
        repo.Setup(r => r.UpdateInstance(It.IsAny<ModInstance>()))
            .Callback<ModInstance>(i => real.UpdateInstance(i))
            .Throws(new IOException("after commit"));
        repo.Setup(r => r.RestoreInstance(It.IsAny<ModInstance>()))
            .Callback<ModInstance>(i => real.RestoreInstance(i));
        var service = new ModInstanceInstaller(repo.Object, new FakeFullModInstaller());

        await Assert.ThrowsAsync<IOException>(() =>
            service.UpdateInstanceAsync("stamp", NewVersion(), Array.Empty<ModConfiguration>(), "steam"));

        var stored = real.GetInstance("stamp")!;
        Assert.Equal("old", stored.FullModVersion);
        Assert.Equal(originalUpdatedAt, stored.UpdatedAt);
    }

    private string CreateInstance(ModInstanceRepository repo, string id, string version)
    {
        var installPath = Path.Combine(_temp.Path, id);
        Directory.CreateDirectory(installPath);
        File.WriteAllText(Path.Combine(installPath, "user.txt"), "old");
        repo.AddInstance(new ModInstance
        {
            InstanceId = id, DisplayName = id, BaseModId = 10, BaseModName = "Town of Us",
            FullModVersion = version, AmongVersion = version == "old" ? "old-game" : "2025.1",
            Platform = "steam", InstallPath = installPath, Origin = "manual",
            CreatedAt = "2026-01-01T00:00:00.0000000Z", UpdatedAt = "2026-01-02T00:00:00.0000000Z"
        });
        return installPath;
    }

    /// <summary>Stan po kill procesu w trakcie instalacji: stare pliki w kopii, częściowe w katalogu.</summary>
    private static string SimulateCrash(string installPath, string id, string phase, string newVersion, string oldVersion = "old")
    {
        var backup = installPath + ".backup-" + Guid.NewGuid().ToString("N");
        Directory.Move(installPath, backup);
        Directory.CreateDirectory(installPath);
        File.WriteAllText(Path.Combine(installPath, "partial.txt"), "partial");
        File.WriteAllText(ModInstanceInstaller.UpdateJournalPath(installPath), JsonSerializer.Serialize(new
        {
            InstanceId = id, BackupPath = backup, OldVersion = oldVersion, OldAmongVersion = "old-game",
            NewVersion = newVersion, NewAmongVersion = "2025.1", Phase = phase
        }));
        return backup;
    }

    private static ModConfiguration NewVersion() => new()
    {
        Id = 10, ModName = "Town of Us", ModType = "full", ModVersion = "5.6.0", AmongVersion = "2025.1",
        GitHubRepoOrLink = "https://example.test/tou.zip"
    };

    private sealed class GatedInstaller : IFullModInstanceInstaller
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Calls;

        public async Task<ModInstallResult> InstallAsync(ModConfiguration modConfig, string targetInstallPath,
            string platform, IProgressReporter progress, IDiagnosticsOutput log,
            ModManagerUserCallbacks userCallbacks, Action<string>? onSpeedUpdate = null)
        {
            Interlocked.Increment(ref Calls);
            Entered.TrySetResult();
            await Release.Task;
            File.WriteAllText(Path.Combine(targetInstallPath, "Among Us.exe"), "new");
            return ModInstallResult.Succeeded();
        }
    }

    private sealed class FailingInstaller : IFullModInstanceInstaller
    {
        public Task<ModInstallResult> InstallAsync(ModConfiguration modConfig, string targetInstallPath,
            string platform, IProgressReporter progress, IDiagnosticsOutput log,
            ModManagerUserCallbacks userCallbacks, Action<string>? onSpeedUpdate = null)
            => Task.FromResult(ModInstallResult.Failed("install error"));
    }

    public void Dispose()
    {
        try { _temp.Dispose(); } catch { }
    }
}
