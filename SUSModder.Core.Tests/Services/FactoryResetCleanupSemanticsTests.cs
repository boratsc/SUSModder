using System.IO;
using System.Reflection;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// Blokuje świadome rozróżnienie dwóch pomocników o tej samej nazwie (SUS-35):
/// reset fabryczny usuwa także pliki tylko do odczytu i chroni tokeny właściciela,
/// a sprzątanie Epic jest w pełni best-effort. Nie scalać mechanicznie.
/// </summary>
public sealed class FactoryResetCleanupSemanticsTests
{
    [Fact]
    public void ClearDirectoryContents_DeletesReadonlyFileAndPreservesOwnerTokens()
    {
        using var root = new TempDirectory("factory-reset-cleanup");
        var normal = Path.Combine(root.Path, "settings.json");
        var readonlyFile = Path.Combine(root.Path, "cache.dat");
        var tokens = Path.Combine(root.Path, PackOwnerTokenStore.FileName);
        File.WriteAllText(normal, "{}");
        File.WriteAllText(readonlyFile, "x");
        File.SetAttributes(readonlyFile, FileAttributes.ReadOnly);
        File.WriteAllText(tokens, "secret");

        ApplicationFactoryResetService.ClearDirectoryContents(root.Path);

        Assert.False(File.Exists(normal));
        Assert.False(File.Exists(readonlyFile));
        Assert.True(File.Exists(tokens));
    }

    [Fact]
    public void EpicTryDeleteFile_IsBestEffort_MissingPathDoesNotThrow()
    {
        using var root = new TempDirectory("epic-try-delete");
        var existing = Path.Combine(root.Path, "tmp.bin");
        File.WriteAllText(existing, "x");
        var method = typeof(EpicVersionManager).GetMethod("TryDeleteFile",
            BindingFlags.Static | BindingFlags.NonPublic)!;

        var missing = Path.Combine(root.Path, "does-not-exist.bin");
        var exception = Record.Exception(() => method.Invoke(null, [missing]));

        Assert.Null(exception);
        Assert.False(File.Exists(missing));

        method.Invoke(null, [existing]);
        Assert.False(File.Exists(existing));
    }
}
