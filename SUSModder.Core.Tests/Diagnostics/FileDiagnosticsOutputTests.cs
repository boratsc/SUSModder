using System.Threading.Tasks;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Diagnostics;

/// <summary>SUS-38 faza 2: plikowy sink diagnostyki.</summary>
public class FileDiagnosticsOutputTests : IDisposable
{
    private readonly TempDirectory _temp = new("diag-file");

    public void Dispose() => _temp.Dispose();

    private string LogPath => Path.Combine(_temp.Path, "logs", "t.log");

    [Fact]
    public void Write_CreatesDirectoryAndAppendsTimestampedLine()
    {
        var sink = new FileDiagnosticsOutput(LogPath);
        sink.Write("pierwsza");
        sink.Write("druga\r\nlinia");

        var lines = File.ReadAllLines(LogPath);
        Assert.Equal(2, lines.Length);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z pierwsza$", lines[0]);
        Assert.EndsWith("druga | linia", lines[1]);
    }

    [Theory]
    [InlineData("login token=abc123 koniec", "abc123")]
    [InlineData("Authorization: Bearer eyJhbGciOi.xyz", "eyJhbGciOi")]
    [InlineData("url?api_key=SEKRET&x=1", "SEKRET")]
    [InlineData("{\"password\": \"hunter2\"}", "hunter2")]
    public void Write_MasksSecrets(string input, string secret)
    {
        new FileDiagnosticsOutput(LogPath).Write(input);
        var text = File.ReadAllText(LogPath);
        Assert.DoesNotContain(secret, text);
        Assert.Contains("***", text);
    }

    [Fact]
    public void Write_RotatesBySizeAndKeepsMaxFiles()
    {
        var sink = new FileDiagnosticsOutput(LogPath, maxBytes: 200, maxFiles: 3);
        for (var i = 0; i < 40; i++) sink.Write($"wpis numer {i} " + new string('x', 30));

        Assert.True(File.Exists(LogPath));
        Assert.True(File.Exists(LogPath + ".1"));
        Assert.True(File.Exists(LogPath + ".2"));
        Assert.False(File.Exists(LogPath + ".3"));
        Assert.All(new[] { LogPath, LogPath + ".1", LogPath + ".2" }, p => Assert.True(new FileInfo(p).Length <= 200));
        Assert.Contains("wpis numer 39", File.ReadAllText(LogPath));
    }

    [Fact]
    public void Write_Parallel_NoLostLines()
    {
        var sink = new FileDiagnosticsOutput(LogPath);
        Parallel.For(0, 200, i => sink.Write($"linia-{i}"));

        var lines = File.ReadAllLines(LogPath);
        Assert.Equal(200, lines.Length);
        Assert.Equal(200, lines.Select(l => l[(l.IndexOf(' ') + 1)..]).Distinct().Count());
    }

    [Fact]
    public void Write_UnwritablePath_DoesNotThrow()
    {
        // Ścieżka logu wskazuje na istniejący katalog: zapis musi się nie udać po cichu.
        Directory.CreateDirectory(LogPath);
        var ex = Record.Exception(() => new FileDiagnosticsOutput(LogPath).Write("x"));
        Assert.Null(ex);
    }

    [Fact]
    public void Write_EmptyLine_IsIgnored()
    {
        new FileDiagnosticsOutput(LogPath).Write("  ");
        Assert.False(File.Exists(LogPath));
    }
}
