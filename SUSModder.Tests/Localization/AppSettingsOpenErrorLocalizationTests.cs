using SUSModder.Services.Localization;
using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// SUS-46: komunikat błędu otwarcia panelu ustawień pochodzi z zasobów PL/EN.
/// </summary>
public class AppSettingsOpenErrorLocalizationTests
{
    private static readonly (string Key, string Polish)[] Messages =
    [
        ("Settings.Main.OpenFailed", "Nie udało się otworzyć ustawień. Szczegóły zapisano w logu."),
        ("Dialogs.Error.Title", "Błąd")
    ];

    [Fact]
    public void OpenFailedMessagesExistInBothLocalesWithMatchingPlaceholders()
    {
        var pl = Read("pl", IsKey, "app settings open error");
        var en = Read("en", IsKey, "app settings open error");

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
    public void ShowAppSettingsUsesLocalizedMessageAndTitle()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.AppSettings.cs"));

        Assert.Matches(
            @"ShowErrorDialogAsync\(\s*_localizationService\.Get\(""Settings\.Main\.OpenFailed""\),\s*_localizationService\.Get\(""Dialogs\.Error\.Title""\)\)",
            source);
        Assert.DoesNotContain("Nie udało się otworzyć ustawień:", source, StringComparison.Ordinal);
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
