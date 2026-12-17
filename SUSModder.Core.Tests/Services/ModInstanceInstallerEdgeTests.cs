using System.Text.Json;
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
/// SUS-72 (D): scenariusze błędów instalacji, aktualizacji, odzysku i usuwania instancji zestawu.
/// Wszystko na katalogach tymczasowych i atrapach instalatorów.
/// </summary>
public class ModInstanceInstallerEdgeTests : IDisposable
{
    private readonly TempDirectory _temp = new("instance-edge");
    private readonly string _previousModsInstallPath = PathSettings.ModsInstallPath;

    public ModInstanceInstallerEdgeTests() => PathSettings.SetCustomPath(_temp.Path);

    // ---------- pomocnicze ----------

    private async Task<(ModInstanceRepository Repo, DatabaseService Db)> RepoAsync()
    {
        var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        return (new ModInstanceRepository(db), db);
    }

    private string AddInstance(ModInstanceRepository repo, string id, string version = "old", bool createDir = true)
    {
        var installPath = Path.Combine(_temp.Path, id);
        if (createDir)
        {
            Directory.CreateDirectory(installPath);
            File.WriteAllText(Path.Combine(installPath, "user.txt"), "old");
        }
        repo.AddInstance(new ModInstance
        {
            InstanceId = id, DisplayName = id, BaseModId = 10, BaseModName = "Town of Us",
            FullModVersion = version, AmongVersion = "old-game", Platform = "steam",
            InstallPath = installPath, Origin = "manual",
            CreatedAt = "2026-01-01T00:00:00.0000000Z", UpdatedAt = "2026-01-02T00:00:00.0000000Z"
        });
        return installPath;
    }

    private static ModConfiguration NewVersion() => new()
    {
        Id = 10, ModName = "Town of Us", ModType = "full", ModVersion = "5.6.0", AmongVersion = "2025.1",
        GitHubRepoOrLink = "https://example.test/tou.zip"
    };

    private static Task UpdateAsync(ModInstanceInstaller service, string id, ModConfiguration? mod = null, string platform = "steam") =>
        service.UpdateInstanceAsync(id, mod ?? NewVersion(), Array.Empty<ModConfiguration>(), platform);

    private static string[] Names(string dir) =>
        Directory.GetFileSystemEntries(dir).Select(Path.GetFileName).OrderBy(n => n).ToArray()!;

    /// <summary>Atrapa instalatora sterowana delegatem; zapisuje też do katalogu docelowego, jeśli trzeba.</summary>
    private sealed class ScriptedInstaller(Func<string, Task<ModInstallResult>> script) : IFullModInstanceInstaller
    {
        public int Calls;
        public Task<ModInstallResult> InstallAsync(ModConfiguration modConfig, string targetInstallPath, string platform,
            IProgressReporter progress, IDiagnosticsOutput log, ModManagerUserCallbacks userCallbacks,
            Action<string>? onSpeedUpdate = null)
        {
            Calls++;
            return script(targetInstallPath);
        }
    }

    // ---------- walidacja wejścia aktualizacji ----------

    [Fact]
    public async Task Update_NonFullMod_IsRefusedBeforeAnyFileIsMoved()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "validate");
        var installer = new ScriptedInstaller(_ => Task.FromResult(ModInstallResult.Succeeded()));
        var service = new ModInstanceInstaller(repo, installer);
        var dll = NewVersion();
        dll.ModType = "dll";

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateAsync(service, "validate", dll));

        Assert.Equal("mod_instance_requires_full_mod", ex.Message);
        Assert.Equal(0, installer.Calls);
        Assert.Equal("old", File.ReadAllText(Path.Combine(path, "user.txt")));
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public async Task Update_BlankPlatform_IsRefused(string platform)
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "platform");
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        await Assert.ThrowsAsync<ArgumentException>(() => UpdateAsync(service, "platform", platform: platform));

        Assert.Equal("old", File.ReadAllText(Path.Combine(path, "user.txt")));
    }

    [Fact]
    public async Task Update_UnknownInstance_Throws()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateAsync(service, "nope"));

        Assert.Equal("mod_instance_not_found", ex.Message);
    }

    [Fact]
    public async Task Update_InstanceWithoutInstallPath_Throws_AndLockIsReleased()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        AddInstance(repo, "nopath", createDir: false);
        var row = repo.GetInstance("nopath")!;
        row.InstallPath = "";
        repo.RestoreInstance(row);
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        var first = await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateAsync(service, "nopath"));
        var second = await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateAsync(service, "nopath"));

        Assert.Equal("mod_instance_missing_install_path", first.Message);
        // Po błędzie blokada współbieżności jest zwolniona, więc nie wraca "in_progress".
        Assert.Equal("mod_instance_missing_install_path", second.Message);
    }

    [Fact]
    public async Task Update_TargetIsRegularFile_IsRefusedAndFileSurvives()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "isfile", createDir: false);
        File.WriteAllText(path, "i am a file");
        var installer = new ScriptedInstaller(_ => Task.FromResult(ModInstallResult.Succeeded()));
        var service = new ModInstanceInstaller(repo, installer);

        var ex = await Assert.ThrowsAsync<IOException>(() => UpdateAsync(service, "isfile"));

        Assert.Equal("mod_instance_target_is_file", ex.Message);
        Assert.Equal(0, installer.Calls);
        Assert.Equal("i am a file", File.ReadAllText(path));
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));
        Assert.Equal("old", repo.GetInstance("isfile")!.FullModVersion);
    }

    // ---------- aktualizacja: brak katalogu, anulowanie, sukces pozorny ----------

    [Fact]
    public async Task Update_MissingDirectory_InstallsFreshWithoutJournalOrBackup()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "fresh", createDir: false);
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        await UpdateAsync(service, "fresh");

        Assert.True(File.Exists(Path.Combine(path, "Among Us.exe")));
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));
        Assert.Empty(Directory.GetDirectories(_temp.Path, "fresh.backup-*"));
        Assert.Equal("5.6.0", repo.GetInstance("fresh")!.FullModVersion);
    }

    [Fact]
    public async Task Update_MissingDirectory_InstallFailureLeavesNothingBehind()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "fresh-fail", createDir: false);
        var service = new ModInstanceInstaller(repo, new ScriptedInstaller(target =>
        {
            File.WriteAllText(Path.Combine(target, "partial.txt"), "partial");
            return Task.FromResult(ModInstallResult.Failed("disk full"));
        }));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateAsync(service, "fresh-fail"));

        Assert.Equal("disk full", ex.Message);
        // Brak katalogu przed aktualizacją = brak kopii; rollback usuwa tylko to, co powstało podczas nieudanej instalacji.
        Assert.False(Directory.Exists(path));
        Assert.Equal("old", repo.GetInstance("fresh-fail")!.FullModVersion);
    }

    [Fact]
    public async Task Update_CancelledMidInstall_RestoresOldFilesAndDatabase()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "cancel");
        using var cts = new CancellationTokenSource();
        var service = new ModInstanceInstaller(repo, new ScriptedInstaller(target =>
        {
            File.WriteAllText(Path.Combine(target, "partial.txt"), "partial");
            cts.Cancel();
            cts.Token.ThrowIfCancellationRequested();
            return Task.FromResult(ModInstallResult.Succeeded());
        }));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => UpdateAsync(service, "cancel"));

        Assert.Equal(new[] { "user.txt" }, Names(path));
        Assert.Equal("old", File.ReadAllText(Path.Combine(path, "user.txt")));
        Assert.Empty(Directory.GetDirectories(_temp.Path, "cancel.backup-*"));
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));
        var stored = repo.GetInstance("cancel")!;
        Assert.Equal("old", stored.FullModVersion);
        Assert.Equal("2026-01-02T00:00:00.0000000Z", stored.UpdatedAt);
    }

    [Fact]
    public async Task Update_FailureThenSecondAttempt_IsNotBlockedByLock()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        AddInstance(repo, "retry");
        int calls = 0;
        var service = new ModInstanceInstaller(repo, new ScriptedInstaller(target =>
        {
            if (++calls == 1) return Task.FromResult(ModInstallResult.Failed("net down"));
            File.WriteAllText(Path.Combine(target, "Among Us.exe"), "new");
            return Task.FromResult(ModInstallResult.Succeeded());
        }));

        await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateAsync(service, "retry"));
        await UpdateAsync(service, "retry");

        Assert.Equal("5.6.0", repo.GetInstance("retry")!.FullModVersion);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Update_BackupVanishesDuringRollback_ReportsRestoreFailedAndKeepsJournal()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "lost-backup");
        var service = new ModInstanceInstaller(repo, new ScriptedInstaller(target =>
        {
            // Ktoś (np. antywirus, użytkownik) usuwa kopię w trakcie instalacji.
            foreach (var backup in Directory.GetDirectories(_temp.Path, "lost-backup.backup-*"))
                Directory.Delete(backup, recursive: true);
            return Task.FromResult(ModInstallResult.Failed("install error"));
        }));

        var ex = await Assert.ThrowsAsync<IOException>(() => UpdateAsync(service, "lost-backup"));

        Assert.StartsWith("mod_instance_restore_failed: backup=", ex.Message);
        Assert.Contains("cause=install error", ex.Message);
        Assert.IsType<AggregateException>(ex.InnerException);
        // Dziennik zostaje, żeby kolejna próba nie zainstalowała w pusty cel po cichu.
        Assert.True(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));

        var next = await Assert.ThrowsAsync<IOException>(() => UpdateAsync(service, "lost-backup"));
        Assert.StartsWith("mod_instance_update_recovery_required: backup_missing=", next.Message);
        Assert.Equal("old", repo.GetInstance("lost-backup")!.FullModVersion);
    }

    [Fact]
    public async Task Update_InstallerReportsSuccessButWritesNothing_RestoresPreviousFilesAndFails()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "empty-success");
        var service = new ModInstanceInstaller(repo, new ScriptedInstaller(_ => Task.FromResult(ModInstallResult.Succeeded())));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateAsync(service, "empty-success"));

        // Jak w ModInstallTransaction: sukces bez plików to porażka, kopia wraca, baza zostaje przy starej wersji.
        Assert.Equal("mod_instance_install_empty", ex.Message);
        Assert.Equal("old", File.ReadAllText(Path.Combine(path, "user.txt")));
        Assert.Equal(new[] { "user.txt" }, Names(path));
        Assert.Empty(Directory.GetDirectories(_temp.Path, "empty-success.backup-*"));
        Assert.Equal("old", repo.GetInstance("empty-success")!.FullModVersion);
    }

    [Fact]
    public async Task Update_Success_NewMapDescribesNewVersionAndKeepsInstanceIdentity()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "map-ok");
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        await UpdateAsync(service, "map-ok");

        var map = (await InstallationMapManager.LoadInstallationMapAsync(path))!;
        Assert.Equal("map-ok", map.InstanceId);
        Assert.Equal("5.6.0", map.FullMod!.ModVersion);
        Assert.Equal("2025.1", map.FullMod.AmongVersion);
        Assert.Equal(path, map.FullMod.InstallPath);
        Assert.False(File.Exists(Path.Combine(path, "user.txt")));
    }

    // ---------- odzysk z dziennika ----------

    private string Crash(string installPath, string id, string phase, string? backupName = null,
        string oldVersion = "old", string newVersion = "5.6.0", string oldAmong = "old-game", string newAmong = "2025.1",
        bool createPartial = true)
    {
        var backup = backupName ?? installPath + ".backup-" + Guid.NewGuid().ToString("N");
        Directory.Move(installPath, backup);
        if (createPartial)
        {
            Directory.CreateDirectory(installPath);
            File.WriteAllText(Path.Combine(installPath, "partial.txt"), "partial");
        }
        File.WriteAllText(ModInstanceInstaller.UpdateJournalPath(installPath), JsonSerializer.Serialize(new
        {
            InstanceId = id, BackupPath = backup, OldVersion = oldVersion, OldAmongVersion = oldAmong,
            NewVersion = newVersion, NewAmongVersion = newAmong, Phase = phase
        }));
        return backup;
    }

    private ModInstanceInstaller Failing(ModInstanceRepository repo) =>
        new(repo, new ScriptedInstaller(_ => Task.FromResult(ModInstallResult.Failed("install error"))));

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("")]
    public async Task Recovery_UnusableJournalContent_BlocksUpdateAndKeepsEverything(string content)
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "bad-journal");
        File.WriteAllText(ModInstanceInstaller.UpdateJournalPath(path), content);
        var installer = new ScriptedInstaller(_ => Task.FromResult(ModInstallResult.Succeeded()));
        var service = new ModInstanceInstaller(repo, installer);

        var ex = await Assert.ThrowsAsync<IOException>(() => UpdateAsync(service, "bad-journal"));

        Assert.StartsWith("mod_instance_update_recovery_required", ex.Message);
        Assert.Equal(0, installer.Calls);
        Assert.Equal("old", File.ReadAllText(Path.Combine(path, "user.txt")));
        Assert.Equal(content, File.ReadAllText(ModInstanceInstaller.UpdateJournalPath(path)));
        Assert.Empty(Directory.GetDirectories(_temp.Path, "bad-journal.backup-*"));
    }

    [Fact]
    public async Task Recovery_JournalOfAnotherInstance_IsRejected()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "mine");
        var backup = path + ".backup-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(backup);
        File.WriteAllText(Path.Combine(backup, "theirs.txt"), "theirs");
        File.WriteAllText(ModInstanceInstaller.UpdateJournalPath(path), JsonSerializer.Serialize(new
        {
            InstanceId = "someone-else", BackupPath = backup, OldVersion = "old", Phase = "installing"
        }));

        await Assert.ThrowsAsync<IOException>(() => UpdateAsync(Failing(repo), "mine"));

        Assert.Equal("old", File.ReadAllText(Path.Combine(path, "user.txt")));
        Assert.Equal("theirs", File.ReadAllText(Path.Combine(backup, "theirs.txt")));
    }

    [Theory]
    [InlineData(".backup")]            // bez myślnika i GUID-a
    [InlineData(".backup-short")]      // zły sufiks
    [InlineData(".recovery-20260101000000")] // katalog odzyskiwania to nie kopia aktualizacji
    public async Task Recovery_BackupPathNotMatchingUpdateBackupNaming_IsRejected(string suffix)
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "naming");
        var backup = path + suffix;
        Directory.CreateDirectory(backup);
        File.WriteAllText(Path.Combine(backup, "keep.txt"), "keep");
        File.WriteAllText(ModInstanceInstaller.UpdateJournalPath(path), JsonSerializer.Serialize(new
        {
            InstanceId = "naming", BackupPath = backup, OldVersion = "old", Phase = "installing"
        }));

        await Assert.ThrowsAsync<IOException>(() => UpdateAsync(Failing(repo), "naming"));

        Assert.Equal("keep", File.ReadAllText(Path.Combine(backup, "keep.txt")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(path, "user.txt")));
    }

    [Fact]
    public async Task Recovery_BackupMissingButInstallDirExists_DropsJournalWithoutTouchingFiles()
    {
        // Proces przerwano przed przeniesieniem katalogu do kopii: pliki są nietknięte.
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "early-crash");
        var backup = path + ".backup-" + Guid.NewGuid().ToString("N");
        File.WriteAllText(ModInstanceInstaller.UpdateJournalPath(path), JsonSerializer.Serialize(new
        {
            InstanceId = "early-crash", BackupPath = backup, OldVersion = "old", OldAmongVersion = "old-game",
            NewVersion = "5.6.0", NewAmongVersion = "2025.1", Phase = "installing"
        }));

        await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateAsync(Failing(repo), "early-crash"));

        Assert.Equal("old", File.ReadAllText(Path.Combine(path, "user.txt")));
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));
        Assert.Empty(Directory.GetDirectories(_temp.Path, "early-crash.recovery-*"));
    }

    [Fact]
    public async Task Recovery_BackupAndInstallDirBothMissing_RefusesInsteadOfInstallingIntoEmptyTarget()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "total-loss");
        var backup = Crash(path, "total-loss", "installing", createPartial: false);
        Directory.Delete(backup, recursive: true);
        var installer = new ScriptedInstaller(_ => Task.FromResult(ModInstallResult.Succeeded()));

        var ex = await Assert.ThrowsAsync<IOException>(() => UpdateAsync(new ModInstanceInstaller(repo, installer), "total-loss"));

        Assert.StartsWith("mod_instance_update_recovery_required: backup_missing=", ex.Message);
        Assert.Equal(0, installer.Calls);
        Assert.True(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));
    }

    [Fact]
    public async Task Recovery_EmptyInstallDir_IsReplacedByBackupWithoutRecoveryFolder()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "empty-target");
        Crash(path, "empty-target", "installing", createPartial: false);
        Directory.CreateDirectory(path);

        await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateAsync(Failing(repo), "empty-target"));

        Assert.Equal("old", File.ReadAllText(Path.Combine(path, "user.txt")));
        Assert.Empty(Directory.GetDirectories(_temp.Path, "empty-target.recovery-*"));
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));
    }

    [Fact]
    public async Task Recovery_TargetBecameAFile_IsRefusedAndKeepsBackup()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "became-file");
        var backup = Crash(path, "became-file", "installing", createPartial: false);
        File.WriteAllText(path, "stray file");

        var ex = await Assert.ThrowsAsync<IOException>(() => UpdateAsync(Failing(repo), "became-file"));

        Assert.StartsWith("mod_instance_update_recovery_required: target_is_file=", ex.Message);
        Assert.Equal("old", File.ReadAllText(Path.Combine(backup, "user.txt")));
        Assert.Equal("stray file", File.ReadAllText(path));
        Assert.True(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));
    }

    [Fact]
    public async Task Recovery_SameVersionReinstall_RestoresBackupBecauseDatabaseCannotProveCommit()
    {
        // Reinstalacja tej samej wersji: para wersji w bazie nie zmienia się, więc "installing" = niezatwierdzone.
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "same-version", version: "5.6.0");
        var row = repo.GetInstance("same-version")!;
        row.AmongVersion = "2025.1";
        repo.RestoreInstance(row);
        Crash(path, "same-version", "installing", oldVersion: "5.6.0", newVersion: "5.6.0", oldAmong: "2025.1", newAmong: "2025.1");

        await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateAsync(Failing(repo), "same-version"));

        Assert.Equal("old", File.ReadAllText(Path.Combine(path, "user.txt")));
        Assert.Single(Directory.GetDirectories(_temp.Path, "same-version.recovery-*"));
    }

    [Fact]
    public async Task Recovery_CommittedPhaseWithBackupAlreadyGone_JustRemovesJournal()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "done");
        var row = repo.GetInstance("done")!;
        row.FullModVersion = "5.6.0";
        repo.RestoreInstance(row);
        var backup = Crash(path, "done", "committed");
        Directory.Delete(backup, recursive: true);

        await Assert.ThrowsAsync<InvalidOperationException>(() => UpdateAsync(Failing(repo), "done"));

        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));
        // Nowe (częściowe) pliki poprzedniej aktualizacji zostały: nic nie wskazuje, że mają zniknąć.
        Assert.Equal("partial", File.ReadAllText(Path.Combine(path, "partial.txt")));
    }

    [Fact]
    public async Task Update_JournalIsWrittenBeforeFilesMoveAndRemovedAfterSuccess()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "journal-life");
        string? seenPhase = null;
        string? seenBackup = null;
        var service = new ModInstanceInstaller(repo, new ScriptedInstaller(target =>
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(ModInstanceInstaller.UpdateJournalPath(path)));
            seenPhase = doc.RootElement.GetProperty("Phase").GetString();
            seenBackup = doc.RootElement.GetProperty("BackupPath").GetString();
            File.WriteAllText(Path.Combine(target, "Among Us.exe"), "new");
            return Task.FromResult(ModInstallResult.Succeeded());
        }));

        await UpdateAsync(service, "journal-life");

        Assert.Equal("installing", seenPhase);
        Assert.StartsWith(path + ".backup-", seenBackup);
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(path) + ".tmp"));
        Assert.False(Directory.Exists(seenBackup));
    }

    [Fact]
    public async Task Update_StaleTempJournalFromInterruptedWrite_IsIgnoredAndOverwritten()
    {
        // Crash w połowie zapisu dziennika zostawia tylko plik .tmp; to nie jest dziennik, a pliki są nietknięte.
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "stale-tmp");
        var tmp = ModInstanceInstaller.UpdateJournalPath(path) + ".tmp";
        File.WriteAllText(tmp, "{\"InstanceId\":\"stale-t");
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        await UpdateAsync(service, "stale-tmp");

        Assert.Equal("5.6.0", repo.GetInstance("stale-tmp")!.FullModVersion);
        Assert.False(File.Exists(tmp));
        Assert.False(File.Exists(ModInstanceInstaller.UpdateJournalPath(path)));
    }

    [Fact]
    public async Task Update_JournalCannotBeWritten_RefusesBeforeMovingAnyFile()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "no-journal");
        // Katalog w miejscu pliku dziennika: zapis kończy się błędem, zanim cokolwiek przeniesiono do kopii.
        Directory.CreateDirectory(ModInstanceInstaller.UpdateJournalPath(path));
        var installer = new ScriptedInstaller(_ => Task.FromResult(ModInstallResult.Succeeded()));
        var service = new ModInstanceInstaller(repo, installer);

        await Assert.ThrowsAnyAsync<Exception>(() => UpdateAsync(service, "no-journal"));

        Assert.Equal(0, installer.Calls);
        Assert.Equal("old", File.ReadAllText(Path.Combine(path, "user.txt")));
        Assert.Empty(Directory.GetDirectories(_temp.Path, "no-journal.backup-*"));
        Assert.Equal("old", repo.GetInstance("no-journal")!.FullModVersion);
    }

    // ---------- instalacja nowej instancji ----------

    [Fact]
    public async Task InstallNew_InstallerFailure_ThrowsAndAddsNoRow()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var target = Path.Combine(_temp.Path, "new-fail");
        var service = new ModInstanceInstaller(repo, new ScriptedInstaller(dir =>
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "partial.zip"), "half");
            return Task.FromResult(ModInstallResult.Failed("no space left on device"));
        }));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.InstallFullModInstanceAsync(
            NewVersion(), "Name", "steam", requestedInstallPath: target));

        Assert.Equal("no space left on device", ex.Message);
        Assert.Empty(repo.GetAllInstances());
        // Katalog stworzony przez nieudaną próbę znika, więc ponowna instalacja w to samo miejsce nie kończy się target_not_empty.
        Assert.False(Directory.Exists(target));
        var retry = await Assert.ThrowsAsync<InvalidOperationException>(() => service.InstallFullModInstanceAsync(
            NewVersion(), "Name", "steam", requestedInstallPath: target));
        Assert.Equal("no space left on device", retry.Message);
    }

    [Fact]
    public async Task InstallNew_AddInstanceFails_CleansDirectoryCreatedByThisRun()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        using (var trigger = db.GetConnection().CreateCommand())
        {
            trigger.CommandText = "CREATE TRIGGER fail_add BEFORE INSERT ON mod_instances BEGIN SELECT RAISE(FAIL, 'add failed'); END;";
            trigger.ExecuteNonQuery();
        }
        var target = Path.Combine(_temp.Path, "add-fail");
        var service = new ModInstanceInstaller(repo, new ScriptedInstaller(dir =>
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "mod.dll"), "x");
            return Task.FromResult(ModInstallResult.Succeeded());
        }));

        await Assert.ThrowsAnyAsync<Exception>(() => service.InstallFullModInstanceAsync(
            NewVersion(), "Name", "steam", requestedInstallPath: target));

        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public async Task InstallNew_ParallelInstallToSameDirectory_SecondIsRejectedAndDoesNotTouchFirstFiles()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var target = Path.Combine(_temp.Path, "parallel");
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var service = new ModInstanceInstaller(repo, new ScriptedInstaller(async dir =>
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "first.dll"), "x");
            started.SetResult();
            await release.Task;
            return ModInstallResult.Failed("first failed");
        }));
        var first = service.InstallFullModInstanceAsync(NewVersion(), "Name", "steam", requestedInstallPath: target);
        await started.Task;

        var ex = await Assert.ThrowsAsync<IOException>(() => service.InstallFullModInstanceAsync(
            NewVersion(), "Name", "steam", requestedInstallPath: target));

        Assert.Equal("mod_instance_target_not_empty", ex.Message);
        Assert.True(File.Exists(Path.Combine(target, "first.dll")));
        release.SetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public async Task InstallNew_InstallerFailure_PreExistingEmptyDir_IsEmptiedButKept()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var target = Path.Combine(_temp.Path, "pre-existing");
        Directory.CreateDirectory(target);
        var service = new ModInstanceInstaller(repo, new ScriptedInstaller(dir =>
        {
            File.WriteAllText(Path.Combine(dir, "partial.zip"), "half");
            return Task.FromResult(ModInstallResult.Failed("boom"));
        }));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.InstallFullModInstanceAsync(
            NewVersion(), "Name", "steam", requestedInstallPath: target));

        Assert.True(Directory.Exists(target));
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    [Fact]
    public async Task InstallNew_InstallerThrows_PropagatesAndAddsNoRow()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var service = new ModInstanceInstaller(repo, new ScriptedInstaller(_ => throw new IOException("There is not enough space on the disk.")));

        var ex = await Assert.ThrowsAsync<IOException>(() => service.InstallFullModInstanceAsync(
            NewVersion(), "Name", "steam", requestedInstallPath: Path.Combine(_temp.Path, "disk-full")));

        Assert.Contains("not enough space", ex.Message);
        Assert.Empty(repo.GetAllInstances());
    }

    [Fact]
    public async Task InstallNew_TargetIsFile_IsRefusedAndInstallerNotCalled()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var target = Path.Combine(_temp.Path, "a-file");
        File.WriteAllText(target, "data");
        var installer = new ScriptedInstaller(_ => Task.FromResult(ModInstallResult.Succeeded()));
        var service = new ModInstanceInstaller(repo, installer);

        var ex = await Assert.ThrowsAsync<IOException>(() => service.InstallFullModInstanceAsync(
            NewVersion(), "Name", "steam", requestedInstallPath: target));

        Assert.Equal("mod_instance_target_is_file", ex.Message);
        Assert.Equal(0, installer.Calls);
        Assert.Equal("data", File.ReadAllText(target));
    }

    [Theory]
    [InlineData("dll", "Name", "steam", typeof(InvalidOperationException))]
    [InlineData("full", "  ", "steam", typeof(ArgumentException))]
    [InlineData("full", "Name", " ", typeof(ArgumentException))]
    public async Task InstallNew_InvalidArguments_AreRefusedBeforeTouchingDisk(string type, string name, string platform, Type expected)
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var installer = new ScriptedInstaller(_ => Task.FromResult(ModInstallResult.Succeeded()));
        var service = new ModInstanceInstaller(repo, installer);
        var mod = NewVersion();
        mod.ModType = type;

        await Assert.ThrowsAsync(expected, () => service.InstallFullModInstanceAsync(mod, name, platform));

        Assert.Equal(0, installer.Calls);
        Assert.Empty(repo.GetAllInstances());
    }

    [Fact]
    public async Task InstallNew_TrimsNameAndLowercasesPlatform()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        var instance = await service.InstallFullModInstanceAsync(NewVersion(), "  My Pack  ", " Epic ",
            requestedInstallPath: Path.Combine(_temp.Path, "trim"));

        Assert.Equal("My Pack", instance.DisplayName);
        Assert.Equal("epic", instance.Platform);
    }

    [Fact]
    public async Task InstallNew_MapSaveFails_NormalOriginRollsBackRowAndCleansDirectory()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var target = Path.Combine(_temp.Path, "no-map");
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller(), null, (_, _) => throw new IOException("map write failed"));

        await Assert.ThrowsAsync<IOException>(() => service.InstallFullModInstanceAsync(
            NewVersion(), "Name", "steam", requestedInstallPath: target));

        // Wpis bez mapy własności nie zostaje w bazie, a katalog stworzony przez próbę nie blokuje ponowienia.
        Assert.Empty(repo.GetAllInstances());
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public async Task InstallNew_MapSaveFails_RepairOriginRemovesRowAndWrapsError()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller(), null, (_, _) => throw new IOException("map write failed"));

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => service.InstallFullModInstanceAsync(
            NewVersion(), "Name", "steam", origin: ModInstanceOrigins.RepairInProgress,
            requestedInstallPath: Path.Combine(_temp.Path, "repair-map")));

        Assert.Equal("RepairInstallationMapSaveException", ex.GetType().Name);
        Assert.Empty(repo.GetAllInstances());
    }

    // ---------- instalacja w istniejącym folderze (naprawa) ----------

    [Fact]
    public async Task InstallIntoExisting_FolderOwnedByAnotherInstance_IsRefusedWithoutInstalling()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "pending");
        await InstallationMapManager.SaveInstallationMapAsync(path, new InstallationMap { InstanceId = "somebody-else" });
        var installer = new ScriptedInstaller(_ => Task.FromResult(ModInstallResult.Succeeded()));
        var service = new ModInstanceInstaller(repo, installer);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.InstallFullModIntoExistingAsync(
            NewVersion(), repo.GetInstance("pending")!, path));

        Assert.Equal("mod_instance_delete_map_mismatch", ex.Message);
        Assert.Equal(0, installer.Calls);
        Assert.Equal("old", File.ReadAllText(Path.Combine(path, "user.txt")));
    }

    [Fact]
    public async Task InstallIntoExisting_LinkInsideFolder_IsRefusedWithoutInstalling()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "linked");
        var outside = Path.Combine(_temp.Path, "outside");
        Directory.CreateDirectory(outside);
        try { Directory.CreateSymbolicLink(Path.Combine(path, "link"), outside); }
        catch (UnauthorizedAccessException) { return; }
        catch (IOException) { return; }
        catch (PlatformNotSupportedException) { return; }
        var installer = new ScriptedInstaller(_ => Task.FromResult(ModInstallResult.Succeeded()));
        var service = new ModInstanceInstaller(repo, installer);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.InstallFullModIntoExistingAsync(
            NewVersion(), repo.GetInstance("linked")!, path));

        Assert.Equal("mod_pack_repair_path_is_link", ex.Message);
        Assert.Equal(0, installer.Calls);
        Assert.Empty(Directory.GetFileSystemEntries(outside));
    }

    [Fact]
    public async Task InstallIntoExisting_InstallerFailure_DoesNotChangeRow()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "repair-fail");
        var service = new ModInstanceInstaller(repo, new ScriptedInstaller(_ => Task.FromResult(ModInstallResult.Failed("boom"))));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.InstallFullModIntoExistingAsync(
            NewVersion(), repo.GetInstance("repair-fail")!, path));

        var stored = repo.GetInstance("repair-fail")!;
        Assert.Equal("old", stored.FullModVersion);
        Assert.Equal("2026-01-02T00:00:00.0000000Z", stored.UpdatedAt);
    }

    // ---------- DLL ----------

    [Fact]
    public async Task InstallDll_WithoutDllInstaller_Throws()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        AddInstance(repo, "dll-none");
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.InstallDllToInstanceAsync(ModInstanceInstallerTestsHelpers.CreateDllMod(), "dll-none", "steam"));

        Assert.Equal("mod_instance_dll_service_required", ex.Message);
    }

    [Fact]
    public async Task InstallDll_FullModPassedAsDll_AndUnknownInstance_AreRefused()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        AddInstance(repo, "dll-bad");
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller(), new ModInstanceInstallerTestsHelpers.FakeDllInstaller());

        var notDll = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.InstallDllToInstanceAsync(NewVersion(), "dll-bad", "steam"));
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.InstallDllToInstanceAsync(ModInstanceInstallerTestsHelpers.CreateDllMod(), "ghost", "steam"));

        Assert.Equal("mod_instance_requires_dll_mod", notDll.Message);
        Assert.Equal("mod_instance_not_found", missing.Message);
        Assert.Empty(repo.GetDlls("dll-bad"));
    }

    private sealed class NullPathDllInstaller : IDllModInstanceInstaller
    {
        public Task<string?> InstallAsync(ModConfiguration dllMod, ModConfiguration targetMod, string platform) =>
            Task.FromResult<string?>(null);
    }

    [Fact]
    public async Task InstallDll_InstallerReturnsNoPath_AddsNoRowAndKeepsExistingOne()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        AddInstance(repo, "dll-null");
        repo.AddDll(new ModInstanceDll { InstanceId = "dll-null", DllModId = 20, DllName = "AleLuduMod", DllVersion = "1.0", InstalledPath = "a.dll", CreatedAt = "x" });
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller(), new NullPathDllInstaller());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.InstallDllToInstanceAsync(ModInstanceInstallerTestsHelpers.CreateDllMod(), "dll-null", "steam"));

        Assert.Equal("mod_instance_dll_install_failed", ex.Message);
        Assert.Equal("1.0", Assert.Single(repo.GetDlls("dll-null")).DllVersion);
    }

    [Fact]
    public async Task InstallDll_Twice_ReplacesRowInsteadOfDuplicating()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        AddInstance(repo, "dll-twice");
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller(), new ModInstanceInstallerTestsHelpers.FakeDllInstaller());
        var v1 = ModInstanceInstallerTestsHelpers.CreateDllMod();
        var v2 = ModInstanceInstallerTestsHelpers.CreateDllMod();
        v2.ModVersion = "3.0";

        await service.InstallDllToInstanceAsync(v1, "dll-twice", "steam");
        await service.InstallDllToInstanceAsync(v2, "dll-twice", "steam");

        Assert.Equal("3.0", Assert.Single(repo.GetDlls("dll-twice")).DllVersion);
    }

    // ---------- usuwanie ----------

    [Fact]
    public async Task Delete_CorruptMap_FailsClosedAndKeepsFilesAndRow()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "del-corrupt");
        File.WriteAllText(Path.Combine(path, ".susmodder-install.json"), "{broken");
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        await Assert.ThrowsAnyAsync<Exception>(() => service.DeleteInstanceAsync("del-corrupt", deleteFiles: true));

        Assert.Equal("old", File.ReadAllText(Path.Combine(path, "user.txt")));
        Assert.NotNull(repo.GetInstance("del-corrupt"));
    }

    [Fact]
    public async Task Delete_WithoutDeletingFiles_KeepsFolderAndRemovesRow()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "del-row");
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        await service.DeleteInstanceAsync("del-row", deleteFiles: false);

        Assert.Equal("old", File.ReadAllText(Path.Combine(path, "user.txt")));
        Assert.Null(repo.GetInstance("del-row"));
    }

    [Fact]
    public async Task Delete_FilesOnly_KeepsRowForRepair()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "del-files");
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        await service.DeleteInstanceAsync("del-files", deleteFiles: true, deleteRow: false);

        Assert.False(Directory.Exists(path));
        Assert.NotNull(repo.GetInstance("del-files"));
    }

    [Fact]
    public async Task Delete_UnknownInstance_Throws()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteInstanceAsync("ghost", true));

        Assert.Equal("mod_instance_not_found", ex.Message);
    }

    // ---------- klonowanie ----------

    [Fact]
    public async Task Clone_SourceFolderMissing_ThrowsAndCreatesNothing()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        AddInstance(repo, "clone-gone", createDir: false);
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => service.CloneInstanceAsync(
            "clone-gone", new ModInstanceCloneOptions { NewDisplayName = "Copy" }));

        Assert.Single(repo.GetAllInstances());
        Assert.False(Directory.Exists(Path.Combine(_temp.Path, "Copy")));
    }

    [Fact]
    public async Task Clone_SourceMapOwnedByAnotherInstance_IsRefusedAndCopiesNothing()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        var path = AddInstance(repo, "clone-foreign");
        await InstallationMapManager.SaveInstallationMapAsync(path, new InstallationMap { InstanceId = "another" });
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CloneInstanceAsync(
            "clone-foreign", new ModInstanceCloneOptions { NewDisplayName = "Copy" }));

        Assert.Equal("mod_instance_clone_map_mismatch", ex.Message);
        Assert.False(Directory.Exists(Path.Combine(_temp.Path, "Copy")));
        Assert.Single(repo.GetAllInstances());
    }

    [Fact]
    public async Task Clone_BlankName_IsRefused()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        AddInstance(repo, "clone-blank");
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        await Assert.ThrowsAsync<ArgumentException>(() => service.CloneInstanceAsync(
            "clone-blank", new ModInstanceCloneOptions { NewDisplayName = "  " }));
    }

    [Fact]
    public async Task Clone_NameCollision_PicksNumberedFolderAndNeverTouchesExistingOne()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        AddInstance(repo, "clone-src");
        var existing = Path.Combine(_temp.Path, "Copy");
        Directory.CreateDirectory(existing);
        File.WriteAllText(Path.Combine(existing, "mine.txt"), "mine");
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        var clone = await service.CloneInstanceAsync("clone-src", new ModInstanceCloneOptions { NewDisplayName = "Copy" });

        Assert.Equal(Path.Combine(_temp.Path, "Copy (2)"), clone.InstallPath);
        Assert.Equal(new[] { "mine.txt" }, Names(existing));
        Assert.Equal("old", File.ReadAllText(Path.Combine(clone.InstallPath, "user.txt")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(_temp.Path, "clone-src", "user.txt")));
    }

    [Fact]
    public async Task Clone_InvalidFolderCharsInName_AreSanitizedAndStayInsideModsRoot()
    {
        var (repo, db) = await RepoAsync();
        await using var _ = db;
        AddInstance(repo, "clone-name");
        var service = new ModInstanceInstaller(repo, new FakeFullModInstaller());

        var clone = await service.CloneInstanceAsync("clone-name", new ModInstanceCloneOptions { NewDisplayName = "a/b" });

        Assert.Equal(Path.GetFullPath(_temp.Path), Path.GetDirectoryName(Path.GetFullPath(clone.InstallPath)));
        Assert.DoesNotContain("..", Path.GetFileName(clone.InstallPath));
    }

    public void Dispose()
    {
        PathSettings.SetCustomPath(_previousModsInstallPath);
        try { _temp.Dispose(); } catch { }
    }
}
