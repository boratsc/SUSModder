using System.Text.RegularExpressions;
using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// SUS-46: komunikaty walidacji przed startem gry pochodzą z zasobów PL/EN.
/// </summary>
public class GameLaunchValidationLocalizationTests
{
    private static readonly (string Key, string Polish)[] Messages =
    [
        ("GameLaunch.NoModSelected", "Nie wybrano wersji gry do uruchomienia."),
        ("GameLaunch.NoVersionSelected", "Brak wybranej wersji do uruchomienia."),
        ("GameLaunch.ModNotInstalled", "Wybrany mod nie jest zainstalowany."),
        ("Dialogs.Error.Title", "Błąd")
    ];

    // Kolejność warunków w LaunchModItemAsync pozostaje bez zmian.
    private static readonly string[] CallOrder =
    [
        "GameLaunch.NoModSelected",
        "GameLaunch.NoVersionSelected",
        "GameLaunch.NoVersionSelected",
        "GameLaunch.ModNotInstalled"
    ];

    [Fact]
    public void LaunchValidationMessagesExistInBothLocalesWithMatchingPlaceholders()
    {
        var pl = Read("pl", IsKey, "launch validation");
        var en = Read("en", IsKey, "launch validation");

        foreach (var (key, polish) in Messages)
        {
            Assert.True(pl.TryGetValue(key, out var polishText), $"Missing Polish: {key}");
            Assert.True(en.TryGetValue(key, out var englishText), $"Missing English: {key}");
            Assert.Equal(polish, polishText);
            Assert.False(string.IsNullOrWhiteSpace(englishText));
            Assert.Equal(Placeholders(polishText), Placeholders(englishText));
        }
    }

    [Fact]
    public void LaunchValidationUsesLocalizedMessagesAndNoHardcodedCopy()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.GameLaunch.cs"));
        var start = source.IndexOf("internal async Task LaunchModItemAsync", StringComparison.Ordinal);
        var end = source.IndexOf("private async Task ContinueLaunchAsync", start, StringComparison.Ordinal);
        Assert.True(start >= 0, "LaunchModItemAsync not found");
        Assert.True(end > start, "LaunchModItemAsync end not found");
        var body = source[start..end];

        var calls = Regex.Matches(body, @"ShowErrorDialogAsync\(");
        Assert.Equal(CallOrder.Length, calls.Count);

        for (var i = 0; i < calls.Count; i++)
        {
            var next = i + 1 < calls.Count ? calls[i + 1].Index : body.Length;
            var call = body[calls[i].Index..next];
            Assert.Contains($"_localizationService.Get(\"{CallOrder[i]}\")", call, StringComparison.Ordinal);
            Assert.Contains("_localizationService.Get(\"Dialogs.Error.Title\")", call, StringComparison.Ordinal);
        }

        foreach (var (_, polish) in Messages)
            Assert.DoesNotContain(polish, body, StringComparison.Ordinal);
    }

    private static bool IsKey(string key) => Messages.Any(m => m.Key == key);

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
