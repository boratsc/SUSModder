using System.Text.RegularExpressions;
using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// SUS-46: „Otwórz folder” nie pokazuje już zaszytych po polsku komunikatów.
/// Oba błędy istnieją w PL i EN, mają prostą treść (ponów / sprawdź instalację),
/// nie mają nadmiarowych placeholderów i nie używają żargonu. Kod źródłowy czyta klucze.
/// </summary>
public class OpenFolderActionLocalizationTests
{
    private static readonly string[] Keys = ["UI.Actions.OpenFolderFailed", "UI.Actions.OpenFolderMissing"];

    [Fact]
    public void OpenFolderErrorsExistInBothLocalesWithMatchingPlaceholders()
    {
        var pl = Read("pl", IsKey, "open-folder");
        var en = Read("en", IsKey, "open-folder");

        foreach (var key in Keys)
        {
            Assert.True(pl.TryGetValue(key, out var polish), $"Missing Polish: {key}");
            Assert.True(en.TryGetValue(key, out var english), $"Missing English: {key}");
            Assert.False(string.IsNullOrWhiteSpace(polish));
            Assert.False(string.IsNullOrWhiteSpace(english));
            Assert.Empty(Placeholders(polish));
            Assert.Equal(Placeholders(polish), Placeholders(english));
        }

        // Prosty komunikat: mówi, co zrobić dalej.
        Assert.Contains("ponownie", pl["UI.Actions.OpenFolderFailed"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("try again", en["UI.Actions.OpenFolderFailed"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("zainstalowan", pl["UI.Actions.OpenFolderMissing"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("installed", en["UI.Actions.OpenFolderMissing"], StringComparison.OrdinalIgnoreCase);

        foreach (var text in new[] { pl["UI.Actions.OpenFolderFailed"], pl["UI.Actions.OpenFolderMissing"], en["UI.Actions.OpenFolderFailed"], en["UI.Actions.OpenFolderMissing"] })
            foreach (var word in new[] { "manifest", "ACF", "branch", "probe", @"\bCOM\b", "rejestr", "sygnatura", "dryf" })
                Assert.DoesNotMatch(new Regex(word, RegexOptions.IgnoreCase), text);
    }

    [Fact]
    public void OpenFolderErrorsUseLocalizationAndNoHardcodedCopy()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.ExternalActions.cs"));
        // Badamy tylko ciało OpenFolder — reszta pliku ma własne, poza zakresem SUS-46, teksty.
        var start = source.IndexOf("private void OpenFolder()", StringComparison.Ordinal);
        Assert.True(start >= 0, "OpenFolder not found");
        var openFolder = source[start..source.IndexOf("private void OpenVirusTotalReport()", start, StringComparison.Ordinal)];

        foreach (var key in Keys)
            Assert.Contains($"\"{key}\"", openFolder, StringComparison.Ordinal);

        Assert.Contains("_localizationService.Get(\"Dialogs.Error.Title\")", openFolder, StringComparison.Ordinal);
        Assert.DoesNotContain("Nie udało się otworzyć folderu.", openFolder, StringComparison.Ordinal);
        Assert.DoesNotContain("Folder instalacji nie istnieje", openFolder, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Błąd\"", openFolder, StringComparison.Ordinal);
    }

    private static bool IsKey(string key) => Array.IndexOf(Keys, key) >= 0;

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
