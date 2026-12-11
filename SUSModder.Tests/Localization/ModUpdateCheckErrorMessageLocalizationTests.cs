using System.Text.RegularExpressions;
using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// SUS-46: komunikaty błędów sprawdzania aktualizacji modów pochodzą z zasobów PL/EN.
/// </summary>
public class ModUpdateCheckErrorMessageLocalizationTests
{
    private static readonly (string Key, string Polish)[] Messages =
    [
        ("Updates.CheckFailed", "Błąd podczas sprawdzania aktualizacji: {0}"),
        ("Dialogs.Error.Title", "Błąd")
    ];

    [Fact]
    public void CheckFailedMessagesExistInBothLocalesWithMatchingPlaceholders()
    {
        var pl = Read("pl", IsKey, "mod update check error");
        var en = Read("en", IsKey, "mod update check error");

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
    public void BothCheckFailuresUseLocalizedMessageAndTitle()
    {
        // Dwie gałęzie CheckForModUpdatesAsync: result.ErrorMessage i catch (ex.Message).
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.Updates.cs"));
        var calls = Regex.Matches(source, @"ShowErrorDialogAsync\(\s*_localizationService\.GetFormatted\(\s*""Updates\.CheckFailed""");

        Assert.Equal(2, calls.Count);
        Assert.Contains("GetFormatted(\"Updates.CheckFailed\", result.ErrorMessage ?? string.Empty)", source, StringComparison.Ordinal);
        Assert.Contains("GetFormatted(\"Updates.CheckFailed\", ex.Message)", source, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(source, @"_localizationService\.Get\(""Dialogs\.Error\.Title""\)").Count);
    }

    [Fact]
    public void UpdateCheckSourceHasNoHardcodedPolishCopy()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.Updates.cs"));

        Assert.DoesNotContain("Błąd podczas sprawdzania aktualizacji:", source, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Błąd\"", source, StringComparison.Ordinal);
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
