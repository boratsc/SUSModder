using SUSModder.Core.Configuration;
using SUSModder.Core.Tests.Support;
using Xunit;

namespace SUSModder.Core.Tests.Configuration;

/// <summary>SUS-72 (SUStats): zapis i usuwanie ApiSet.ini. Wyłącznie dane testowe i katalogi tymczasowe.</summary>
public class ApiSetManagerTests : IDisposable
{
    private readonly TempDirectory _temp = new("apiset");
    private string FilePath => Path.Combine(_temp.Path, "SUStats", "ApiSet.ini");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Save_WritesAllKeysAndCreatesMissingDirectory()
    {
        Assert.False(Directory.Exists(Path.GetDirectoryName(FilePath)));

        var ok = ApiSetManager.SaveApiSetFile(FilePath, "test-token", "https://stats.example.test/api", "test-secret");

        Assert.True(ok);
        var lines = File.ReadAllLines(FilePath);
        Assert.Equal(
            ["EnableApiExport=true", "ApiToken=test-token", "ApiEndpoint=https://stats.example.test/api", "SaveLocalBackup=true", "Secret=test-secret"],
            lines);
    }

    [Fact]
    public void Save_OverwritesExistingFile()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, "stara zawartosc\nApiToken=old");

        Assert.True(ApiSetManager.SaveApiSetFile(FilePath, "new", "https://e.test", "s"));

        var text = File.ReadAllText(FilePath);
        Assert.DoesNotContain("old", text);
        Assert.Contains("ApiToken=new", text);
    }

    [Fact]
    public void Save_WritesUtf8WithBom()
    {
        // Encoding.UTF8 w File.WriteAllText zapisuje BOM; charakteryzujemy obecne zachowanie (gra czyta plik ini).
        Assert.True(ApiSetManager.SaveApiSetFile(FilePath, "t", "https://e.test", "s"));
        var bytes = File.ReadAllBytes(FilePath);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
    }

    [Theory]
    [InlineData("", "t", "e", "s", "Ścieżka")]
    [InlineData("   ", "t", "e", "s", "Ścieżka")]
    [InlineData("PATH", "", "e", "s", "Token")]
    [InlineData("PATH", " ", "e", "s", "Token")]
    [InlineData("PATH", "t", "", "s", "Endpoint")]
    [InlineData("PATH", "t", "e", "  ", "Secret")]
    public void Save_RejectsBlankArgumentsWithoutTouchingDisk(string path, string token, string endpoint, string secret, string whichLogged)
    {
        var log = new RecordingDiagnosticsOutput();
        var target = path == "PATH" ? FilePath : path;

        var ok = ApiSetManager.SaveApiSetFile(target, token, endpoint, secret, log);

        Assert.False(ok);
        Assert.Contains(log.Lines, l => l.Contains("BŁĄD") && l.Contains(whichLogged));
        Assert.False(File.Exists(FilePath));
        Assert.False(Directory.Exists(Path.GetDirectoryName(FilePath)));
    }

    [Fact]
    public void Save_ReturnsFalseWhenTargetIsADirectory()
    {
        Directory.CreateDirectory(FilePath); // ścieżka pliku zajęta przez katalog
        var log = new RecordingDiagnosticsOutput();

        Assert.False(ApiSetManager.SaveApiSetFile(FilePath, "t", "e", "s", log));
        Assert.Contains(log.Lines, l => l.Contains("BŁĄD"));
        Assert.True(Directory.Exists(FilePath));
    }

    [Fact]
    public void Save_ReturnsFalseWhenParentIsAFile()
    {
        var blocker = Path.Combine(_temp.Path, "blocker");
        File.WriteAllText(blocker, "x");

        Assert.False(ApiSetManager.SaveApiSetFile(Path.Combine(blocker, "ApiSet.ini"), "t", "e", "s"));
        Assert.Equal("x", File.ReadAllText(blocker));
    }

    [Fact]
    public void Save_WithoutDiagnosticsOutputDoesNotThrow()
    {
        Assert.True(ApiSetManager.SaveApiSetFile(FilePath, "t", "e", "s", null));
    }

    [Fact]
    public void Save_LogDoesNotLeakTokenOrSecret()
    {
        var log = new RecordingDiagnosticsOutput();
        Assert.True(ApiSetManager.SaveApiSetFile(FilePath, "TOKEN-VALUE-123", "https://e.test", "SECRET-VALUE-456", log));

        Assert.NotEmpty(log.Lines);
        Assert.DoesNotContain(log.Lines, l => l.Contains("TOKEN-VALUE-123") || l.Contains("SECRET-VALUE-456"));
    }

    [Fact]
    public void Remove_DeletesExistingFile()
    {
        Assert.True(ApiSetManager.SaveApiSetFile(FilePath, "t", "e", "s"));

        Assert.True(ApiSetManager.RemoveApiSetFile(FilePath));
        Assert.False(File.Exists(FilePath));
        Assert.True(Directory.Exists(Path.GetDirectoryName(FilePath))); // katalog zostaje
    }

    [Fact]
    public void Remove_MissingFileIsSuccess()
    {
        var log = new RecordingDiagnosticsOutput();
        Assert.True(ApiSetManager.RemoveApiSetFile(FilePath, log));
        Assert.Single(log.Lines);
    }

    [Fact]
    public void Remove_ReturnsFalseWhenDeleteFails()
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, "x");
            using var locked = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.False(ApiSetManager.RemoveApiSetFile(FilePath));
            return;
        }

        // Linux: usunięcie pliku wymaga prawa zapisu do katalogu; odbieramy je.
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, "x");
        var dir = Path.GetDirectoryName(FilePath)!;
        var original = File.GetUnixFileMode(dir);
        try
        {
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            if (Environment.UserName == "root") return; // root ignoruje uprawnienia
            Assert.False(ApiSetManager.RemoveApiSetFile(FilePath));
            Assert.True(File.Exists(FilePath));
        }
        finally
        {
            File.SetUnixFileMode(dir, original);
        }
    }
}
