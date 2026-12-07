using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Utilities;

public class FileSystemUtilitiesTests
{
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
        // -LiteralPath: '[' i ']' są dozwolone w nazwach Windows, a -Path potraktowałby je jako
        // wildcard i mógłby usunąć OBCY katalog z uprawnieniami administratora.
        Assert.Contains("Test-Path -LiteralPath '", script);
        Assert.Contains("Remove-Item -LiteralPath '", script);
        Assert.DoesNotContain("Test-Path '", script);
        Assert.DoesNotContain("Remove-Item -Path '", script);
        // apostrof podwojony; wildcard zachowany literalnie
        Assert.Contains("Bob''s Mod[X]", script);
    }
}
