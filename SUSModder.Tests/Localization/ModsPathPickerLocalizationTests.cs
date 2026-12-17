using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// Tytuł systemowego wyboru folderu modów i tytuł błędu tego wyboru: oba istnieją w PL i EN,
/// bez placeholderów i bez żargonu. Sprawdzamy też, że BrowseFolder używa kluczy zamiast
/// zahardkodowanego polskiego tekstu (test statyczny, bez uruchamiania okna wyboru folderu).
/// </summary>
public class ModsPathPickerLocalizationTests
{
    [Theory]
    [InlineData("Settings.Paths.ModsInstallPath.PickerTitle")]
    [InlineData("Settings.Paths.ModsInstallPath.PickerErrorTitle")]
    public void PickerTextsAreLocalizedWithoutPlaceholdersOrJargon(string key)
    {
        var pl = Read("pl", IsPickerKey, "mods-path-picker");
        var en = Read("en", IsPickerKey, "mods-path-picker");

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
    public void BrowseFolderUsesLocalizedPickerKeys()
    {
        var source = File.ReadAllText(FindSource());
        var browseStart = source.IndexOf("private async Task BrowseFolder()", StringComparison.Ordinal);
        Assert.True(browseStart >= 0, "BrowseFolder not found");
        var browseEnd = source.IndexOf("private async Task SaveSettings()", browseStart, StringComparison.Ordinal);
        Assert.True(browseEnd > browseStart, "SaveSettings not found after BrowseFolder");
        var browse = source[browseStart..browseEnd];

        Assert.Contains("Settings.Paths.ModsInstallPath.PickerTitle", browse, StringComparison.Ordinal);
        Assert.Contains("Settings.Paths.ModsInstallPath.PickerErrorTitle", browse, StringComparison.Ordinal);
        Assert.DoesNotContain("Title = \"Wybierz katalog instalacji modów\"", browse, StringComparison.Ordinal);
        Assert.DoesNotContain("ShowErrorAsync(\"Błąd podczas wybierania folderu\"", browse, StringComparison.Ordinal);
    }

    private static bool IsPickerKey(string key) =>
        key is "Settings.Paths.ModsInstallPath.PickerTitle"
            or "Settings.Paths.ModsInstallPath.PickerErrorTitle";

    private static string FindSource()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SUSModder.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "SUSModder", "ViewModels", "AppSettingsViewModel.cs");
    }
}
