using SUSModder.Services.Localization;
using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// SUS-46: ogólny błąd komendy pokazuje komunikat z zasobów PL/EN (tytuł z Dialogs.Error.Title).
/// </summary>
public class CommandErrorLocalizationTests
{
    private static readonly (string Key, string Polish)[] Messages =
    [
        ("Dialogs.Error.CommandMessage", "Wystąpił błąd: {0}"),
        ("Dialogs.Error.Title", "Błąd")
    ];

    [Fact]
    public void CommandErrorMessagesExistInBothLocalesWithMatchingPlaceholders()
    {
        var pl = Read("pl", IsKey, "command error");
        var en = Read("en", IsKey, "command error");

        foreach (var (key, polish) in Messages)
        {
            Assert.True(pl.TryGetValue(key, out var polishText), $"Missing Polish: {key}");
            Assert.True(en.TryGetValue(key, out var englishText), $"Missing English: {key}");
            Assert.Equal(polish, polishText);
            Assert.False(string.IsNullOrWhiteSpace(englishText));
            Assert.Equal(Placeholders(polishText), Placeholders(englishText));
        }

        Assert.Equal(new[] { "0" }, Placeholders(pl["Dialogs.Error.CommandMessage"]));
    }

    [Fact]
    public void HandleCommandErrorUsesLocalizedMessageAndTitle()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.cs"));
        var start = source.IndexOf("private void HandleCommandError(", StringComparison.Ordinal);
        Assert.True(start >= 0, "HandleCommandError not found");
        var method = source[start..];
        method = method[..method.IndexOf("\n        #endregion", StringComparison.Ordinal)];

        Assert.Matches(
            @"ShowErrorDialogAsync\(\s*_localizationService\.GetFormatted\(""Dialogs\.Error\.CommandMessage"", ex\.Message\),\s*_localizationService\.Get\(""Dialogs\.Error\.Title""\)\)",
            method);
        Assert.Contains("Dispatcher.UIThread.InvokeAsync", method, StringComparison.Ordinal);
        Assert.Contains("catch (Exception innerEx)", method, StringComparison.Ordinal);
        Assert.DoesNotContain("Wystąpił błąd:", method, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Błąd\"", method, StringComparison.Ordinal);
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
