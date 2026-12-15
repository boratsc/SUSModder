using System.Text.RegularExpressions;
using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// SUS-46: parytet kluczy pl/en (z tymi samymi placeholderami) oraz brak twardych tekstów i kolorów
/// w plikach już przeniesionych do lokalizacji i zasobów motywu.
/// </summary>
public class UiHardcodedTextAndColorTests
{
    [Fact]
    public void PolishAndEnglishHaveTheSameKeysAndPlaceholders()
    {
        var pl = Read("pl", _ => false, "parity");
        var en = Read("en", _ => false, "parity");

        Assert.Empty(pl.Keys.Except(en.Keys, StringComparer.Ordinal));
        Assert.Empty(en.Keys.Except(pl.Keys, StringComparer.Ordinal));
        var mismatched = pl.Where(p => !Placeholders(p.Value).SequenceEqual(Placeholders(en[p.Key]))).Select(p => p.Key).ToArray();
        Assert.Empty(mismatched);
    }

    [Theory]
    [InlineData("ViewModels/MainWindowViewModel.Initialization.cs", "Ładowanie konfiguracji modów...")]
    [InlineData("ViewModels/MainWindowViewModel.Initialization.cs", "Błąd podczas inicjalizacji aplikacji")]
    [InlineData("ViewModels/MainWindowViewModel.Initialization.cs", "Gotowe!")]
    [InlineData("ViewModels/MainWindowViewModel.Dialogs.cs", "Typ błędu")]
    [InlineData("ViewModels/MainWindowViewModel.StatusBar.cs", "Dostępne aktualizacje modów:")]
    [InlineData("ViewModels/SteamQrAuthDialogViewModel.cs", "Logowanie nie powiodło się")]
    [InlineData("ViewModels/SteamQrAuthDialogViewModel.cs", "Zeskanuj kod")]
    [InlineData("ViewModels/DllModSelectionViewModel.cs", "Operacje zakończone")]
    [InlineData("ViewModels/DllModSelectionViewModel.cs", "Zainstalowano:")]
    public void MigratedSourceHasNoHardcodedUserText(string file, string literal)
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", file.Replace('/', Path.DirectorySeparatorChar)));
        Assert.DoesNotContain($"\"{literal}", source, StringComparison.Ordinal);
        Assert.DoesNotContain($"$\"{literal}", source, StringComparison.Ordinal);
    }

    [Fact]
    public void RecommendedDiscordsSampleDescriptionsAreLocalized()
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "RecommendedDiscordsViewModel.cs"));
        Assert.DoesNotContain("Description = \"", source, StringComparison.Ordinal);
    }

    private static readonly Regex HexAny = new("#[0-9A-Fa-f]{6,8}\\b", RegexOptions.Compiled);
    private static readonly Regex XmlComment = new("<!--.*?-->", RegexOptions.Compiled | RegexOptions.Singleline);
    // BoxShadow nie przyjmuje zasobu (tylko literał), więc cienie są poza regułą.
    private static readonly Regex BoxShadow = new("BoxShadow(=\"[^\"]*\"|\"\\s+Value=\"[^\"]*\")", RegexOptions.Compiled);

    // Celowe kolory poza motywem: tożsamość marki/flagi/ikony, nie paleta aplikacji.
    private static readonly Dictionary<string, string[]> AllowedOutsideTheme = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Views/SUStatsConfigView.axaml"] = ["#5865F2", "#57F287"], // kolory marki Discord
        ["Views/LanguageSelectionDialog.axaml"] = ["#DC143C", "#012169", "#C8102E"], // flagi PL/EN
        ["Views/RepairOptionsPanel.axaml"] = ["#0288D1", "#4CAF50", "#9C27B0", "#00AAFF", "#00897B", "#E91E63", "#D32F2F"], // kolory tożsamości kafelków napraw
    };

    [Fact]
    public void AxamlOutsideThemeHasNoHardcodedHexColors()
    {
        var root = Path.Combine(RepoRoot(), "SUSModder");
        var offenders = new List<string>();
        foreach (var path in Directory.EnumerateFiles(root, "*.axaml", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (rel.StartsWith("Themes/", StringComparison.Ordinal) || rel.Contains("/obj/") || rel.Contains("/bin/")
                || rel.StartsWith("obj/", StringComparison.Ordinal) || rel.StartsWith("bin/", StringComparison.Ordinal)) continue;
            var xaml = BoxShadow.Replace(XmlComment.Replace(File.ReadAllText(path), ""), "");
            AllowedOutsideTheme.TryGetValue(rel, out var allowed);
            offenders.AddRange(HexAny.Matches(xaml).Select(m => m.Value)
                .Where(c => allowed is null || !allowed.Contains(c, StringComparer.OrdinalIgnoreCase))
                .Select(c => $"{rel}: {c}"));
        }
        Assert.Empty(offenders);
    }

    // Polski literał (ze znakiem diakrytycznym) w łańcuchu znaków kodu aplikacji.
    private static readonly Regex PolishLiteral = new("\"[^\"]*[ąćęłńóśźżĄĆĘŁŃÓŚŹŻ][^\"]*\"", RegexOptions.Compiled);
    // Linie, które nie trafiają do użytkownika: diagnostyka i logi, komunikaty wyjątków dla dewelopera,
    // początek wpisu logu "[Tag] ..." (kontynuacje wywołań wielolinijkowych) oraz zapasowy tekst po `??`
    // (używany tylko, gdy serwis lokalizacji jest null).
    private static readonly Regex NotUserVisible = new(
        @"AppDiagnostics|_diagnosticsOutput|LogDiagnostics|\.Log\.Write|[Tt]ransactionLog|Console\.Write|throw new |^\s*\$?""\[|\?\? \$?""",
        RegexOptions.Compiled);

    // Celowe polskie literały poza lokalizacją (plik -> fragmenty linii).
    private static readonly Dictionary<string, string[]> AllowedPolishLiterals = new(StringComparer.OrdinalIgnoreCase)
    {
        // Dopasowanie po treści komunikatów Core (po polsku): logika, nie wyświetlany tekst.
        ["Services/InstallationSilentUserInteraction.cs"] = ["spróbować ponownie", "Czy chcesz spróbować", "nieznanego błędu", "Przekroczono maksymalną"],
        // Wykrywanie poziomu logu po słowach kluczowych (PL i EN).
        ["Services/ConsoleLogger.cs"] = ["błąd", "wyjątek", "ostrzeżenie"],
        // Tekst zapasowy splasha, zanim serwis lokalizacji jest gotowy.
        ["App.axaml.cs"] = ["SplashText("],
        // Zapasowy tekst sprawdzony testem AppSettingsValidationFallbackLocalizationTests (klucz niezaładowany).
        ["ViewModels/AppSettingsViewModel.cs"] = ["Nie udało się sprawdzić folderu."],
        // Kontynuacje wielolinijkowych wpisów diagnostyki (początek wywołania jest w poprzedniej linii).
        ["Program.cs"] = ["[Program]"],
        ["ViewModels/MainWindowViewModel.BulkOperations.cs"] = ["pozycja pominięta"],
        ["ViewModels/MainWindowViewModel.Updates.cs"] = ["pomijam pozycję"],
        ["ViewModels/MainWindowViewModel.SteamHeadlessCheck.cs"] = ["zamknięto:"],
    };

    [Fact]
    public void CodeHasNoHardcodedPolishUserText()
    {
        var root = Path.Combine(RepoRoot(), "SUSModder");
        var offenders = new List<string>();
        foreach (var path in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (rel.StartsWith("obj/", StringComparison.Ordinal) || rel.StartsWith("bin/", StringComparison.Ordinal)) continue;
            AllowedPolishLiterals.TryGetValue(rel, out var allowed);
            var lines = File.ReadAllLines(path);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal) || !PolishLiteral.IsMatch(line) || NotUserVisible.IsMatch(line)) continue;
                if (allowed is not null && allowed.Any(a => line.Contains(a, StringComparison.Ordinal))) continue;
                offenders.Add($"{rel}:{i + 1}: {line.Trim()}");
            }
        }
        Assert.Empty(offenders);
    }

    private static readonly Regex PolishAxamlText = new("(?:Text|Content|Header|Title|Watermark|ToolTip\\.Tip)=\"[^\"{]*[ąćęłńóśźżĄĆĘŁŃÓŚŹŻ][^\"]*\"", RegexOptions.Compiled);

    [Fact]
    public void AxamlHasNoHardcodedPolishText()
    {
        var root = Path.Combine(RepoRoot(), "SUSModder");
        var offenders = new List<string>();
        foreach (var path in Directory.EnumerateFiles(root, "*.axaml", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
            // Wybór języka jest dwujęzyczny z założenia (pokazywany, zanim język zostanie wybrany).
            if (rel.StartsWith("obj/", StringComparison.Ordinal) || rel.StartsWith("bin/", StringComparison.Ordinal)
                || rel == "Views/LanguageSelectionDialog.axaml") continue;
            offenders.AddRange(PolishAxamlText.Matches(XmlComment.Replace(File.ReadAllText(path), "")).Select(m => $"{rel}: {m.Value}"));
        }
        Assert.Empty(offenders);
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
