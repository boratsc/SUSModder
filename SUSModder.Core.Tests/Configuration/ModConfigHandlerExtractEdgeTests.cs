using System.IO.Compression;
using System.Text;
using SUSModder.Core.Configuration;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Configuration;

/// <summary>
/// SUS-72 (D): brzegowe przypadki rozpakowania konfiguracji (LoadConfigFromFile -> ExtractConfig)
/// do katalogu danych gry. Katalog docelowy jest zawsze tymczasowy, nigdy realny AppData.
/// </summary>
public class ModConfigHandlerExtractEdgeTests : IDisposable
{
    private readonly TempDirectory _temp = new("config-edge");

    private string Archive(string fileName, params (string Name, string Content)[] entries)
    {
        string path = Path.Combine(_temp.Path, fileName);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(content);
        }
        return path;
    }

    private string Game()
    {
        string path = Path.Combine(_temp.Path, "game");
        Directory.CreateDirectory(path);
        return path;
    }

    [Theory]
    [InlineData("dir//x.txt")]
    [InlineData("./x.txt")]
    [InlineData("a/./x.txt")]
    [InlineData("nested/../x.txt")]
    [InlineData("mira_presets/../mira_presets/x.json")]
    [InlineData("x.txt.")]
    [InlineData("x.txt ")]
    [InlineData("dir./x.txt")]
    [InlineData("dir /x.txt")]
    [InlineData("a<b.txt")]
    [InlineData("a|b.txt")]
    [InlineData("a?b.txt")]
    [InlineData("a*b.txt")]
    [InlineData("a\"b.txt")]
    [InlineData("a\u0001b.txt")]
    public void ExtractConfig_RejectsSuspiciousNamesAndWritesNothing(string name)
    {
        string game = Game();
        File.WriteAllText(Path.Combine(game, "good.txt"), "original");
        var zip = Archive("bad.zip", ("good.txt", "new"), (name, "bad"));

        Assert.Throws<UnsafeConfigArchiveException>(() => ModConfigHandler.ExtractConfig(zip, game));

        Assert.Equal("original", File.ReadAllText(Path.Combine(game, "good.txt")));
        Assert.Equal(new[] { "good.txt" }, Directory.GetFileSystemEntries(game).Select(Path.GetFileName).ToArray());
    }

    [Fact]
    public void ExtractConfig_TraversalInIgnoredEntry_StillRejectsWholeArchive()
    {
        // Wpis ".dll" zostałby pominięty, ale ".." w ścieżce odrzuca całe archiwum, zanim cokolwiek zapisano.
        string game = Game();
        File.WriteAllText(Path.Combine(game, "settings.txt"), "original");
        var zip = Archive("bad.zip", ("settings.txt", "new"), ("../evil.dll", "x"));

        Assert.Throws<UnsafeConfigArchiveException>(() => ModConfigHandler.ExtractConfig(zip, game));

        Assert.Equal("original", File.ReadAllText(Path.Combine(game, "settings.txt")));
        Assert.False(File.Exists(Path.Combine(_temp.Path, "evil.dll")));
    }

    [Fact]
    public void ExtractConfig_RejectedArchive_DoesNotCreatePresetDirectories()
    {
        string game = Game();
        var zip = Archive("bad.zip", ("mira_presets/sub/ok.json", "ok"), ("mira_presets/../../escape.json", "bad"));

        Assert.Throws<UnsafeConfigArchiveException>(() => ModConfigHandler.ExtractConfig(zip, game));

        Assert.Empty(Directory.GetFileSystemEntries(game));
    }

    [Fact]
    public void ExtractConfig_IgnoresFilesOutsideSettingsAndPresets()
    {
        string game = Game();
        var zip = Archive("mixed.zip",
            ("readme.md", "r"), ("tool.exe", "x"), ("data/y.bin", "y"), ("mira_presets", "file-named-like-dir"),
            ("Mira_Presets/case.json", "case"), ("settings.txt", "kept"));

        ModConfigHandler.ExtractConfig(zip, game);

        Assert.Equal(new[] { "settings.txt" }, Directory.GetFileSystemEntries(game).Select(Path.GetFileName).ToArray());
    }

    [Fact]
    public void ExtractConfig_ReplacesExistingFilesAndKeepsUnrelatedOnes()
    {
        string game = Game();
        File.WriteAllText(Path.Combine(game, "settings.txt"), "old");
        File.WriteAllText(Path.Combine(game, "other.txt"), "untouched");
        Directory.CreateDirectory(Path.Combine(game, "mira_presets"));
        File.WriteAllText(Path.Combine(game, "mira_presets", "keep.json"), "keep");
        var zip = Archive("ok.zip", ("settings.txt", "new"), ("mira_presets/p.json", "preset"));

        ModConfigHandler.ExtractConfig(zip, game);

        Assert.Equal("new", File.ReadAllText(Path.Combine(game, "settings.txt")));
        Assert.Equal("untouched", File.ReadAllText(Path.Combine(game, "other.txt")));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(game, "mira_presets", "keep.json")));
        Assert.Equal("preset", File.ReadAllText(Path.Combine(game, "mira_presets", "p.json")));
        // Po udanym zapisie nie zostają pliki robocze (losowe nazwy).
        Assert.Equal(4, Directory.GetFiles(game, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public void ExtractConfig_WindowsSeparatorsInPresetPath_AreExtractedUnderPresets()
    {
        string game = Game();
        var zip = Archive("win.zip", ("mira_presets\\sub\\p.json", "preset"));

        ModConfigHandler.ExtractConfig(zip, game);

        Assert.Equal("preset", File.ReadAllText(Path.Combine(game, "mira_presets", "sub", "p.json")));
    }

    [Fact]
    public void ExtractConfig_EmptyArchive_IsNoOp()
    {
        string game = Game();
        File.WriteAllText(Path.Combine(game, "settings.txt"), "old");
        var zip = Archive("empty.zip");

        ModConfigHandler.ExtractConfig(zip, game);

        Assert.Equal("old", File.ReadAllText(Path.Combine(game, "settings.txt")));
    }

    [Fact]
    public void ExtractConfig_DuplicateEntryNames_LastOneWins()
    {
        string game = Game();
        var zip = Archive("dup.zip", ("settings.txt", "first"), ("settings.txt", "second"));

        ModConfigHandler.ExtractConfig(zip, game);

        Assert.Equal("second", File.ReadAllText(Path.Combine(game, "settings.txt")));
    }

    [Fact]
    public void ExtractConfig_MissingDestination_IsCreated()
    {
        string game = Path.Combine(_temp.Path, "does", "not", "exist");
        var zip = Archive("ok.zip", ("settings.txt", "new"));

        ModConfigHandler.ExtractConfig(zip, game);

        Assert.Equal("new", File.ReadAllText(Path.Combine(game, "settings.txt")));
    }

    [Fact]
    public void ExtractConfig_ExistingFileSymlink_IsRejectedAndTargetUntouched()
    {
        string game = Game();
        string outside = Path.Combine(_temp.Path, "outside.txt");
        File.WriteAllText(outside, "outside");
        try { File.CreateSymbolicLink(Path.Combine(game, "settings.txt"), outside); }
        catch (UnauthorizedAccessException) { return; }
        catch (IOException) { return; }
        catch (PlatformNotSupportedException) { return; }
        var zip = Archive("ok.zip", ("settings.txt", "new"));

        Assert.Throws<UnsafeConfigArchiveException>(() => ModConfigHandler.ExtractConfig(zip, game));

        Assert.Equal("outside", File.ReadAllText(outside));
    }

    [Fact]
    public void ExtractConfig_CorruptEntryData_LeavesNoTempFilesAndKeepsLaterTargets()
    {
        string game = Game();
        File.WriteAllText(Path.Combine(game, "a.txt"), "old-a");
        File.WriteAllText(Path.Combine(game, "b.txt"), "old-b");
        string zip = Archive("corrupt.zip", ("a.txt", "new-a"), ("b.txt", new string('b', 4000)));
        CorruptEntryData(zip, "b.txt");

        Assert.Throws<InvalidDataException>(() => ModConfigHandler.ExtractConfig(zip, game));

        Assert.Equal("old-b", File.ReadAllText(Path.Combine(game, "b.txt")));
        Assert.Equal(2, Directory.GetFiles(game).Length);
        // BUG?: rozpakowanie nie jest atomowe między plikami. Uszkodzony wpis (CRC/strumień) wykrywa się dopiero
        // przy kopiowaniu, więc a.txt jest już nadpisany, choć import jako całość się nie powiódł.
        Assert.Equal("new-a", File.ReadAllText(Path.Combine(game, "a.txt")));
    }

    private static void CorruptEntryData(string zipPath, string entryName)
    {
        byte[] bytes = File.ReadAllBytes(zipPath);
        byte[] name = Encoding.ASCII.GetBytes(entryName);
        // Nagłówek lokalny: 30 bajtów + nazwa (+ extra=0), potem dane. Zniekształcamy blok deflate (BTYPE=11).
        int header = IndexOf(bytes, name) + name.Length;
        for (int i = 0; i < 6; i++) bytes[header + i] = 0xFF;
        File.WriteAllBytes(zipPath, bytes);
    }

    private static int IndexOf(byte[] haystack, byte[] needle)
    {
        for (int i = 0; i <= haystack.Length - needle.Length; i++)
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle)) return i;
        throw new InvalidOperationException("entry name not found");
    }

    public void Dispose() => _temp.Dispose();
}
