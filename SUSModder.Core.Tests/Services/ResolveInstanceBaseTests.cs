using System.IO;
using System.Reflection;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;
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
}
