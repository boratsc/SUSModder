using System.IO;
using System.Reflection;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// Blokuje kontrakt ResolveInstanceBase (SUS-35): katalog płaski i zagnieżdżony
/// AmongUs jak w PathSettings.GetActualModPath, a pusta ścieżka wraca bez zmian
/// (bez sprawdzania CWD-zależnego "AmongUs"). Osobna metoda, nie scalona mechanicznie.
/// </summary>
public sealed class ResolveInstanceBaseTests
{
    private static string Call(string installPath)
    {
        var method = typeof(InstanceToModPackMapper).GetMethod("ResolveInstanceBase",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        return (string)method.Invoke(null, [installPath])!;
    }

    [Fact]
    public void FlatDirectory_ReturnsInstallPath()
    {
        using var root = new TempDirectory("instance-base-flat");

        Assert.Equal(root.Path, Call(root.Path));
    }

    [Fact]
    public void NestedAmongUs_ReturnsNestedPath()
    {
        using var root = new TempDirectory("instance-base-nested");
        var nested = Path.Combine(root.Path, "AmongUs");
        Directory.CreateDirectory(nested);

        Assert.Equal(nested, Call(root.Path));
    }

    [Fact]
    public void EmptyPath_ReturnsEmptyWithoutTouchingFilesystem()
    {
        Assert.Equal(string.Empty, Call(string.Empty));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void MatchesCanonical_ForEmptyAndWhitespace(string installPath)
    {
        Assert.Equal(PathSettings.GetActualModPath(installPath), Call(installPath));
    }

    [Fact]
    public void MatchesCanonical_ForNonexistentPath()
    {
        var missing = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", "missing-" + Guid.NewGuid().ToString("N"));
        Assert.False(Directory.Exists(missing));

        Assert.Equal(PathSettings.GetActualModPath(missing), Call(missing));
    }

    [Fact]
    public void MatchesCanonical_ForFlatAndNestedDirectories()
    {
        using var flat = new TempDirectory("instance-base-flat-canon");
        Assert.Equal(PathSettings.GetActualModPath(flat.Path), Call(flat.Path));

        using var nested = new TempDirectory("instance-base-nested-canon");
        Directory.CreateDirectory(Path.Combine(nested.Path, "AmongUs"));
        Assert.Equal(PathSettings.GetActualModPath(nested.Path), Call(nested.Path));
    }
}
