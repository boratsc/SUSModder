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
        @"AppDiagnostics|_diagnosticsOutput|LogDiagnostics|\.Log\.Write|[Tt]ransactionLog|Console\.Write|throw new |^\s*\$?""\[|\?\? \$?""" +
        // Ujścia logów Core (w tym prywatne Write( w EpicVersionManager).
        @"|\blog\.Write|_log\.Write|log\?\.Invoke|diagnostics\?\.Write|diagnosticsOutput\?\.Write|_diagnostics\.TryWrite|WriteDiagnostic|TryWrite\(|LogToFile\(|(?<![.\w])Write\(",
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

    // Zapadka dla SUSModder.Core (SUS-81): pliki, które jeszcze mają polski tekst dla użytkownika.
    // Lista ma się tylko kurczyć: po migracji pliku na CoreText test każe go stąd usunąć.
    private static readonly HashSet<string> PendingCoreFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "SUSModder.Core/Api/SUSModderApiClientProvider.cs",
        "SUSModder.Core/Configuration/ModConfigHandler.cs",
        "SUSModder.Core/Data/DatabaseService.Migrations.cs",
        "SUSModder.Core/Data/FavoriteModsRepository.cs",
        "SUSModder.Core/Diagnostics/DiagnosticsOutputExtensions.cs",
        "SUSModder.Core/GameIntegration/EpicModInstaller.cs",
        "SUSModder.Core/GameIntegration/EpicVersionManager.Authentication.cs",
        "SUSModder.Core/GameIntegration/EpicVersionManager.Download.cs",
        "SUSModder.Core/GameIntegration/EpicVersionManager.InstallLayout.cs",
        "SUSModder.Core/GameIntegration/EpicVersionManager.IsolatedInstall.cs",
        "SUSModder.Core/GameIntegration/EpicVersionManager.Launch.cs",
        "SUSModder.Core/GameIntegration/EpicVersionManager.ProcessRunner.cs",
        "SUSModder.Core/GameIntegration/EpicVersionManager.Progress.cs",
        "SUSModder.Core/GameIntegration/EpicVersionManager.Reinstall.cs",
        "SUSModder.Core/GameIntegration/EpicVersionManager.cs",
        "SUSModder.Core/GameIntegration/FullModArchive.cs",
        "SUSModder.Core/GameIntegration/LegendaryBackgroundUpdater.cs",
        "SUSModder.Core/GameIntegration/LegendaryReleaseCatalog.cs",
        "SUSModder.Core/GameIntegration/ModManager.cs",
        "SUSModder.Core/GameIntegration/Steam/DepotDownloaderRunner.cs",
        "SUSModder.Core/GameIntegration/SteamVanillaProvider.Depot.cs",
        "SUSModder.Core/GameIntegration/SteamVanillaProvider.Download.cs",
        "SUSModder.Core/GameIntegration/SteamVanillaProvider.Fallback7z.cs",
        "SUSModder.Core/GameIntegration/SteamVanillaProvider.cs",
        "SUSModder.Core/Services/CatalogSyncService.Validation.cs",
        "SUSModder.Core/Services/CatalogSyncService.cs",
        "SUSModder.Core/Services/DeepLinkService.cs",
        "SUSModder.Core/Services/Discord/CredentialProtector.cs",
        "SUSModder.Core/Services/DllUpdateManager.cs",
        "SUSModder.Core/Services/InstalledVersionState.cs",
        "SUSModder.Core/Services/ModPackInstaller.Repair.Epic.cs",
        "SUSModder.Core/Services/ModPackInstaller.cs",
        "SUSModder.Core/Services/ModPackService.Artifacts.cs",
        "SUSModder.Core/Services/ModPackService.CreateDelete.cs",
        "SUSModder.Core/Services/ModPackService.OwnerToken.cs",
        "SUSModder.Core/Services/ModPackService.Validation.cs",
        "SUSModder.Core/Utilities/FileSystemUtilities.cs",
        "SUSModder.Core/Utilities/InstallPathWriteHelper.cs",
        "SUSModder.Core/Utilities/LobbyUtils.cs",
        "SUSModder.Core/Utilities/RegistryInstaller.cs",
        "SUSModder.Core/Utilities/SharpCompressExtractor.cs",
    };

    [Fact]
    public void CodeHasNoHardcodedPolishUserText()
    {
        var repo = RepoRoot();
        var offenders = new List<string>();
        var coreWithHits = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in new[] { "SUSModder", "SUSModder.Core" })
        {
            var root = Path.Combine(repo, project);
            var isCore = project == "SUSModder.Core";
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
                    if (!isCore && allowed is not null && allowed.Any(a => line.Contains(a, StringComparison.Ordinal))) continue;
                    if (isCore)
                    {
                        coreWithHits.Add($"{project}/{rel}");
                        continue;
                    }
                    offenders.Add($"{rel}:{i + 1}: {line.Trim()}");
                }
            }
        }
        Assert.Empty(offenders);
        // Core: nowy plik z polskim tekstem dla użytkownika jest błędem, a zmigrowany plik trzeba zdjąć z listy.
        Assert.Empty(coreWithHits.Except(PendingCoreFiles, StringComparer.OrdinalIgnoreCase));
        Assert.Empty(PendingCoreFiles.Except(coreWithHits, StringComparer.OrdinalIgnoreCase));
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
