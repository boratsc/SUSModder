using SUSModder.Core.GameIntegration;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.GameIntegration;

/// <summary>SUS-72 transza 5: sprzątanie katalogu roboczego instalacji (ModsStorageCleanupService).</summary>
public class ModsStorageCleanupServiceTests : IDisposable
{
    private readonly TempDirectory _temp = new("storage-cleanup");

    public void Dispose() => _temp.Dispose();

    private string CreateTree(string name = "temp")
    {
        var dir = Path.Combine(_temp.Path, name);
        Directory.CreateDirectory(Path.Combine(dir, "extractMod", "BepInEx", "plugins"));
        File.WriteAllText(Path.Combine(dir, "mod.zip"), "zip");
        File.WriteAllText(Path.Combine(dir, "extractMod", "BepInEx", "plugins", "a.dll"), "dll");
        return dir;
    }

    [Fact]
    public void TryDelete_RemovesWholeTreeAndReportsTrue()
    {
        var dir = CreateTree();

        Assert.True(ModsStorageCleanupService.TryDeleteInstallTempDirectory(dir));

        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void TryDelete_RemovesReadOnlyFiles()
    {
        var dir = CreateTree();
        var file = Path.Combine(dir, "mod.zip");
        File.SetAttributes(file, FileAttributes.ReadOnly | FileAttributes.Archive);

        Assert.True(ModsStorageCleanupService.TryDeleteInstallTempDirectory(dir));

        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void TryDelete_DoesNotTouchSiblingDirectories()
    {
        var dir = CreateTree("temp-a");
        var sibling = CreateTree("temp-b");

        ModsStorageCleanupService.TryDeleteInstallTempDirectory(dir);

        Assert.True(File.Exists(Path.Combine(sibling, "mod.zip")));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TryDelete_EmptyPath_ReturnsFalseWithoutLogging(string? path)
    {
        var lines = new List<string>();

        Assert.False(ModsStorageCleanupService.TryDeleteInstallTempDirectory(path!, lines.Add));

        Assert.Empty(lines);
    }

    [Fact]
    public void TryDelete_MissingDirectory_ReturnsFalseWithoutLogging()
    {
        var lines = new List<string>();

        Assert.False(ModsStorageCleanupService.TryDeleteInstallTempDirectory(
            Path.Combine(_temp.Path, "nie-ma"), lines.Add));

        Assert.Empty(lines);
    }

    [Fact]
    public void TryDelete_PathPointingAtFile_ReturnsFalseAndKeepsFile()
    {
        var file = Path.Combine(_temp.Path, "plik.txt");
        File.WriteAllText(file, "x");

        Assert.False(ModsStorageCleanupService.TryDeleteInstallTempDirectory(file));

        Assert.True(File.Exists(file));
    }

    [Fact]
    public void TryDelete_Success_LogsDeletedDirectory()
    {
        var dir = CreateTree();
        var lines = new List<string>();

        ModsStorageCleanupService.TryDeleteInstallTempDirectory(dir, lines.Add);

        var line = Assert.Single(lines);
        Assert.Contains(dir, line);
        Assert.Contains("[Cleanup]", line);
    }

    [Fact]
    public void TryDelete_WithoutLogDelegate_StillDeletes()
    {
        var dir = CreateTree();

        Assert.True(ModsStorageCleanupService.TryDeleteInstallTempDirectory(dir, null));
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void TryDelete_EmptyDirectory_IsRemoved()
    {
        var dir = Path.Combine(_temp.Path, "pusty");
        Directory.CreateDirectory(dir);

        Assert.True(ModsStorageCleanupService.TryDeleteInstallTempDirectory(dir));
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void TryDelete_DirectoryLockedByOpenFile_OnWindows_ReturnsFalseAndLogsFailure()
    {
        if (!OperatingSystem.IsWindows())
            return; // na Linuksie otwarty plik nie blokuje usunięcia katalogu

        var dir = CreateTree();
        var lines = new List<string>();
        using var held = new FileStream(Path.Combine(dir, "mod.zip"), FileMode.Open, FileAccess.Read, FileShare.None);

        var result = ModsStorageCleanupService.TryDeleteInstallTempDirectory(dir, lines.Add);

        Assert.False(result);
        Assert.Contains(lines, l => l.Contains("Nie udało się usunąć"));
        Assert.True(Directory.Exists(dir));
    }
}
