using System.IO;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.Utilities;

/// <summary>
/// Testy charakterystyki LobbyUtils na atrapach (SUS-47): blokują zachowanie
/// po wymianie Newtonsoft na System.Text.Json — w tym zachowanie
/// nieznanych pól, formaty błędne i komunikaty. Zero dotykania profilu.
/// </summary>
public sealed class LobbyUtilsCharacterizationTests
{
    private const string TouRelativePath =
        @"AppData\LocalLow\Innersloth\Among Us\settings.amogus_TOU";

    private static string WriteTouFile(string baseDir, string json)
    {
        var full = Path.Combine(baseDir, TouRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, json);
        return full;
    }

    [Theory]
    [InlineData(3)]
    [InlineData(256)]
    public void OutOfRange_ReturnsFalse(int players)
    {
        using var root = new TempDirectory("lobby-range");

        Assert.False(LobbyUtils.SetLobbyPlayers(players, root.Path, out var error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void MissingFiles_ReturnsFalseWithHint()
    {
        using var root = new TempDirectory("lobby-missing");

        Assert.False(LobbyUtils.SetLobbyPlayers(8, root.Path, out var error));
        Assert.Contains("Brak pliku konfiguracyjnego ToU", error, StringComparison.Ordinal);
    }

    [Fact]
    public void RoundTrip_PatchesOptionsAndPreservesUnknownFields()
    {
        using var root = new TempDirectory("lobby-roundtrip");
        var full = WriteTouFile(root.Path,
            """{"multiplayer":{"normalHostOptions":"AAAAAAAAAAAAAAAA"},"keepMe":42}""");

        Assert.True(LobbyUtils.SetLobbyPlayers(7, root.Path, out var error));
        Assert.Empty(error);

        var updated = File.ReadAllText(full);
        Assert.Contains(LobbyUtils.GenerateCustomCode(7), updated, StringComparison.Ordinal);
        Assert.Contains("keepMe", updated, StringComparison.Ordinal);
        Assert.DoesNotContain("AAAAAAAAAAAAAAAA", updated, StringComparison.Ordinal);
    }

    [Fact]
    public void ShortOptions_ReturnsFalseWithFormatError()
    {
        using var root = new TempDirectory("lobby-short");
        WriteTouFile(root.Path, """{"multiplayer":{"normalHostOptions":"ABC"}}""");

        Assert.False(LobbyUtils.SetLobbyPlayers(7, root.Path, out var error));
        Assert.Contains("nieprawidłowy format", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MalformedJson_ReturnsFalse()
    {
        using var root = new TempDirectory("lobby-malformed");
        WriteTouFile(root.Path, "{nie json");

        Assert.False(LobbyUtils.SetLobbyPlayers(7, root.Path, out var error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void MissingMultiplayerSection_ReturnsFalse()
    {
        using var root = new TempDirectory("lobby-no-multiplayer");
        WriteTouFile(root.Path, """{"keepMe":42}""");

        Assert.False(LobbyUtils.SetLobbyPlayers(7, root.Path, out var error));
        Assert.Contains("nieprawidłowy format", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NonStringOptions_ReturnsFalse()
    {
        using var root = new TempDirectory("lobby-numeric-options");
        WriteTouFile(root.Path, """{"multiplayer":{"normalHostOptions":12345}}""");

        Assert.False(LobbyUtils.SetLobbyPlayers(7, root.Path, out var error));
        Assert.Contains("nieprawidłowy format", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void GenerateCustomCode_EmbedsPlayerCount()
    {
        var bytes = Convert.FromBase64String(LobbyUtils.GenerateCustomCode(12));

        Assert.Equal(new byte[] { 0x00, 12, 0x01 }, bytes);
    }
}
