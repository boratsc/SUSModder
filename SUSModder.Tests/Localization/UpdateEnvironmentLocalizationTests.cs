using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// SUS-46: brak wykrytego środowiska aktualizatora nie oznacza uszkodzonej instalacji —
/// komunikat jest neutralny i pochodzi z zasobów PL/EN.
/// </summary>
public class UpdateEnvironmentLocalizationTests
{
    private const string Key = "Updates.UpdateCheckUnavailable";
    private const string Polish = "Nie udało się sprawdzić aktualizacji w tej wersji aplikacji. Najnowszą wersję znajdziesz na oficjalnej stronie.";
    private const string English = "We couldn't check for updates in this version of the app. You can find the latest version on the official website.";
    private const string OldPolish = "Aplikacja nie została zainstalowana poprawnie";

    [Fact]
    public void UpdateCheckUnavailableExistsInBothLocalesWithMatchingPlaceholders()
    {
        var pl = Read("pl", key => key == Key, "update-environment");
        var en = Read("en", key => key == Key, "update-environment");

        Assert.True(pl.TryGetValue(Key, out var polish), $"Missing Polish: {Key}");
        Assert.True(en.TryGetValue(Key, out var english), $"Missing English: {Key}");
        Assert.Equal(Polish, polish);
        Assert.Equal(English, english);
        Assert.Empty(Placeholders(polish!));
        Assert.Equal(Placeholders(polish!), Placeholders(english!));
    }

    [Theory]
    [InlineData(Polish)]
    [InlineData(English)]
    public void UpdateCheckUnavailableIsNeutralAndFreeOfJargon(string text)
    {
        foreach (var banned in new[]
        {
            "zainstalowana poprawnie", "nie została zainstalowana", "uszkodzona", "uszkodzone",
            "installed correctly", "not installed properly", "damaged", "corrupt", "broken",
            "manifest", "acf", "branch", "probe", "rejestr", "sygnatura", "dryf"
        })
            Assert.DoesNotContain(banned, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void UpdateEnvironmentBranchUsesLocalizedTextWithoutChangingTheCheck()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.Initialization.cs"));
        var start = source.IndexOf("private async Task TryHandleVelopackAppUpdatesAsync", StringComparison.Ordinal);
        var end = source.IndexOf("diagnosticsOutput.Write($\"[AppUpdate] Checking for Velopack updates...\")", start, StringComparison.Ordinal);
        Assert.True(start >= 0, "TryHandleVelopackAppUpdatesAsync not found");
        Assert.True(end > start, "update check not found");
        var branch = source[start..end];

        Assert.Contains("bool velopackEnvironmentDetected = await _velopackUpdateService.IsInstalledAsync();", branch);
        Assert.Contains("if (!velopackEnvironmentDetected)", branch);
        Assert.Contains("await ShowErrorDialogAsync(_localizationService.Get(\"Updates.UpdateCheckUnavailable\"), GetUpdateDialogTitle());", branch);
        Assert.Contains("diagnosticsOutput.Write(\"[AppUpdate] Velopack not detected. Please ensure application is installed via Velopack installer.\");", branch);
        Assert.Contains("return _localizationService?.Get(\"Updates.UpdateAvailable\") ?? \"Application update\";", source);
        Assert.DoesNotContain(OldPolish, source, StringComparison.Ordinal);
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
