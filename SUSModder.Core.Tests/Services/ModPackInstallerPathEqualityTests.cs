using System.IO;
using System.Reflection;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;
using Xunit;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// SUS-35: prywatny <c>ModPackInstaller.PathsEqual</c> (kontrola bezpieczeństwa/cleanup naprawy) musi zachować
/// starą semantykę po delegacji do <see cref="InstallTargetBinding.Matches"/>. Tylko katalogi tymczasowe.
/// </summary>
public sealed class ModPackInstallerPathEqualityTests
{
    private static readonly MethodInfo PathsEqual = typeof(ModPackInstaller).GetMethod(
        "PathsEqual", BindingFlags.Static | BindingFlags.NonPublic)!;

    private static bool Invoke(string? left, string? right)
        => (bool)PathsEqual.Invoke(null, [left, right])!;

    [Theory]
    [InlineData(null, null)]
    [InlineData(null, "C:\\temp")]
    [InlineData("C:\\temp", null)]
    [InlineData("", "")]
    [InlineData("  ", "  ")]
    [InlineData("\t", "C:\\temp")]
    public void NullEmptyWhitespace_IsNeverEqual(string? left, string? right)
        => Assert.False(Invoke(left, right));

    [Fact]
    public void SamePathIgnoringCaseAndTrailingSeparator_IsEqual()
    {
        using var root = new TempDirectory("paths-equal");
        var path = Path.Combine(root.Path, "Mods");
        Directory.CreateDirectory(path);

        Assert.True(Invoke(path, path.ToUpperInvariant()));
        Assert.True(Invoke(path + Path.DirectorySeparatorChar, path));
        Assert.True(Invoke(path + Path.DirectorySeparatorChar, path.ToUpperInvariant() + Path.DirectorySeparatorChar));
    }

    [Fact]
    public void VolumeRoot_EqualsItself_ButNotAChild()
    {
        using var temp = new TempDirectory("paths-root");
        var root = Path.GetPathRoot(Path.GetFullPath(temp.Path));
        Assert.False(string.IsNullOrEmpty(root));

        Assert.True(Invoke(root, root));
        Assert.False(Invoke(root, temp.Path));
        Assert.False(Invoke(temp.Path, root));
    }

    [Fact]
    public void DifferentOrInvalidPaths_AreNotEqual()
    {
        using var root = new TempDirectory("paths-different");
        var first = Path.Combine(root.Path, "A");
        var second = Path.Combine(root.Path, "B");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);

        Assert.False(Invoke(first, second));
        // Ścieżka niemożliwa do znormalizowania => fałsz (fail closed), nie wyjątek.
        Assert.False(Invoke("C:\\invalid\0path", first));
        Assert.False(Invoke(first, "C:\\invalid\0path"));
    }
}
