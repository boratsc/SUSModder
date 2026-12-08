using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// Komunikaty sukcesu/informacyjne rejestracji i skrótów: oba języki, zgodny
/// placeholder {0}, bez żargonu. Test statyczny, bez pokazywania dialogów.
/// </summary>
public class MainWindowDialogsLocalizationTests
{
    [Theory]
    [InlineData("MainWindow.Registration.SuccessMessage")]
    [InlineData("MainWindow.Shortcuts.WindowsOnlyMessage")]
    [InlineData("MainWindow.Shortcuts.CreatedMessage")]
    public void DialogTextsAreLocalizedWithoutJargon(string key)
    {
        var pl = Read("pl", IsDialogKey, "main-window-dialogs");
        var en = Read("en", IsDialogKey, "main-window-dialogs");

        Assert.True(pl.TryGetValue(key, out var polish), $"Missing Polish: {key}");
        Assert.True(en.TryGetValue(key, out var english), $"Missing English: {key}");
        Assert.False(string.IsNullOrWhiteSpace(polish));
        Assert.False(string.IsNullOrWhiteSpace(english));
        Assert.Equal(Placeholders(polish!), Placeholders(english!));
        foreach (var text in new[] { polish!, english! })
            foreach (var word in new[] { "manifest", "ACF", "branch", "probe", "sygnatura", "dryf" })
                Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void CreatedMessageTakesFileNamePlaceholder()
    {
        var en = Read("en", IsDialogKey, "main-window-dialogs");

        Assert.Equal(new[] { "0" }, Placeholders(en["MainWindow.Shortcuts.CreatedMessage"]));
    }

    [Fact]
    public void CallSitesUseLocalizedKeys()
    {
        var init = ReadSource("MainWindowViewModel.Initialization.cs");
        var external = ReadSource("MainWindowViewModel.ExternalActions.cs");

        Assert.Contains("MainWindow.Registration.SuccessMessage", init, StringComparison.Ordinal);
        Assert.Contains("MainWindow.Shortcuts.WindowsOnlyMessage", external, StringComparison.Ordinal);
        Assert.Contains("MainWindow.Shortcuts.CreatedMessage", external, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "ShowMessageAsync(\"Sukces\", \"Aplikacja została zarejestrowana", init, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "ShowMessageAsync(\"Informacja\", \"Tworzenie skrótów", external, StringComparison.Ordinal);
        Assert.DoesNotContain("Skrót został utworzony na pulpicie", external, StringComparison.Ordinal);
    }

    private static bool IsDialogKey(string key) =>
        key is "MainWindow.Registration.SuccessMessage"
            or "MainWindow.Shortcuts.WindowsOnlyMessage"
            or "MainWindow.Shortcuts.CreatedMessage";

    private static string ReadSource(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SUSModder.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName, "SUSModder", "ViewModels", fileName));
    }
}
