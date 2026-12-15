using System;
using System.IO;
using SUSModder.Core.GameIntegration;
using Xunit;

namespace SUSModder.Core.Tests.GameIntegration;

/// <summary>Skan linków (kanon dla kopii w ModInstanceInstaller): czyste drzewo, link w środku, fail-closed.</summary>
public sealed class RepairSessionCopyGuardScanTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "susmodder-scan-" + Guid.NewGuid().ToString("N"));

    public RepairSessionCopyGuardScanTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void HasAnyReparsePoint_PlainTree_ReturnsFalse()
    {
        Directory.CreateDirectory(Path.Combine(_root, "a", "b"));
        File.WriteAllText(Path.Combine(_root, "a", "b", "f.txt"), "x");
        Assert.False(RepairSessionCopyGuard.HasAnyReparsePoint(_root));
    }

    [Fact]
    public void HasAnyReparsePoint_NestedSymlink_ReturnsTrue()
    {
        var outside = Path.Combine(_root, "outside");
        var tree = Path.Combine(_root, "tree", "sub");
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(tree);
        try { Directory.CreateSymbolicLink(Path.Combine(tree, "link"), outside); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or PlatformNotSupportedException) { return; }
        Assert.True(RepairSessionCopyGuard.HasAnyReparsePoint(Path.Combine(_root, "tree")));
    }

    [Fact]
    public void HasAnyReparsePoint_UnreadablePath_FailsClosed()
    {
        // Katalog nie istnieje: enumeracja rzuca, a skan ma uznać to za "jest link".
        Assert.True(RepairSessionCopyGuard.HasAnyReparsePoint(Path.Combine(_root, "missing")));
    }
}
