using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Utilities;

public class FileSystemUtilitiesCopyTests
{
    private static string CreateTempRoot() =>
        Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", "CopyDirectoryContents", Guid.NewGuid().ToString("N"));

    [Fact]
    public void CopyDirectoryContents_CopiesNestedSubdirectories()
    {
        var root = CreateTempRoot();
        try
        {
            var source = Path.Combine(root, "source");
            var target = Path.Combine(root, "target");
            Directory.CreateDirectory(Path.Combine(source, "a", "b"));
            File.WriteAllText(Path.Combine(source, "top.txt"), "top");
            File.WriteAllText(Path.Combine(source, "a", "mid.txt"), "mid");
            File.WriteAllText(Path.Combine(source, "a", "b", "deep.txt"), "deep");

            FileSystemUtilities.CopyDirectoryContents(source, target);

            Assert.Equal("top", File.ReadAllText(Path.Combine(target, "top.txt")));
            Assert.Equal("mid", File.ReadAllText(Path.Combine(target, "a", "mid.txt")));
            Assert.Equal("deep", File.ReadAllText(Path.Combine(target, "a", "b", "deep.txt")));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CopyDirectoryContents_OverwritesExistingFile()
    {
        var root = CreateTempRoot();
        try
        {
            var source = Path.Combine(root, "source");
            var target = Path.Combine(root, "target");
            Directory.CreateDirectory(source);
            Directory.CreateDirectory(target);
            File.WriteAllText(Path.Combine(source, "data.txt"), "new");
            File.WriteAllText(Path.Combine(target, "data.txt"), "old");

            FileSystemUtilities.CopyDirectoryContents(source, target);

            Assert.Equal("new", File.ReadAllText(Path.Combine(target, "data.txt")));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CopyDirectoryContents_CreatesEmptySubdirectory()
    {
        var root = CreateTempRoot();
        try
        {
            var source = Path.Combine(root, "source");
            var target = Path.Combine(root, "target");
            Directory.CreateDirectory(Path.Combine(source, "empty"));

            FileSystemUtilities.CopyDirectoryContents(source, target);

            Assert.True(Directory.Exists(Path.Combine(target, "empty")));
            Assert.Empty(Directory.GetFileSystemEntries(Path.Combine(target, "empty")));
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }
}
