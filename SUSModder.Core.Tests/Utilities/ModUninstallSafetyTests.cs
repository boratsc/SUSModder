using SUSModder.Core.GameIntegration;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Utilities;

/// <summary>
/// Odinstalowanie moda w Core (SM-INS-631, 633, 636): straż ścieżki przed rekursywnym usunięciem
/// oraz kaskada usuwania katalogu (zwykłe, wymuszone, z potwierdzeniem podniesienia uprawnień).
/// Wszystko na katalogach tymczasowych; viewmodel (komunikaty, konfiguracja) jest poza Core.
/// </summary>
public sealed class ModUninstallSafetyTests : IDisposable
{
    private readonly TempDirectory _temp = new("uninstall");
    private readonly string _modsRoot;

    public ModUninstallSafetyTests()
    {
        _modsRoot = Path.Combine(_temp.Path, "mods");
        Directory.CreateDirectory(_modsRoot);
    }

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
        {
            foreach (var dir in Directory.GetDirectories(_temp.Path, "*", SearchOption.AllDirectories))
                File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        _temp.Dispose();
    }

    // ---------------------------------------------------------------- straż ścieżki (SM-INS-636)

    [Fact]
    public void IsSafeToDelete_DeepModDirectoryAndTrailingSeparator_AreAllowed()
    {
        var deep = Path.Combine(_modsRoot, "TOU", "Plugins");

        Assert.True(ModsInstallPathGuard.IsSafeToDelete(deep, _modsRoot));
        Assert.True(ModsInstallPathGuard.IsSafeToDelete(deep + Path.DirectorySeparatorChar, _modsRoot));
    }

    [Fact]
    public void IsSafeToDelete_ParentTraversalOutOfModsRoot_IsResolvedBeforeChecking()
    {
        var escaping = Path.Combine(_modsRoot, "TOU", "..", "..");

        Assert.False(ModsInstallPathGuard.IsSafeToDelete(escaping, _modsRoot));
        Assert.False(ModsInstallPathGuard.IsSafeToDelete(Path.Combine(_modsRoot, ".."), _modsRoot));
        Assert.False(ModsInstallPathGuard.IsSafeToDelete(Path.Combine(_modsRoot, "TOU", ".."), _modsRoot));
    }

    [Fact]
    public void IsSafeToDelete_SiblingWithCommonNamePrefix_IsNotTreatedAsModsRootOrAncestor()
    {
        var sibling = Path.Combine(_temp.Path, "mods-backup", "TOU");

        Assert.True(ModsInstallPathGuard.IsSafeToDelete(sibling, _modsRoot));
        Assert.True(ModsInstallPathGuard.IsSafeToDelete(Path.Combine(_temp.Path, "mod"), _modsRoot));
    }

    [Fact]
    public void IsSafeToDelete_AncestorsOfModsRoot_AreRejected()
    {
        Assert.False(ModsInstallPathGuard.IsSafeToDelete(_temp.Path, _modsRoot));
        Assert.False(ModsInstallPathGuard.IsSafeToDelete(
            Path.GetDirectoryName(_temp.Path), _modsRoot));
    }

    [Fact]
    public void IsSafeToDelete_ParentOfUserProfile_IsRejected()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var parent = Path.GetDirectoryName(profile.TrimEnd(Path.DirectorySeparatorChar));
        if (string.IsNullOrEmpty(parent))
            return;

        Assert.False(ModsInstallPathGuard.IsSafeToDelete(parent, _modsRoot));
    }

    [Theory]
    [InlineData("steamapps/common/Among Us")]
    [InlineData("steamapps/common/Among Us/BepInEx")]
    [InlineData("STEAMAPPS/COMMON/Among Us/Among Us_Data")]
    public void IsSafeToDelete_SteamGameFolder_IsRejectedEvenWhenUnderModsRoot(string relative)
    {
        var steam = Path.Combine(_modsRoot, relative);

        Assert.False(ModsInstallPathGuard.IsSafeToDelete(steam, _modsRoot));
    }

    [Fact]
    public void IsSafeToDelete_NoModsRootConfigured_StillAcceptsOrdinaryDirectoryAndRejectsFilesystemRoot()
    {
        Assert.True(ModsInstallPathGuard.IsSafeToDelete(Path.Combine(_modsRoot, "TOU"), null));
        Assert.True(ModsInstallPathGuard.IsSafeToDelete(Path.Combine(_modsRoot, "TOU"), "  "));
        Assert.False(ModsInstallPathGuard.IsSafeToDelete(Path.GetPathRoot(_modsRoot), null));
    }

    [Fact]
    public void IsSafeToDelete_InvalidPath_IsRejectedWithoutThrowing()
    {
        Assert.False(ModsInstallPathGuard.IsSafeToDelete("bad\0path", _modsRoot));
        Assert.False(ModsInstallPathGuard.IsSafeToDelete(Path.Combine(_modsRoot, "TOU\0evil"), _modsRoot));
        var validation = ModsInstallPathGuard.Validate("bad\0path", probeWriteAccess: false);
        Assert.False(validation.IsValid);
        Assert.Equal(ModsInstallPathGuard.ErrorInvalidPath, validation.ErrorCode);
    }

    [Fact]
    public void IsSafeToDelete_DirectoryWithAmongUsExecutableOutsideModsRoot_IsRejected()
    {
        var game = Path.Combine(_temp.Path, "games", "AmongUs");
        var sub = Path.Combine(game, "BepInEx");
        Directory.CreateDirectory(sub);
        File.WriteAllText(Path.Combine(game, AmongUsPathDiscovery.GameExeName), string.Empty);

        Assert.False(ModsInstallPathGuard.IsSafeToDelete(game, _modsRoot));
        Assert.False(ModsInstallPathGuard.IsSafeToDelete(sub, _modsRoot));
    }

    [Fact]
    public void IsSafeToDelete_ModInstanceInsideModsRootWithOwnAmongUsExecutable_IsAllowed()
    {
        var mod = Path.Combine(_modsRoot, "TOU");
        Directory.CreateDirectory(mod);
        File.WriteAllText(Path.Combine(mod, AmongUsPathDiscovery.GameExeName), string.Empty);

        Assert.True(ModsInstallPathGuard.IsSafeToDelete(mod, _modsRoot));
    }

    // ---------------------------------------------------------------- kaskada usuwania (SM-INS-631, 633)

    [Fact]
    public async Task SafeDeleteDirectoryAsync_ReadOnlySubdirectoryWithFile_IsRemovedByForceDelete()
    {
        var mod = Path.Combine(_modsRoot, "TOU");
        var locked = Path.Combine(mod, "BepInEx", "plugins");
        Directory.CreateDirectory(locked);
        var file = Path.Combine(locked, "plugin.dll");
        File.WriteAllText(file, "x");
        File.SetAttributes(file, FileAttributes.ReadOnly);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserExecute);

        var removed = await FileSystemUtilities.SafeDeleteDirectoryAsync(mod, "TOU");

        Assert.True(removed);
        Assert.False(Directory.Exists(mod));
        Assert.True(Directory.Exists(_modsRoot));
    }

    [Fact]
    public async Task SafeDeleteDirectoryAsync_DoesNotTouchNeighbouringModDirectory()
    {
        var target = Path.Combine(_modsRoot, "TOU");
        var neighbour = Path.Combine(_modsRoot, "TOU-copy");
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(neighbour);
        File.WriteAllText(Path.Combine(target, "a.dll"), "a");
        File.WriteAllText(Path.Combine(neighbour, "b.dll"), "b");

        Assert.True(await FileSystemUtilities.SafeDeleteDirectoryAsync(target, "TOU"));

        Assert.False(Directory.Exists(target));
        Assert.Equal("b", File.ReadAllText(Path.Combine(neighbour, "b.dll")));
    }

    [Fact]
    public async Task SafeDeleteDirectoryAsync_SuccessfulDelete_NeverAsksForElevation()
    {
        var mod = Path.Combine(_modsRoot, "TOU");
        Directory.CreateDirectory(mod);
        File.WriteAllText(Path.Combine(mod, "a.dll"), "a");
        var asked = 0;

        var removed = await FileSystemUtilities.SafeDeleteDirectoryAsync(mod, "TOU", null, (_, _) =>
        {
            asked++;
            return Task.FromResult(true);
        });

        Assert.True(removed);
        Assert.Equal(0, asked);
    }

    [Fact]
    public async Task SafeDeleteDirectoryAsync_LockedFileOnWindows_ReportsIncompleteAndAsksOnceBeforeElevating()
    {
        if (!OperatingSystem.IsWindows())
            return; // Linux nie blokuje usuwania otwartych plików; wymuszone usunięcie opisuje test powyżej.

        var mod = Path.Combine(_modsRoot, "TOU");
        Directory.CreateDirectory(mod);
        var lockedFile = Path.Combine(mod, "locked.dll");
        File.WriteAllText(lockedFile, "x");
        var prompts = new List<string>();

        bool removed;
        using (new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            removed = await FileSystemUtilities.SafeDeleteDirectoryAsync(mod, "TOU", null, (message, _) =>
            {
                prompts.Add(message);
                return Task.FromResult(false); // użytkownik odmawia podniesienia uprawnień
            });
        }

        Assert.False(removed);
        Assert.True(File.Exists(lockedFile));
        var prompt = Assert.Single(prompts);
        Assert.Contains(mod, prompt);
        Assert.Contains("TOU", prompt);
    }

    [Fact]
    public async Task SafeDeleteDirectoryAsync_LockedFileOnWindowsWithoutConfirmCallback_ReportsIncomplete()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var mod = Path.Combine(_modsRoot, "TOU");
        Directory.CreateDirectory(mod);
        var lockedFile = Path.Combine(mod, "locked.dll");
        File.WriteAllText(lockedFile, "x");

        bool removed;
        using (new FileStream(lockedFile, FileMode.Open, FileAccess.Read, FileShare.None))
            removed = await FileSystemUtilities.SafeDeleteDirectoryAsync(mod, "TOU");

        Assert.False(removed);
        Assert.True(Directory.Exists(mod));
    }
}
