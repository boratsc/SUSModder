using System.IO.Compression;
using SUSModder.Core.Configuration;

namespace SUSModder.Core.Tests.Configuration;

public class ModConfigHandlerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sus-config-tests-" + Guid.NewGuid().ToString("N"));

    private string Archive(params (string Name, string Content)[] entries)
    {
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, "config.zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            using var writer = new StreamWriter(archive.CreateEntry(name).Open());
            writer.Write(content);
        }
        return path;
    }

    [Fact]
    public void ExtractConfig_PreservesPresetsAndLegacyFlattenedTxt()
    {
        var zip = Archive(("nested/settings.txt", "settings"), ("mira_presets/sub/preset.txt", "preset"),
            ("mira_presets/sub/data.json", "data"));
        string destination = Path.Combine(_root, "game");
        ModConfigHandler.ExtractConfig(zip, destination);
        Assert.Equal("settings", File.ReadAllText(Path.Combine(destination, "settings.txt")));
        Assert.Equal("preset", File.ReadAllText(Path.Combine(destination, "preset.txt")));
        Assert.Equal("data", File.ReadAllText(Path.Combine(destination, "mira_presets", "sub", "data.json")));
    }

    [Theory]
    [InlineData("mira_presets/../../escape.json")]
    [InlineData("mira_presets/../../escape.txt")]
    [InlineData("mira_presets\\..\\..\\escape.json")]
    [InlineData("C:/escape.txt")]
    [InlineData("/escape.txt")]
    [InlineData("mira_presets/file.txt:stream")]
    public void ExtractConfig_RejectsUnsafeEntriesBeforeWriting(string name)
    {
        var zip = Archive(("good.txt", "new"), (name, "bad"));
        string destination = Path.Combine(_root, "game");
        Directory.CreateDirectory(destination);
        File.WriteAllText(Path.Combine(destination, "good.txt"), "original");
        Assert.Throws<UnsafeConfigArchiveException>(() => ModConfigHandler.ExtractConfig(zip, destination));
        Assert.Equal("original", File.ReadAllText(Path.Combine(destination, "good.txt")));
        Assert.False(File.Exists(Path.Combine(_root, "escape.json")));
        Assert.False(File.Exists(Path.Combine(_root, "escape.txt")));
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef", true)]
    [InlineData("ABCDEF0123456789ABCDEF0123456789", true)]
    [InlineData("../0123456789abcdef0123456789abcdef", false)]
    [InlineData("0123456789abcdef0123456789abcde/", false)]
    [InlineData("0123456789abcdef0123456789abcdeg", false)]
    [InlineData("", false)]
    public void Hash_OnlyAcceptsGuidNHex(string hash, bool valid) =>
        Assert.Equal(valid, ModConfigHandler.IsValidConfigHash(hash));

    [Fact]
    public async Task LoadServerConfig_RejectsInvalidHashBeforeConfigurationOrNetwork() =>
        await Assert.ThrowsAsync<ArgumentException>(() => ModConfigHandler.LoadServerConfigAsync("../escape"));

    [Fact]
    public void ExtractConfig_RejectsExistingDirectorySymlink()
    {
        var zip = Archive(("mira_presets/preset.json", "bad"));
        string destination = Path.Combine(_root, "game");
        string outside = Path.Combine(_root, "outside");
        Directory.CreateDirectory(destination);
        Directory.CreateDirectory(outside);
        try { Directory.CreateSymbolicLink(Path.Combine(destination, "mira_presets"), outside); }
        catch (UnauthorizedAccessException) { return; }
        catch (IOException) { return; }
        catch (PlatformNotSupportedException) { return; }
        Assert.Throws<UnsafeConfigArchiveException>(() => ModConfigHandler.ExtractConfig(zip, destination));
        Assert.False(File.Exists(Path.Combine(outside, "preset.json")));
    }

    [Fact]
    public void ExtractConfig_CorruptArchive_ThrowsInvalidDataNotUnsafe()
    {
        Directory.CreateDirectory(_root);
        string corrupt = Path.Combine(_root, "corrupt.zip");
        File.WriteAllText(corrupt, "to nie jest zip");
        string destination = Path.Combine(_root, "game2");
        // Uszkodzony/nie-zip plik to InvalidDataException (z ZipFile.OpenRead), NIE UnsafeConfigArchiveException.
        Assert.Throws<InvalidDataException>(() => ModConfigHandler.ExtractConfig(corrupt, destination));
    }

    [Fact]
    public void ExtractConfig_JunctionAboveRoot_IsAccepted()
    {
        if (!OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(_root);
        string realBase = Path.Combine(_root, "real");
        string realGame = Path.Combine(realBase, "AmongUs");
        Directory.CreateDirectory(realGame);
        string link = Path.Combine(_root, "link");

        // Junction (mklink /J) nie wymaga uprawnień administratora, w przeciwieństwie do symlinków.
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{realBase}\"")
        { UseShellExecute = false, CreateNoWindow = true };
        using var proc = System.Diagnostics.Process.Start(psi)!;
        if (!proc.WaitForExit(10000) || proc.ExitCode != 0 || !Directory.Exists(link))
            return; // środowisko nie pozwala na junction — pomiń

        try
        {
            var zip = Archive(("settings.txt", "ok"));
            string root = Path.Combine(link, "AmongUs");

            // Junction jest POWYŻEJ root (root = link/AmongUs) — nie wolno go odrzucić.
            ModConfigHandler.ExtractConfig(zip, root);
            Assert.Equal("ok", File.ReadAllText(Path.Combine(realGame, "settings.txt")));
        }
        finally
        {
            // Usuń SAM junction nierekursywnie (nie kasuje zawartości celu), żeby Dispose nie wszedł w link.
            try { if (Directory.Exists(link)) Directory.Delete(link, false); } catch { }
        }
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }
}
