using System;
using System.IO;
using System.Linq;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.Utilities;

public class ApplicationPathsTests
{
    [Fact]
    public void GetApplicationDirectory_ReturnsBaseDirectory()
    {
        Assert.Equal(AppContext.BaseDirectory, ApplicationPaths.GetApplicationDirectory());
    }

    [Fact]
    public void AppSettingsPath_EndsWithAppSettingsJson()
    {
        Assert.Equal("appsettings.json", Path.GetFileName(ApplicationPaths.AppSettingsPath));
        Assert.Equal(AppContext.BaseDirectory, Path.GetDirectoryName(ApplicationPaths.AppSettingsPath)! + Path.DirectorySeparatorChar);
    }

    [Fact]
    public void ProcessPath_IsNotUsedToLocateAppSettings()
    {
        var root = AppContext.BaseDirectory;
        while (root != null && !Directory.Exists(Path.Combine(root, "SUSModder.Core"))) root = Path.GetDirectoryName(root);
        if (root == null) return; // brak źródeł obok binarek (np. CI z artefaktem)

        var offenders = new[] { "SUSModder.Core", "SUSModder" }
            .SelectMany(d => Directory.EnumerateFiles(Path.Combine(root, d), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => File.ReadAllLines(f).Any(l => l.Contains("ProcessPath") && l.Contains("appsettings", StringComparison.OrdinalIgnoreCase)))
            .ToList();
        Assert.Empty(offenders);
    }
}
