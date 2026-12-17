using SUSModder.Services.Localization;
using SUSModder.Views;
using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// SUS-46: komunikaty wyników ChangePresetNamesDialog są w PL i EN, z poprawnymi liczebnikami.
/// Testy nie dotykają plików gry — sprawdzają tylko budowanie tekstów i klucze słowników.
/// </summary>
public class ChangePresetNamesLocalizationTests
{
    private static bool IsKey(string key) => key.StartsWith("ChangePresetNames.", StringComparison.Ordinal);

    [Fact]
    public void AllNewKeysExistInBothLocalesWithMatchingPlaceholders()
    {
        var pl = Read("pl", IsKey, "change-preset-names");
        var en = Read("en", IsKey, "change-preset-names");

        foreach (var key in new[]
                 {
                     "SuccessTitle", "FailureTitle", "PartialTitle", "ErrorTitle",
                     "SuccessMessage", "FailureMessage", "PartialMessage",
                     "ErrorFileExists", "ErrorInvalidChars", "ErrorRenameFailed", "SaveFailed"
                 }.Select(k => "ChangePresetNames." + k))
        {
            Assert.True(pl.TryGetValue(key, out var polish), $"Missing Polish: {key}");
            Assert.True(en.TryGetValue(key, out var english), $"Missing English: {key}");
            Assert.False(string.IsNullOrWhiteSpace(polish));
            Assert.False(string.IsNullOrWhiteSpace(english));
            Assert.Equal(Placeholders(polish), Placeholders(english));
        }

        foreach (var prefix in new[] { "FilesChanged", "ErrorsCount" })
            foreach (var suffix in new[] { "One", "Few", "Many" })
            {
                var key = $"ChangePresetNames.{prefix}{suffix}";
                Assert.True(pl.ContainsKey(key), $"Missing Polish: {key}");
                Assert.True(en.ContainsKey(key), $"Missing English: {key}");
                // {0} opcjonalny: forma "One" mówi liczbę słowem ("1 plik ...").
                Assert.Equal(Placeholders(pl[key] + " "), Placeholders(en[key] + " "));
                Assert.True(Placeholders(pl[key] + " ").All(p => p == "0"), $"Unexpected placeholders: {key}");
            }
    }

    [Theory]
    [InlineData(1, "zmieniono nazwę 1 pliku")]
    [InlineData(2, "zmieniono nazwy 2 plików")]
    [InlineData(5, "zmieniono nazwy 5 plików")]
    [InlineData(12, "zmieniono nazwy 12 plików")]
    [InlineData(22, "zmieniono nazwy 22 plików")]
    [InlineData(101, "zmieniono nazwy 101 plików")]
    public void PolishPluralRendering(int count, string changed)
    {
        var loc = new LocalizationService();
        Assert.Equal("pl", loc.CurrentCulture);

        var (title, message) = ChangePresetNamesDialog.BuildResultSummary(loc, count, 0, Array.Empty<string>());
        Assert.Equal("Gotowe", title);
        Assert.Equal("Gotowe: " + changed + ".", message);
    }

    [Theory]
    [InlineData(1, "1 plik nie został zmieniony")]
    [InlineData(2, "2 pliki nie zostały zmienione")]
    [InlineData(5, "5 plików nie zostało zmienionych")]
    [InlineData(12, "12 plików nie zostało zmienionych")]
    [InlineData(22, "22 pliki nie zostały zmienione")]
    [InlineData(101, "101 plików nie zostało zmienionych")]
    public void PolishErrorsPluralRenderingOnPartialResult(int errorCount, string errors)
    {
        var loc = new LocalizationService();
        var (_, message) = ChangePresetNamesDialog.BuildResultSummary(loc, 7, errorCount, new[] { "błąd" });
        Assert.StartsWith("zmieniono nazwy 7 plików.\n" + errors + ".\n", message);
    }

    [Theory]
    [InlineData(1, "renamed 1 file")]
    [InlineData(2, "renamed 2 files")]
    [InlineData(5, "renamed 5 files")]
    [InlineData(101, "renamed 101 files")]
    public void EnglishPluralRendering(int count, string changed)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture("en");
        Assert.Equal("en", loc.CurrentCulture);

        var (_, message) = ChangePresetNamesDialog.BuildResultSummary(loc, count, 0, Array.Empty<string>());
        Assert.Equal("Success: " + changed + ".", message);
    }

    [Theory]
    [InlineData(1, "1 file could not be renamed")]
    [InlineData(2, "2 files could not be renamed")]
    [InlineData(5, "5 files could not be renamed")]
    [InlineData(101, "101 files could not be renamed")]
    public void EnglishErrorsPluralRenderingOnPartialResult(int errorCount, string errors)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture("en");

        var (_, message) = ChangePresetNamesDialog.BuildResultSummary(loc, 7, errorCount, new[] { "a" });
        Assert.StartsWith("renamed 7 files.\n" + errors + ".\n", message);
    }

    [Fact]
    public void UnsupportedCultureIsIgnoredAndPolishIsKept()
    {
        var loc = new LocalizationService();
        Assert.Equal("pl", loc.CurrentCulture);

        loc.ChangeCulture("zz"); // nieobsługiwana kultura nie zmienia języka
        Assert.Equal("pl", loc.CurrentCulture);

        // Wracamy do PL po wcześniejszym EN — liczebniki znów wg polskiej reguły.
        loc.ChangeCulture("en");
        loc.ChangeCulture("pl");
        Assert.Equal("pl", loc.CurrentCulture);

        var (title, message) = ChangePresetNamesDialog.BuildResultSummary(loc, 22, 0, Array.Empty<string>());
        Assert.Equal("Gotowe", title);
        Assert.Equal("Gotowe: zmieniono nazwy 22 plików.", message);
        Assert.Equal("Częściowo gotowe", ChangePresetNamesDialog.BuildResultSummary(loc, 22, 3, new[] { "x" }).Title);
    }

    [Theory]
    [InlineData(1, "zmieniono nazwę 1 pliku")]
    [InlineData(2, "zmieniono nazwy 2 plików")]
    [InlineData(3, "zmieniono nazwy 3 plików")]
    [InlineData(4, "zmieniono nazwy 4 plików")]
    [InlineData(5, "zmieniono nazwy 5 plików")]
    [InlineData(12, "zmieniono nazwy 12 plików")]
    [InlineData(22, "zmieniono nazwy 22 plików")]
    [InlineData(24, "zmieniono nazwy 24 plików")]
    [InlineData(101, "zmieniono nazwy 101 plików")]
    public void PolishNumbersComingFromRealJsonResources(int count, string changed)
    {
        // Czyta dokładnie te wartości, które zwróci LocalizationService z osadzonych pl.json.
        var loc = new LocalizationService();
        Assert.Equal("pl", loc.CurrentCulture);
        Assert.Equal("zmieniono nazwę 1 pliku", loc.GetFormatted("ChangePresetNames.FilesChangedOne", 1));
        Assert.Equal("zmieniono nazwy 7 plików", loc.GetFormatted("ChangePresetNames.FilesChangedFew", 7));
        Assert.Equal("zmieniono nazwy 7 plików", loc.GetFormatted("ChangePresetNames.FilesChangedMany", 7));
        Assert.Equal("1 plik nie został zmieniony", loc.GetFormatted("ChangePresetNames.ErrorsCountOne", 1));
        Assert.Equal("2 pliki nie zostały zmienione", loc.GetFormatted("ChangePresetNames.ErrorsCountFew", 2));
        Assert.Equal("5 plików nie zostało zmienionych", loc.GetFormatted("ChangePresetNames.ErrorsCountMany", 5));

        var (_, message) = ChangePresetNamesDialog.BuildResultSummary(loc, count, 0, Array.Empty<string>());
        Assert.Equal("Gotowe: " + changed + ".", message);
    }

    [Theory]
    [InlineData(1, "renamed 1 file")]
    [InlineData(2, "renamed 2 files")]
    [InlineData(3, "renamed 3 files")]
    [InlineData(12, "renamed 12 files")]
    [InlineData(22, "renamed 22 files")]
    [InlineData(101, "renamed 101 files")]
    public void EnglishNumbersComingFromRealJsonResources(int count, string changed)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture("en");
        Assert.Equal("en", loc.CurrentCulture);
        // EN nie odmienia przez liczbę: 1 = "1 file", reszta = "N files".
        Assert.Equal("renamed 1 file", loc.GetFormatted("ChangePresetNames.FilesChangedOne", 1));
        Assert.Equal("1 file could not be renamed", loc.GetFormatted("ChangePresetNames.ErrorsCountOne", 1));
        Assert.Equal("2 files could not be renamed", loc.GetFormatted("ChangePresetNames.ErrorsCountMany", 2));

        var (_, message) = ChangePresetNamesDialog.BuildResultSummary(loc, count, 0, Array.Empty<string>());
        Assert.Equal("Success: " + changed + ".", message);
    }

    [Fact]
    public void UnsupportedCultureKeepsPolishNumbers()
    {
        // Fallback dotyczy wyłącznie pojedynczych kluczy w Get; CurrentCulture pozostaje "pl",
        // więc liczebnik zawsze idzie polską regułą — nigdy nie zgadujemy języka z obecności klucza.
        var loc = new LocalizationService();
        loc.ChangeCulture("de"); // brak zasobu de -> ignorowane
        Assert.Equal("pl", loc.CurrentCulture);
        Assert.False(loc.IsCultureAvailable("de"));
        var (_, message) = ChangePresetNamesDialog.BuildResultSummary(loc, 5, 0, Array.Empty<string>());
        Assert.Equal("Gotowe: zmieniono nazwy 5 plików.", message);
    }

    [Fact]
    public void NumberKeysExistInBothLocalesWithoutRelyingOnFallback()
    {
        var pl = Read("pl", IsKey, "preset-number");
        var en = Read("en", IsKey, "preset-number");
        foreach (var prefix in new[] { "FilesChanged", "ErrorsCount" })
            foreach (var suffix in new[] { "One", "Few", "Many" })
            {
                var key = $"ChangePresetNames.{prefix}{suffix}";
                Assert.True(pl.TryGetValue(key, out var polish), $"Missing Polish: {key}");
                Assert.True(en.TryGetValue(key, out var english), $"Missing English: {key}");
                // Forma "One" liczbę mówi słowem, więc placeholder jest tam opcjonalny.
                Assert.Equal(Placeholders(polish! + " "), Placeholders(english! + " "));
                Assert.All(Placeholders(polish! + " "), p => Assert.Equal("0", p));
            }
    }

    [Fact]
    public void SuccessSummaryUsesPluralAndTitleInBothLocales()
    {
        var loc = new LocalizationService();
        var (title, message) = ChangePresetNamesDialog.BuildResultSummary(loc, 2, 0, Array.Empty<string>());
        Assert.Equal("Gotowe", title);
        Assert.Equal("Gotowe: zmieniono nazwy 2 plików.", message);

        loc.ChangeCulture("en");
        (title, message) = ChangePresetNamesDialog.BuildResultSummary(loc, 2, 0, Array.Empty<string>());
        Assert.Equal("Done", title);
        Assert.Equal("Success: renamed 2 files.", message);
    }

    [Fact]
    public void FailureSummaryKeepsErrorOrderAndDetails()
    {
        var errors = new[] { "błąd A", "błąd B" };
        var loc = new LocalizationService();
        var (title, message) = ChangePresetNamesDialog.BuildResultSummary(loc, 0, errors.Length, errors);
        Assert.Equal("Coś nie wyszło", title);
        Assert.Equal("Nie udało się zmienić nazwy żadnego pliku.\n\nCo poszło nie tak:\nbłąd A\nbłąd B", message);

        loc.ChangeCulture("en");
        (title, message) = ChangePresetNamesDialog.BuildResultSummary(loc, 0, errors.Length, errors);
        Assert.Equal("Something went wrong", title);
        Assert.Equal("None of the files could be renamed.\n\nWhat went wrong:\nbłąd A\nbłąd B", message);
    }

    [Fact]
    public void PartialSummaryUsesBothPluralsAndKeepsErrorsInOrder()
    {
        var errors = new[] { "pierwszy", "drugi", "trzeci" };
        var loc = new LocalizationService();
        var (title, message) = ChangePresetNamesDialog.BuildResultSummary(loc, 22, errors.Length, errors);
        Assert.Equal("Częściowo gotowe", title);
        Assert.Equal("zmieniono nazwy 22 plików.\n3 pliki nie zostały zmienione.\n\nCo poszło nie tak:\npierwszy\ndrugi\ntrzeci", message);

        loc.ChangeCulture("en");
        (title, message) = ChangePresetNamesDialog.BuildResultSummary(loc, 22, errors.Length, errors);
        Assert.Equal("Partly done", title);
        Assert.Equal("renamed 22 files.\n3 files could not be renamed.\n\nWhat went wrong:\npierwszy\ndrugi\ntrzeci", message);
    }

    [Fact]
    public void ErrorDetailFormatsInBothLocalesWithoutJargon()
    {
        var loc = new LocalizationService();
        Assert.Equal("Plik o nazwie 'lobby.txt' już istnieje. Wybierz inną nazwę.",
            loc.GetFormatted("ChangePresetNames.ErrorFileExists", "lobby.txt"));
        // SUS-50: bez treści wyjątku w tekście dla użytkownika (szczegóły tylko w logu).
        Assert.Equal("Nie udało się zmienić nazwy pliku 'stary'. Sprawdź, czy plik nie jest otwarty w innym programie.",
            loc.GetFormatted("ChangePresetNames.ErrorRenameFailed", "stary"));

        loc.ChangeCulture("en");
        Assert.Equal("A file named 'lobby.txt' already exists. Choose a different name.",
            loc.GetFormatted("ChangePresetNames.ErrorFileExists", "lobby.txt"));
        Assert.Equal("Could not rename the file 'stary'. Check that the file is not open in another program.",
            loc.GetFormatted("ChangePresetNames.ErrorRenameFailed", "stary"));
    }

    [Fact]
    public void DialogUsesLocalizationServiceAndHasNoHardcodedResultCopy()
    {
        var source = File.ReadAllText(FindDialogSource()).Replace("\r\n", "\n");
        Assert.Contains("_loc = App.GetService<ILocalizationService>();", source);
        Assert.Contains("ChangePresetNames.ErrorFileExists", source);
        Assert.Contains("ChangePresetNames.ErrorInvalidChars", source);
        Assert.Contains("ChangePresetNames.ErrorRenameFailed", source);
        Assert.Contains("ChangePresetNames.SaveFailed", source);
        Assert.DoesNotContain("Pomyślnie zmieniono", source);
        Assert.DoesNotContain("Nie udało się zmienić nazwy żadnego pliku", source);
        Assert.DoesNotContain("Częściowy sukces", source);
        Assert.DoesNotContain("Wystąpił błąd podczas zapisywania", source);
        // Operacje na plikach bez zmian.
        Assert.Contains("File.Move(fileItem.FullPath, newFilePath);", source);
        Assert.Contains("Path.GetInvalidFileNameChars()", source);
    }

    private static string FindDialogSource()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SUSModder.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, "SUSModder", "Views", "ChangePresetNamesDialog.cs");
    }
}
