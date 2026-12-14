using System.Text.RegularExpressions;
using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// SUS-46: komunikaty błędów startu gry (Steam/Epic) pochodzą z zasobów PL/EN.
/// </summary>
public class GameLaunchErrorMessageLocalizationTests
{
    private static readonly (string Key, string Polish)[] Messages =
    [
        ("GameLaunch.LaunchError", "Błąd podczas uruchamiania gry. Szczegóły zapisano w logu."),
        ("GameLaunch.EpicLaunchError", "Błąd uruchamiania gry Epic. Szczegóły zapisano w logu.\n\nLog:\n{0}"),
        ("GameLaunch.EpicErrorTitle", "Błąd Epic Games"),
        ("Dialogs.Error.Title", "Błąd")
    ];

    [Fact]
    public void LaunchErrorMessagesExistInBothLocalesWithMatchingPlaceholders()
    {
        var pl = Read("pl", IsKey, "launch error");
        var en = Read("en", IsKey, "launch error");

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
    public void LaunchErrorUsesLocalizedMessageAndNoHardcodedCopy()
    {
        // W catch ContinueLaunchAsync (błąd startu gry Steam/Epic).
        var call = FindErrorCall(ExtractMethod("private async Task ContinueLaunchAsync", "private Task<bool> ConfirmLaunchWithOldModLayoutAsync"), 0);

        Assert.Contains("_localizationService.Get(\"GameLaunch.LaunchError\")", call, StringComparison.Ordinal);
        Assert.Contains("_localizationService.Get(\"Dialogs.Error.Title\")", call, StringComparison.Ordinal);
    }

    [Fact]
    public void EpicFallbackUsesLocalizedMessageWithDetailAndLog()
    {
        // W catch ShowEpicErrorDialogAsync (fallback po nieudanym dialogu Epic).
        var body = ExtractMethod("private async Task ShowEpicErrorDialogAsync", "private async Task CreateApiSetFileIfNeeded");
        var call = FindErrorCall(body, 0);

        Assert.Contains("string.Format(_localizationService.Get(\"GameLaunch.EpicLaunchError\"), logContent)", call, StringComparison.Ordinal);
        Assert.Contains("_localizationService.Get(\"GameLaunch.EpicErrorTitle\")", call, StringComparison.Ordinal);
    }

    [Fact]
    public void LaunchErrorSourceHasNoHardcodedPolishCopy()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.GameLaunch.cs"));

        Assert.DoesNotContain("Błąd podczas uruchamiania gry:", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Błąd uruchamiania gry Epic:", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Błąd Epic Games", source, StringComparison.Ordinal);
        Assert.DoesNotContain("Błąd uruchamiania", source, StringComparison.Ordinal);
    }

    private static string FindErrorCall(string body, int occurrence)
    {
        var calls = Regex.Matches(body, @"ShowErrorDialogAsync\(");
        Assert.True(calls.Count > occurrence, $"ShowErrorDialogAsync call #{occurrence} not found");
        var start = calls[occurrence].Index;
        var next = occurrence + 1 < calls.Count ? calls[occurrence + 1].Index : body.Length;
        return body[start..next];
    }

    private static string ExtractMethod(string startMarker, string endMarker)
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.GameLaunch.cs"));
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        var end = source.IndexOf(endMarker, start, StringComparison.Ordinal);
        Assert.True(start >= 0, $"{startMarker} not found");
        Assert.True(end > start, $"{startMarker} end not found");
        return source[start..end];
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
