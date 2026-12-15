using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Services;

/// <summary>SUS-72 (D): brzegowe przypadki transakcji zastępowania katalogu moda (ModInstallTransaction).</summary>
public class ModInstallTransactionEdgeTests : IDisposable
{
    private readonly TempDirectory _temp = new("transaction-edge");
    private string Root => _temp.Path;
    private string Target => Path.Combine(Root, "Mod");

    private void CreateOld()
    {
        Directory.CreateDirectory(Target);
        File.WriteAllText(Path.Combine(Target, "old.txt"), "old");
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("relative/path")]
    [InlineData("Mod")]
    [InlineData("/")]
    public async Task InvalidTargetPath_IsBlockedAndInstallNeverRuns(string path)
    {
        bool ran = false;

        var result = await new ModInstallTransaction().RunAsync(path, () => { ran = true; return Task.FromResult(true); });

        Assert.Equal(ModInstallTransaction.Outcome.Blocked, result.Outcome);
        Assert.Equal("mod_target_path_invalid", result.Code);
        Assert.False(ran);
    }

    [Fact]
    public async Task InstallThatReportsFailureWithPartialFiles_KeepsPartialFilesAndPreviousVersionInRecovery()
    {
        CreateOld();

        var result = await new ModInstallTransaction().RunAsync(Target, () =>
        {
            File.WriteAllText(Path.Combine(Target, "half.dll"), "half");
            return Task.FromResult(false);
        });

        // Nie znamy właściciela plików z nieudanej instalacji, więc nic nie kasujemy: cel zostaje, stara wersja jedzie do recovery.
        Assert.Equal(ModInstallTransaction.Outcome.RollbackPartial, result.Outcome);
        Assert.Equal("half", File.ReadAllText(Path.Combine(Target, "half.dll")));
        Assert.NotNull(result.RecoveryPath);
        Assert.Equal("old", File.ReadAllText(Path.Combine(result.RecoveryPath!, "old.txt")));
        Assert.True(ModInstallTransaction.IsTransactionLeftover(result.RecoveryPath!));
    }

    [Fact]
    public async Task Cancellation_RestoresOriginalAndReportsCause()
    {
        CreateOld();
        using var cts = new CancellationTokenSource();

        var result = await new ModInstallTransaction().RunAsync(Target, () =>
        {
            cts.Cancel();
            cts.Token.ThrowIfCancellationRequested();
            return Task.FromResult(true);
        });

        Assert.Equal(ModInstallTransaction.Outcome.RolledBack, result.Outcome);
        Assert.Equal("old", File.ReadAllText(Path.Combine(Target, "old.txt")));
        Assert.Empty(Directory.GetDirectories(Root, "*.backup-*"));
        Assert.False(string.IsNullOrEmpty(result.ErrorMessage));
    }

    [Fact]
    public async Task TargetReplacedByFileDuringInstall_PreservesFileAndMovesBackupToRecovery()
    {
        CreateOld();

        var result = await new ModInstallTransaction().RunAsync(Target, () =>
        {
            Directory.Delete(Target, true);
            File.WriteAllText(Target, "intruder");
            return Task.FromResult(false);
        });

        Assert.Equal(ModInstallTransaction.Outcome.RollbackPartial, result.Outcome);
        Assert.Equal("intruder", File.ReadAllText(Target));
        Assert.Equal("old", File.ReadAllText(Path.Combine(result.RecoveryPath!, "old.txt")));
    }

    [Fact]
    public async Task InstallDeletesWholeTargetAndReportsSuccess_RollsBackToOriginal()
    {
        CreateOld();

        var result = await new ModInstallTransaction().RunAsync(Target, () =>
        {
            Directory.Delete(Target, true);
            return Task.FromResult(true);
        });

        Assert.Equal(ModInstallTransaction.Outcome.RolledBack, result.Outcome);
        Assert.Equal("old", File.ReadAllText(Path.Combine(Target, "old.txt")));
    }

    [Fact]
    public async Task BackupCannotBeCreated_IsBlockedWithTargetIntactAndInstallNotRun()
    {
        if (OperatingSystem.IsWindows() || Environment.IsPrivilegedProcess)
            return; // blokada zapisu w katalogu nadrzędnym działa tylko dla zwykłego użytkownika POSIX
        CreateOld();
        bool ran = false;
        File.SetUnixFileMode(Root, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            var result = await new ModInstallTransaction().RunAsync(Target, () => { ran = true; return Task.FromResult(true); });

            Assert.Equal(ModInstallTransaction.Outcome.Blocked, result.Outcome);
            Assert.Equal("mod_backup_failed", result.Code);
            Assert.False(ran);
            Assert.Equal("old", File.ReadAllText(Path.Combine(Target, "old.txt")));
        }
        finally
        {
            File.SetUnixFileMode(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    // ---------- własność celu ----------

    private async Task<ModInstallTransaction.Result> RunWithMapAsync(FullModInstallation? full, ModInstallTransaction.ExpectedOwner owner)
    {
        CreateOld();
        await InstallationMapManager.SaveInstallationMapAsync(Target, new InstallationMap { FullMod = full });
        return await new ModInstallTransaction().RunAsync(Target, async () =>
        {
            File.WriteAllText(Path.Combine(Target, "new.txt"), "new");
            // Po sukcesie transakcja wymaga mapy własności w NOWYM katalogu (stara jest w kopii).
            await InstallationMapManager.SaveInstallationMapAsync(Target, new InstallationMap { FullMod = full });
            return true;
        }, owner);
    }

    [Fact]
    public async Task LegacyMapWithoutId_IsOwnedByNameIgnoringCase()
    {
        var result = await RunWithMapAsync(new FullModInstallation { ModId = 0, ModName = "TOWN of us" },
            new ModInstallTransaction.ExpectedOwner(10, "Town of Us"));

        Assert.Equal(ModInstallTransaction.Outcome.Success, result.Outcome);
        Assert.False(File.Exists(Path.Combine(Target, "old.txt")));
    }

    [Fact]
    public async Task LegacyMapWithDifferentName_IsNotOwned_AndNothingChanges()
    {
        var result = await RunWithMapAsync(new FullModInstallation { ModId = 0, ModName = "Other Mod" },
            new ModInstallTransaction.ExpectedOwner(10, "Town of Us"));

        Assert.Equal(ModInstallTransaction.Outcome.Blocked, result.Outcome);
        Assert.Equal("mod_target_not_owned", result.Code);
        Assert.Equal("old", File.ReadAllText(Path.Combine(Target, "old.txt")));
        Assert.False(File.Exists(Path.Combine(Target, "new.txt")));
    }

    [Fact]
    public async Task MapWithoutFullModSection_IsNotProofOfOwnership()
    {
        var result = await RunWithMapAsync(null, new ModInstallTransaction.ExpectedOwner(10, "Town of Us"));

        Assert.Equal(ModInstallTransaction.Outcome.Blocked, result.Outcome);
        Assert.Equal("old", File.ReadAllText(Path.Combine(Target, "old.txt")));
    }

    [Fact]
    public async Task UnreadableMap_FailsClosed()
    {
        CreateOld();
        File.WriteAllText(Path.Combine(Target, ".susmodder-install.json"), "{garbage");

        var result = await new ModInstallTransaction().RunAsync(Target, () => Task.FromResult(true),
            new ModInstallTransaction.ExpectedOwner(10, "Town of Us"));

        Assert.Equal(ModInstallTransaction.Outcome.Blocked, result.Outcome);
        Assert.Equal("old", File.ReadAllText(Path.Combine(Target, "old.txt")));
    }

    // ---------- skan pozostałości ----------

    [Theory]
    [InlineData("Mod.backup-0123456789abcdef0123456789abcdef", true)]
    [InlineData("Mod.backup-0123456789ABCDEF0123456789ABCDEF", true)]
    [InlineData("Mod.recovery-20260101010101", true)]
    [InlineData("My.backup-1.recovery-20260101010101", true)]
    [InlineData("Mod.backup", false)]
    [InlineData("Mod.backup-123", false)]
    [InlineData("Mod.backup-0123456789abcdef0123456789abcdeg", false)]
    [InlineData("Mod.recovery-2026", false)]
    [InlineData("Mod.recovery-20260101010101x", false)]
    [InlineData("backup-0123456789abcdef0123456789abcdef", false)]
    [InlineData("Mod", false)]
    public void IsTransactionLeftover_RecognizesOnlyFullSuffixes(string name, bool expected) =>
        Assert.Equal(expected, ModInstallTransaction.IsTransactionLeftover(Path.Combine(Root, name)));

    [Fact]
    public void BackupScanRoots_PutsModsRootFirstDedupesAndIgnoresRelativeOrBlankPaths()
    {
        var mods = Path.Combine(Root, "Mods") + Path.DirectorySeparatorChar;
        var roots = ModInstallTransaction.BackupScanRoots(mods, new string?[]
        {
            Path.Combine(Root, "Mods", "A"),
            Path.Combine(Root, "Mods", "B") + Path.DirectorySeparatorChar,
            Path.Combine(Root, "Old", "C"),
            "relative/D", "", "  ", null
        });

        Assert.Equal(new[] { Path.Combine(Root, "Mods"), Path.Combine(Root, "Old") }, roots);
    }

    [Fact]
    public void FindOrphanedBackups_IgnoresMissingRootsAndDoesNotGoDeeperThanTwoLevels()
    {
        var shallow = Path.Combine(Root, "Mods", "Mod", "AmongUs.backup-" + Guid.NewGuid().ToString("N"));
        var deep = Path.Combine(Root, "Mods", "Mod", "Inner", "X.backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(shallow);
        Directory.CreateDirectory(deep);

        var found = ModInstallTransaction.FindOrphanedBackups(new[] { Path.Combine(Root, "nope"), Path.Combine(Root, "Mods") });

        Assert.Equal(new[] { shallow }, found);
        Assert.True(Directory.Exists(deep));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                File.SetUnixFileMode(Root, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }
        catch { }
        _temp.Dispose();
    }
}
