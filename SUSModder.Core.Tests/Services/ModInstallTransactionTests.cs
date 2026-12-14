using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Services;

public class ModInstallTransactionTests : IDisposable
{
    private readonly TempDirectory _temp = new("transaction");
    private string _root => _temp.Path;
    private string Target => Path.Combine(_root, "Mod");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            foreach (var file in Directory.GetFiles(_root, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_root, recursive: true);
        }
    }

    private void CreateOld() { Directory.CreateDirectory(Target); File.WriteAllText(Path.Combine(Target, "old.txt"), "old"); }

    [Fact]
    public async Task Success_ReplacesAndRemovesBackup()
    {
        CreateOld();
        var result = await new ModInstallTransaction().RunAsync(Target, () => { File.WriteAllText(Path.Combine(Target, "new.txt"), "new"); return Task.FromResult(true); });
        Assert.Equal(ModInstallTransaction.Outcome.Success, result.Outcome);
        Assert.False(File.Exists(Path.Combine(Target, "old.txt")));
        Assert.True(File.Exists(Path.Combine(Target, "new.txt")));
        Assert.Empty(Directory.GetDirectories(_root, "*.backup-*"));
    }

    [Fact]
    public async Task Success_WhenKeepBackupRequested_KeepsPreviousCopyAndReportsIt()
    {
        // SUS-67: zmiana wersji nie odtworzyła wszystkich dodatków - stara kopia nie może zniknąć.
        CreateOld();
        var result = await new ModInstallTransaction().RunAsync(Target,
            () => { File.WriteAllText(Path.Combine(Target, "new.txt"), "new"); return Task.FromResult(true); },
            keepBackupOnSuccess: () => true);

        Assert.Equal(ModInstallTransaction.Outcome.Success, result.Outcome);
        Assert.True(File.Exists(Path.Combine(Target, "new.txt")));
        Assert.NotNull(result.RecoveryPath);
        Assert.Equal("old", File.ReadAllText(Path.Combine(result.RecoveryPath!, "old.txt")));
    }

    [Fact]
    public async Task Success_WhenKeepBackupDeclined_RemovesBackupAndReportsNoRecoveryPath()
    {
        CreateOld();
        var result = await new ModInstallTransaction().RunAsync(Target,
            () => { File.WriteAllText(Path.Combine(Target, "new.txt"), "new"); return Task.FromResult(true); },
            keepBackupOnSuccess: () => false);

        Assert.Equal(ModInstallTransaction.Outcome.Success, result.Outcome);
        Assert.Null(result.RecoveryPath);
        Assert.Empty(Directory.GetDirectories(_root, "*.backup-*"));
    }

    [Fact]
    public async Task False_RestoresOriginal()
    {
        CreateOld();
        var result = await new ModInstallTransaction().RunAsync(Target, () => Task.FromResult(false));
        Assert.Equal(ModInstallTransaction.Outcome.RolledBack, result.Outcome);
        Assert.Equal("install returned false", result.ErrorMessage);
        Assert.True(File.Exists(Path.Combine(Target, "old.txt")));
        Assert.Empty(Directory.GetDirectories(_root, "*.backup-*"));
    }

    [Fact]
    public async Task FailedInstall_ConcurrentFileIsNotDeleted()
    {
        var foreignFile = Path.Combine(Target, "foreign.txt");
        var result = await new ModInstallTransaction().RunAsync(Target, () =>
        {
            File.WriteAllText(foreignFile, "foreign data");
            return Task.FromResult(false);
        });

        Assert.NotEqual(ModInstallTransaction.Outcome.Success, result.Outcome);
        Assert.True(File.Exists(foreignFile), "Rollback must not delete a file created by another actor.");
        Assert.Equal("foreign data", File.ReadAllText(foreignFile));
    }

    [Fact]
    public async Task FailedInstall_WithConcurrentFile_PreservesFileAndBackupForRecovery()
    {
        CreateOld();
        var foreignFile = Path.Combine(Target, "foreign.txt");
        var result = await new ModInstallTransaction().RunAsync(Target, () =>
        {
            File.WriteAllText(foreignFile, "foreign data");
            return Task.FromResult(false);
        });

        Assert.Equal(ModInstallTransaction.Outcome.RollbackPartial, result.Outcome);
        Assert.Equal("mod_restore_partial", result.Code);
        Assert.Equal("foreign data", File.ReadAllText(foreignFile));
        Assert.NotNull(result.RecoveryPath);
        Assert.Equal("old", File.ReadAllText(Path.Combine(result.RecoveryPath!, "old.txt")));
    }

    [Fact]
    public async Task Exception_RestoresOriginalAndReportsCause()
    {
        CreateOld();
        var result = await new ModInstallTransaction().RunAsync(Target, () => throw new InvalidOperationException("installation failed"));
        Assert.Equal(ModInstallTransaction.Outcome.RolledBack, result.Outcome);
        Assert.Contains("installation failed", result.ErrorMessage);
        Assert.True(File.Exists(Path.Combine(Target, "old.txt")));
    }

    [Fact]
    public async Task MissingTarget_CreatesWithoutBackup()
    {
        var result = await new ModInstallTransaction().RunAsync(Target, () =>
        {
            File.WriteAllText(Path.Combine(Target, "new.txt"), "new");
            return Task.FromResult(true);
        });
        Assert.Equal(ModInstallTransaction.Outcome.Success, result.Outcome);
        Assert.Null(result.BackupPath);
        Assert.True(Directory.Exists(Target));
    }

    [Fact]
    public async Task FileTarget_IsBlockedWithoutChanges()
    {
        File.WriteAllText(Target, "original");
        var result = await new ModInstallTransaction().RunAsync(Target, () => throw new Exception("must not run"));
        Assert.Equal(ModInstallTransaction.Outcome.Blocked, result.Outcome);
        Assert.Equal("mod_target_is_file", result.Code);
        Assert.Equal("original", File.ReadAllText(Target));
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative/path")]
    public async Task InvalidPath_IsBlockedWithoutChanges(string path)
    {
        var result = await new ModInstallTransaction().RunAsync(path, () => throw new Exception("must not run"));
        Assert.Equal(ModInstallTransaction.Outcome.Blocked, result.Outcome);
        Assert.Equal("mod_target_path_invalid", result.Code);
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public async Task UndeletablePartialInstall_KeepsUserDataInRecoveryDirectory()
    {
        CreateOld();
        var result = await new ModInstallTransaction().RunAsync(Target, () =>
        {
            var locked = Path.Combine(Target, "locked.txt");
            File.WriteAllText(locked, "partial");
            // read-only blokuje Directory.Delete(recursive) na Windows -> rollback nie moze przywrocic celu
            File.SetAttributes(locked, FileAttributes.ReadOnly);
            return Task.FromResult(false);
        });

        Assert.Equal(ModInstallTransaction.Outcome.RollbackPartial, result.Outcome);
        Assert.Equal("mod_restore_partial", result.Code);
        Assert.NotNull(result.RecoveryPath);
        // najwazniejsze: poprzednia (dzialajaca) wersja moda przetrwala w katalogu odzyskiwania
        Assert.Equal("old", File.ReadAllText(Path.Combine(result.RecoveryPath!, "old.txt")));
        // komunikat musi zawierac sciezke backupu, zeby dalo sie dane odnalezc recznie
        Assert.Contains("backup=", result.ErrorMessage);
    }

    [Fact]
    public void OrphanScan_ReportsWithoutDeleting()
    {
        var backup = Path.Combine(_root, "Mod.backup-" + Guid.NewGuid().ToString("N"));
        var recovery = Path.Combine(_root, "Mod.recovery-20260101010101");
        var empty = Path.Combine(_root, "empty");
        Directory.CreateDirectory(backup); Directory.CreateDirectory(recovery); Directory.CreateDirectory(empty);
        Assert.Empty(ModInstallTransaction.FindOrphanedBackups(new[] { empty }));
        var result = ModInstallTransaction.FindOrphanedBackups(new[] { _root });
        Assert.Equal(2, result.Count);
        Assert.Contains(backup, result); Assert.Contains(recovery, result);
        Assert.True(Directory.Exists(backup)); Assert.True(Directory.Exists(recovery));
    }

    [Fact]
    public void OrphanScan_FindsEpicBackupOneLevelBelowModsRoot()
    {
        // Epic robi kopię jako rodzeństwo celu, czyli <katalog moda>\AmongUs.backup-… — poziom niżej
        // niż katalog modów, który aplikacja podaje do skanu przy starcie.
        var modFolder = Path.Combine(_root, "Mod");
        Directory.CreateDirectory(modFolder);
        var backup = Path.Combine(modFolder, "AmongUs.backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(backup);
        File.WriteAllText(Path.Combine(backup, "old.txt"), "old");

        var result = ModInstallTransaction.FindOrphanedBackups(new[] { _root });

        Assert.Contains(backup, result);
        Assert.True(Directory.Exists(backup), "Skan tylko zgłasza, nic nie usuwa.");
    }

    [Fact]
    public void OrphanScan_FindsBackupNextToInstallInPreviousModsFolder()
    {
        // Katalog modów zmieniono, a instalacja nadal wskazuje stary; kopia leży obok niej.
        var oldLibrary = Path.Combine(_root, "old-library");
        var install = Path.Combine(oldLibrary, "ToU");
        var backup = install + ".backup-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(install);
        Directory.CreateDirectory(backup);
        var currentLibrary = Path.Combine(_root, "current");
        Directory.CreateDirectory(currentLibrary);

        var roots = ModInstallTransaction.BackupScanRoots(currentLibrary, new[] { install, null, "relative/path", install });
        var result = ModInstallTransaction.FindOrphanedBackups(roots);

        Assert.Equal(new[] { currentLibrary, oldLibrary }, roots);
        Assert.Equal(new[] { backup }, result);
    }

    [Theory]
    [InlineData("ToU.backup-0123456789abcdef0123456789ABCDEF", true)]
    [InlineData("AmongUs.recovery-20260101010101", true)]
    [InlineData("My.backup-mod", false)]
    [InlineData("Mod.recovery-old", false)]
    [InlineData("Mod.backup-0123456789abcdef0123456789abcdef-copy", false)]
    public void TransactionLeftover_RequiresFullSuffix(string name, bool expected)
    {
        Assert.Equal(expected, ModInstallTransaction.IsTransactionLeftover(Path.Combine(_root, name)));
    }

    private async Task WriteMapAsync(int modId, string modName)
    {
        Directory.CreateDirectory(Target);
        await InstallationMapManager.SaveInstallationMapAsync(Target, new InstallationMap
        {
            FullMod = new FullModInstallation { ModId = modId, ModName = modName }
        });
    }

    [Fact]
    public async Task NonEmptyUnownedTarget_IsBlockedWithoutChanges()
    {
        await WriteMapAsync(999, "SomeOtherMod");
        File.WriteAllText(Path.Combine(Target, "stranger.txt"), "user data");
        var installRan = false;

        var result = await new ModInstallTransaction().RunAsync(
            Target,
            () => { installRan = true; return Task.FromResult(true); },
            new ModInstallTransaction.ExpectedOwner(7, "ToU"));

        Assert.Equal(ModInstallTransaction.Outcome.Blocked, result.Outcome);
        Assert.Equal("mod_target_not_owned", result.Code);
        Assert.False(installRan);
        // cudze dane nienaruszone i żadna kopia nie powstała
        Assert.Equal("user data", File.ReadAllText(Path.Combine(Target, "stranger.txt")));
        Assert.Empty(Directory.GetDirectories(_root, "*.backup-*"));
    }

    [Fact]
    public async Task NonEmptyTargetWithoutMap_IsBlocked()
    {
        Directory.CreateDirectory(Target);
        File.WriteAllText(Path.Combine(Target, "stranger.txt"), "user data");

        var result = await new ModInstallTransaction().RunAsync(
            Target,
            () => Task.FromResult(true),
            new ModInstallTransaction.ExpectedOwner(7, "ToU"));

        Assert.Equal(ModInstallTransaction.Outcome.Blocked, result.Outcome);
        Assert.Equal("mod_target_not_owned", result.Code);
        Assert.True(File.Exists(Path.Combine(Target, "stranger.txt")));
    }

    [Fact]
    public async Task OwnedTarget_IsReplacedEvenWhenIdDiffers()
    {
        CreateOld();
        await WriteMapAsync(0, "tou"); // dopasowanie po nazwie, case-insensitive

        var result = await new ModInstallTransaction().RunAsync(
            Target,
            async () => { File.WriteAllText(Path.Combine(Target, "new.txt"), "new"); await WriteMapAsync(7, "ToU"); return true; },
            new ModInstallTransaction.ExpectedOwner(7, "ToU"));

        Assert.Equal(ModInstallTransaction.Outcome.Success, result.Outcome);
        Assert.False(File.Exists(Path.Combine(Target, "old.txt")));
        Assert.True(File.Exists(Path.Combine(Target, "new.txt")));
        Assert.Empty(Directory.GetDirectories(_root, "*.backup-*"));
    }

    [Fact]
    public async Task EmptyExistingTarget_NeedsNoOwnerProof()
    {
        Directory.CreateDirectory(Target);

        var result = await new ModInstallTransaction().RunAsync(
            Target,
            async () =>
            {
                File.WriteAllText(Path.Combine(Target, "new.txt"), "new");
                await WriteMapAsync(7, "ToU");
                return true;
            },
            new ModInstallTransaction.ExpectedOwner(7, "ToU"));

        Assert.Equal(ModInstallTransaction.Outcome.Success, result.Outcome);
    }

    [Fact]
    public async Task SuccessReportedWithoutOwnerMap_KeepsBackup()
    {
        // Instalator toleruje błąd zapisu mapy i zgłasza sukces. Bez mapy następna transakcja
        // odmówi zastąpienia katalogu, więc kopia poprzedniej wersji nie może zostać skasowana.
        CreateOld();
        await WriteMapAsync(7, "ToU");

        var result = await new ModInstallTransaction().RunAsync(
            Target,
            () => { File.WriteAllText(Path.Combine(Target, "new.txt"), "new"); return Task.FromResult(true); },
            new ModInstallTransaction.ExpectedOwner(7, "ToU"));

        Assert.NotEqual(ModInstallTransaction.Outcome.Success, result.Outcome);
        Assert.Contains("installation map", result.ErrorMessage);
        var kept = result.RecoveryPath ?? result.BackupPath;
        Assert.NotNull(kept);
        Assert.Equal("old", File.ReadAllText(Path.Combine(kept!, "old.txt")));
    }

    [Fact]
    public async Task SuccessReportedButEmptyTarget_RollsBackAndKeepsOldData()
    {
        // Instalator zgłosił sukces, ale nic nie zapisał (np. katalog modów zmieniono w trakcie
        // pobierania i instalacja poszła gdzie indziej) — kopia musi przetrwać, nie wolno jej skasować.
        CreateOld();

        var result = await new ModInstallTransaction().RunAsync(Target, () => Task.FromResult(true));

        Assert.Equal(ModInstallTransaction.Outcome.RolledBack, result.Outcome);
        Assert.Contains("target directory is empty", result.ErrorMessage);
        Assert.Equal("old", File.ReadAllText(Path.Combine(Target, "old.txt")));
        Assert.Empty(Directory.GetDirectories(_root, "*.backup-*"));
    }

    [Fact]
    public async Task ConflictingIdsAreNotOwnedEvenWhenNamesMatch()
    {
        await WriteMapAsync(5, "ToU");
        File.WriteAllText(Path.Combine(Target, "stranger.txt"), "user data");

        var result = await new ModInstallTransaction().RunAsync(
            Target,
            () => Task.FromResult(true),
            new ModInstallTransaction.ExpectedOwner(7, "ToU"));

        Assert.Equal(ModInstallTransaction.Outcome.Blocked, result.Outcome);
        Assert.Equal("mod_target_not_owned", result.Code);
        Assert.Equal("user data", File.ReadAllText(Path.Combine(Target, "stranger.txt")));
    }
}
