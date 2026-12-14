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
    [InlineData("Bob\u2019s Mod", "Bob\u2019\u2019s Mod")]
    [InlineData("\u2018x\u201A\u201B", "\u2018\u2018x\u201A\u201A\u201B\u201B")]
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

    [Fact]
    public void BuildPowerShellEncodedArguments_CommandLineHasOnlyBase64OfUtf16Script()
    {
        const string script = "Write-Output \"a & b | %PATH% 'c'\"";
        var args = FileSystemUtilities.BuildPowerShellEncodedArguments(script);

        const string prefix = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand ";
        Assert.StartsWith(prefix, args);
        var payload = args[prefix.Length..];
        Assert.DoesNotContain(' ', payload);
        Assert.DoesNotContain('"', payload);
        Assert.Equal(script, System.Text.Encoding.Unicode.GetString(Convert.FromBase64String(payload)));
    }

    [Theory]
    [InlineData(@"C:\Users\Jan\AppData\Local\Temp\x", true)]
    [InlineData(@"C:\Users\A & B\Temp\x", true)]
    [InlineData(@"C:\Users\%USERNAME%\Temp\x", false)]
    [InlineData("C:\\a\"b", false)]
    public void IsSafeForCmdQuotedArgument_RejectsPercentAndQuote(string path, bool expected)
    {
        Assert.Equal(expected, FileSystemUtilities.IsSafeForCmdQuotedArgument(path));
    }

#pragma warning disable CA1416 // czysta funkcja budująca tekst, bez dostępu do rejestru
    [Fact]
    public void BuildManualUninstallCommand_QuotesPathAndNeutralizesPercent()
    {
        var cmd = RegistryInstaller.BuildManualUninstallCommand(@"C:\A & B\%APPDATA%\SUSModder");
        Assert.Equal(
            "cmd.exe /c echo Aby usunąć aplikację, usuń katalog: \"C:\\A & B\\_APPDATA_\\SUSModder\" && pause",
            cmd);
    }
#pragma warning restore CA1416
}
