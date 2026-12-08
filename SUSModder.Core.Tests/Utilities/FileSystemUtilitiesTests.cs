using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Utilities;

public class FileSystemUtilitiesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));

    public FileSystemUtilitiesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var file in Directory.GetFiles(_root, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    [Fact]
    public void IsReparsePoint_MissingPath_ReturnsFalse() =>
        Assert.False(FileSystemUtilities.IsReparsePoint(Path.Combine(_root, "missing")));

    [Fact]
    public void IsReparsePoint_OrdinaryFileAndDirectory_ReturnFalse()
    {
        var file = Path.Combine(_root, "file.txt");
        File.WriteAllText(file, "content");
        Assert.False(FileSystemUtilities.IsReparsePoint(_root));
        Assert.False(FileSystemUtilities.IsReparsePoint(file));
    }

    [Fact]
    public async Task SafeDeleteDirectoryAsync_RemovesDirectoryWithContents()
    {
        var target = Path.Combine(_root, "target");
        Directory.CreateDirectory(target);
        File.WriteAllText(Path.Combine(target, "file.txt"), "content");
        Assert.True(await FileSystemUtilities.SafeDeleteDirectoryAsync(target));
        Assert.False(Directory.Exists(target));
    }

    [Fact]
    public async Task SafeDeleteDirectoryAsync_MissingDirectory_Succeeds()
    {
        Assert.True(await FileSystemUtilities.SafeDeleteDirectoryAsync(Path.Combine(_root, "missing")));
    }

    [Fact]
    public async Task SafeDeleteDirectoryAsync_RemovesReadOnlyFile()
    {
        var target = Path.Combine(_root, "target");
        Directory.CreateDirectory(target);
        var file = Path.Combine(target, "file.txt");
        File.WriteAllText(file, "content");
        File.SetAttributes(file, File.GetAttributes(file) | FileAttributes.ReadOnly);
        Assert.True(await FileSystemUtilities.SafeDeleteDirectoryAsync(target));
        Assert.False(Directory.Exists(target));
    }

    [Theory]
    [InlineData("TOU/Among Us.exe", "TOU", true)]
    [InlineData("TOU-2/Among Us.exe", "TOU", false)]
    [InlineData("tou/Among Us.exe", "TOU", true)]
    [InlineData("TOU", "TOU", false)]
    [InlineData("TOU/Among Us.exe", "TOU/", true)]
    public void IsPathUnderDirectory_RequiresDirectoryBoundary(string candidate, string directory, bool expected)
    {
        candidate = candidate.Replace('/', Path.DirectorySeparatorChar);
        directory = directory.Replace('/', Path.DirectorySeparatorChar);
        Assert.Equal(expected, FileSystemUtilities.IsPathUnderDirectory(candidate, directory));
    }

    [Theory]
    [InlineData("Bob's Mod", "Bob''s Mod")]
    [InlineData("Mod", "Mod")]
    [InlineData("Bob's friend's Mod", "Bob''s friend''s Mod")]
    public void EscapePowerShellSingleQuoted_DoublesApostrophes(string path, string expected)
    {
        Assert.Equal(expected, FileSystemUtilities.EscapePowerShellSingleQuoted(path));
    }

    [Fact]
    public void BuildElevatedDeleteScript_UsesLiteralPathAndEscapesApostrophes()
    {
        var script = FileSystemUtilities.BuildElevatedDeleteScript(@"C:\Mods\Bob's Mod[X]");
        // -LiteralPath: '[' i ']' s─ů dozwolone w nazwach Windows, a -Path potraktowa┼éby je jako
        // wildcard i m├│g┼éby usun─ů─ç OBCY katalog z uprawnieniami administratora.
        Assert.Contains("Test-Path -LiteralPath '", script);
        Assert.Contains("Remove-Item -LiteralPath '", script);
        Assert.DoesNotContain("Test-Path '", script);
        Assert.DoesNotContain("Remove-Item -Path '", script);
        // apostrof podwojony; wildcard zachowany literalnie
        Assert.Contains("Bob''s Mod[X]", script);
    }
}
