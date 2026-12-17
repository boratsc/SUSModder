using System.Reflection;
using System.Security.Cryptography;
using SUSModder.Core.Services;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Utilities;

/// <summary>SUS-35: charakteryzacja zachowania przed scaleniem duplikatów (kopiowanie katalogu, SHA256 pliku).</summary>
public class Sus35CharacterizationTests
{
    private static string Temp() =>
        Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", "Sus35", Guid.NewGuid().ToString("N"));

    private static void Populate(string source)
    {
        Directory.CreateDirectory(Path.Combine(source, "a", "b"));
        Directory.CreateDirectory(Path.Combine(source, "empty"));
        File.WriteAllText(Path.Combine(source, "top.txt"), "top");
        File.WriteAllText(Path.Combine(source, "a", "b", "deep.txt"), "deep");
    }

    private static string[] Snapshot(string root) =>
        Directory.GetFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(root, p) + (File.Exists(p) ? ":" + File.ReadAllText(p) : "/"))
            .OrderBy(s => s, StringComparer.Ordinal).ToArray();

    [Fact]
    public void CopyDirectoryContents_ReproducesTreeEmptyDirsAndOverwrites()
    {
        var root = Temp();
        try
        {
            var source = Path.Combine(root, "s");
            var target = Path.Combine(root, "t");
            Populate(source);
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(target, "top.txt"), "old");
            File.WriteAllText(Path.Combine(target, "extra.txt"), "keep");

            FileSystemUtilities.CopyDirectoryContents(source, target);

            Assert.Equal("top", File.ReadAllText(Path.Combine(target, "top.txt")));
            Assert.Equal("keep", File.ReadAllText(Path.Combine(target, "extra.txt")));
            Assert.True(Directory.Exists(Path.Combine(target, "empty")));
            Assert.Equal("deep", File.ReadAllText(Path.Combine(target, "a", "b", "deep.txt")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void CopyDirectoryContents_EmptySourceCreatesTarget_MissingSourceThrows()
    {
        var root = Temp();
        try
        {
            var source = Path.Combine(root, "s");
            Directory.CreateDirectory(source);
            FileSystemUtilities.CopyDirectoryContents(source, Path.Combine(root, "t"));
            Assert.True(Directory.Exists(Path.Combine(root, "t")));
            Assert.Throws<DirectoryNotFoundException>(() =>
                FileSystemUtilities.CopyDirectoryContents(Path.Combine(root, "none"), Path.Combine(root, "t2")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void ComputeFileHex_MatchesAsyncAndLowercaseSha256()
    {
        var root = Temp();
        Directory.CreateDirectory(root);
        try
        {
            var file = Path.Combine(root, "f.bin");
            var bytes = new byte[] { 1, 2, 3, 250, 255 };
            File.WriteAllBytes(file, bytes);
            var expected = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

            Assert.Equal(expected, Sha256Verifier.ComputeFileHex(file));
            Assert.Equal(expected, Sha256Verifier.ComputeFileHexAsync(file).GetAwaiter().GetResult());
            Assert.Throws<FileNotFoundException>(() => Sha256Verifier.ComputeFileHex(Path.Combine(root, "none")));
        }
        finally { Directory.Delete(root, true); }
    }

    // Wersja ModInstanceInstaller.CopyDirectoryRecursive (przed scaleniem) daje to samo drzewo co kanon.
    [Fact]
    public void LegacyCloneCopy_ProducedSameTreeAsCanon()
    {
        var method = typeof(ModInstanceInstaller).GetMethod("CopyDirectoryRecursive",
            BindingFlags.NonPublic | BindingFlags.Static);
        if (method == null) return; // po scaleniu metoda nie istnieje
        var root = Temp();
        try
        {
            var source = Path.Combine(root, "s");
            Populate(source);
            method.Invoke(null, new object[] { source, Path.Combine(root, "legacy") });
            FileSystemUtilities.CopyDirectoryContents(source, Path.Combine(root, "canon"));
            Assert.Equal(Snapshot(Path.Combine(root, "canon")), Snapshot(Path.Combine(root, "legacy")));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
