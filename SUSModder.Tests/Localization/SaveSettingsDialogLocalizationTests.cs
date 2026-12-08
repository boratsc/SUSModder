using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// Komunikaty po zapisaniu ustawień (restart po zmianie platformy gry i zwykły sukces):
/// oba teksty istnieją w PL i EN, bez placeholderów i bez żargonu. Sprawdzamy też samą
/// kolejność wywołań w źródle: najpierw okno, potem restart — bez uruchamiania restartu.
/// </summary>
public class SaveSettingsDialogLocalizationTests
{
    [Theory]
    [InlineData("AppSettings.ModeRestartTitle")]
    [InlineData("AppSettings.ModeRestartMessage")]
    [InlineData("AppSettings.SaveSuccessTitle")]
    [InlineData("AppSettings.SaveSuccessMessage")]
    public void SaveDialogsAreLocalizedWithoutPlaceholdersOrJargon(string key)
    {
        var pl = Read("pl", IsSaveDialogKey, "save-settings-dialog");
        var en = Read("en", IsSaveDialogKey, "save-settings-dialog");

        Assert.True(pl.TryGetValue(key, out var polish), $"Missing Polish: {key}");
        Assert.True(en.TryGetValue(key, out var english), $"Missing English: {key}");
        Assert.False(string.IsNullOrWhiteSpace(polish));
        Assert.False(string.IsNullOrWhiteSpace(english));
        Assert.Empty(Placeholders(polish!));
        Assert.Empty(Placeholders(english!));
        foreach (var text in new[] { polish!, english! })
            foreach (var word in new[] { "manifest", "ACF", "branch", "probe", "rejestr", "sygnatura", "dryf" })
                Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RestartDialogAppearsBeforeRestartAndSuccessDialogOnTheOtherBranch()
    {
        var source = File.ReadAllText(FindSource());

        var restartDialog = source.IndexOf("\"AppSettings.ModeRestartTitle\"", StringComparison.Ordinal);
        var successDialog = source.IndexOf("\"AppSettings.SaveSuccessTitle\"", StringComparison.Ordinal);

        Assert.True(restartDialog >= 0, "Restart dialog key is not used");
        Assert.True(successDialog >= 0, "Success dialog key is not used");
        Assert.True(restartDialog < successDialog, "Restart dialog must be followed by the success dialog on the other branch");

        // W bloku SaveAsync samo okno restartu musi wystąpić przed wywołaniem restartu (drugie wywołanie w pliku jest poza tym blokiem).
        var between = source[restartDialog..successDialog];
        Assert.Contains("Services.Desktop.RestartApp();", between, StringComparison.Ordinal);
        Assert.True(between.IndexOf("Services.Desktop.RestartApp();", StringComparison.Ordinal) > between.IndexOf("ModeRestartMessage", StringComparison.Ordinal), "Restart dialog must be shown before RestartApp");
    }

    private static bool IsSaveDialogKey(string key) =>
        key is "AppSettings.ModeRestartTitle" or "AppSettings.ModeRestartMessage"
            or "AppSettings.SaveSuccessTitle" or "AppSettings.SaveSuccessMessage";

    private static string FindSource()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SUSModder.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "SUSModder", "ViewModels", "AppSettingsViewModel.cs");
    }
}
