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
    [InlineData("MainWindow.Registration.ConfirmTitle")]
    [InlineData("MainWindow.Registration.ConfirmMessage")]
    [InlineData("MainWindow.Registration.ConfirmYes")]
    [InlineData("MainWindow.Registration.ConfirmNo")]
    [InlineData("MainWindow.Registration.FailedMessage")]
    [InlineData("MainWindow.Shortcuts.WindowsOnlyMessage")]
    [InlineData("MainWindow.Shortcuts.CreatedMessage")]
    [InlineData("MainWindow.Shortcuts.CreateFailed")]
    [InlineData("MainWindow.Shortcuts.Description")]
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
    public void ShortcutDescriptionUsesLocalizedKeyInsteadOfHardcodedPolish()
    {
        var en = Read("en", IsDialogKey, "main-window-dialogs");
        Assert.Equal("Shortcut to {0}", en["MainWindow.Shortcuts.Description"]);

        var external = ReadSource("MainWindowViewModel.ExternalActions.cs");
        Assert.Contains(
            "shortcut.Description = _localizationService.GetFormatted(\"MainWindow.Shortcuts.Description\", Path.GetFileNameWithoutExtension(targetPath));",
            external,
            StringComparison.Ordinal);
        Assert.DoesNotContain("$\"Skrót do {", external, StringComparison.Ordinal);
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
        Assert.DoesNotContain("Rejestracja w systemie Windows", init, StringComparison.Ordinal);
        Assert.DoesNotContain("Czy chcesz zarejestrować aplikację", init, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Zarejestruj\"", init, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Pomiń\"", init, StringComparison.Ordinal);
        Assert.DoesNotContain("ShowErrorDialogAsync(\"Nie udało się zarejestrować aplikacji.", init, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Błąd rejestracji\"", init, StringComparison.Ordinal);
        Assert.Contains("MainWindow.Registration.FailedMessage", init, StringComparison.Ordinal);
        Assert.Contains("Dialogs.Error.Title", init, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "ShowMessageAsync(\"Informacja\", \"Tworzenie skrótów", external, StringComparison.Ordinal);
        Assert.DoesNotContain("Skrót został utworzony na pulpicie", external, StringComparison.Ordinal);
    }

    [Fact]
    public void ShortcutCreateFailureUsesOneCleanMessageForEveryBranch()
    {
        var pl = Read("pl", IsDialogKey, "main-window-dialogs");
        var en = Read("en", IsDialogKey, "main-window-dialogs");
        Assert.Empty(Placeholders(pl["MainWindow.Shortcuts.CreateFailed"]));
        Assert.Empty(Placeholders(en["MainWindow.Shortcuts.CreateFailed"]));

        var external = ReadSource("MainWindowViewModel.ExternalActions.cs");
        var methodStart = external.IndexOf("CreateWindowsShortcut(string targetPath", StringComparison.Ordinal);
        Assert.True(methodStart >= 0);
        var createWindowsShortcut = external[methodStart..];
        var methodEnd = createWindowsShortcut.IndexOf("\n        #endregion", StringComparison.Ordinal);
        Assert.True(methodEnd > 0);
        createWindowsShortcut = createWindowsShortcut[..methodEnd];

        // Trzy gałęzie błędów (brak WScript.Shell, brak instancji, wyjątek) przez jeden lokalizowany komunikat
        // (czwarte wystąpienie to deklaracja metody).
        Assert.Equal(4, CountOccurrences(createWindowsShortcut, "ShowShortcutCreateFailedAsync()"));
        Assert.Equal(1, CountOccurrences(createWindowsShortcut, "MainWindow.Shortcuts.CreateFailed"));
        Assert.Contains("Dialogs.Error.Title", createWindowsShortcut, StringComparison.Ordinal);
        Assert.DoesNotContain("Błąd", createWindowsShortcut, StringComparison.Ordinal);
        foreach (var line in createWindowsShortcut.Split('\n').Where(l => l.Contains("ShowErrorDialogAsync", StringComparison.Ordinal)))
            Assert.DoesNotContain("ex.Message", line, StringComparison.Ordinal);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }

    private static bool IsDialogKey(string key) =>
        key is "MainWindow.Registration.SuccessMessage"
            or "MainWindow.Registration.ConfirmTitle"
            or "MainWindow.Registration.ConfirmMessage"
            or "MainWindow.Registration.ConfirmYes"
            or "MainWindow.Registration.ConfirmNo"
            or "MainWindow.Registration.FailedMessage"
            or "MainWindow.Shortcuts.WindowsOnlyMessage"
            or "MainWindow.Shortcuts.CreatedMessage"
            or "MainWindow.Shortcuts.CreateFailed"
            or "MainWindow.Shortcuts.Description";

    private static string ReadSource(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SUSModder.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName, "SUSModder", "ViewModels", fileName));
    }
}
