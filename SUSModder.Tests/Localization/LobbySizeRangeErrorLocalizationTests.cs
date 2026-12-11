using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// SUS-46: komunikat walidacji liczby graczy w LobbySetDialog pochodzi z zasobów PL/EN.
/// </summary>
public class LobbySizeRangeErrorLocalizationTests
{
    private const string Key = "Tools.SetLobbySizeRangeError";

    [Fact]
    public void RangeErrorMessageExistsInBothLocalesWithMatchingPlaceholders()
    {
        var pl = Read("pl", k => k == Key, "lobby size range");
        var en = Read("en", k => k == Key, "lobby size range");

        Assert.True(pl.TryGetValue(Key, out var polishText), $"Missing Polish: {Key}");
        Assert.True(en.TryGetValue(Key, out var englishText), $"Missing English: {Key}");
        Assert.Equal("Liczba graczy musi być w zakresie 4–255.", polishText);
        Assert.Equal("The player count must be between 4 and 255.", englishText);
        Assert.Equal(Placeholders(polishText), Placeholders(englishText));
        Assert.Empty(Placeholders(polishText));
    }

    [Fact]
    public void GuardUsesLocalizedKeyWithoutChangingLogic()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "Views", "LobbySetDialog.axaml.cs"));
        var start = source.IndexOf("private void OkButton_Click(", StringComparison.Ordinal);
        Assert.True(start >= 0, "OkButton_Click not found");
        var method = source[start..];
        method = method[..method.IndexOf("private void CancelButton_Click(", StringComparison.Ordinal)];

        Assert.Contains("PlayerCount < 4 || PlayerCount > 255", method, StringComparison.Ordinal);
        Assert.Contains("ErrorMessage.Text = App.GetService<ILocalizationService>().Get(\"Tools.SetLobbySizeRangeError\");", method.Replace("\r\n", "\n"), StringComparison.Ordinal);
        Assert.Contains("ErrorMessage.IsVisible = true;\n                return;", method.Replace("\r\n", "\n"), StringComparison.Ordinal);
        Assert.DoesNotContain("Liczba graczy musi być w zakresie", method, StringComparison.Ordinal);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
