using System.Text.RegularExpressions;
using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// Awaryjne fallbacki walidacji folderu modów w AppSettingsViewModel (gdy brak/uszkodzona
/// lokalizacja) muszą być po polsku i identyczne z wpisami pl.json, z tymi samymi
/// placeholderami {0} {1}. Wybór kodów błędów nie może się zmienić.
/// </summary>
public class AppSettingsValidationFallbackLocalizationTests
{
    private const string UnknownFallback = "Nie udało się sprawdzić folderu.";
    private const string UnknownKey = "Settings.Paths.ModsInstallPath.Unknown";
    private const string UnknownEnContains = "couldn't check";

    private static readonly (string Key, string Fallback)[] Fallbacks =
    {
        ("AppSettings.ValidationError", "Błąd walidacji"),
        ("AppSettings.AccessError", "Błąd dostępu"),
        ("AppSettings.CannotAccessDirectory", "Nie można utworzyć lub uzyskać dostępu do katalogu:\n{0}\n\nSzczegóły zapisano w logu."),
        ("Settings.Paths.ModsInstallPath.Empty", "Ścieżka instalacji modów nie może być pusta"),
        ("Settings.Paths.ModsInstallPath.Invalid", "Nieprawidłowa ścieżka"),
        ("Settings.Paths.ModsInstallPath.ProtectedLocation", "Katalog instalacji modów nie może znajdować się w Program Files, folderze gry Steam ani w instalacji Among Us."),
        ("Settings.Paths.ModsInstallPath.NotWritable", "Brak uprawnień zapisu w wybranym katalogu. Wybierz folder w profilu użytkownika (np. %APPDATA%\\Among Us - Mody)."),
    };

    [Fact]
    public void FallbacksMatchPolishResourcesAndKeepPlaceholders()
    {
        var pl = Read("pl", _ => false, "validation-fallback");

        foreach (var (key, fallback) in Fallbacks)
        {
            Assert.True(pl.TryGetValue(key, out var polish), $"Missing Polish: {key}");
            Assert.Equal(polish, fallback);
            Assert.Equal(Placeholders(polish!), Placeholders(fallback));
        }
    }

    [Fact]
    public void GetLocalizedValidationMessageKeepsCodesAndUsesPolishFallbacks()
    {
        var method = ReadMethod(RepoRoot(), "GetLocalizedValidationMessage");
        var fullText = ReadSettingsSource(RepoRoot());

        // Kody i przypisane klucze bez zmian (metoda walidacji ścieżki).
        Assert.Contains("ModsInstallPathGuard.ErrorEmpty", method);
        Assert.Contains("ModsInstallPathGuard.ErrorInvalidPath", method);
        Assert.Contains("ModsInstallPathGuard.ErrorProgramFiles", method);
        Assert.Contains("ModsInstallPathGuard.ErrorSteamGameInstall", method);
        Assert.Contains("ModsInstallPathGuard.ErrorGameInstallDirectory", method);
        Assert.Contains("ModsInstallPathGuard.ErrorNotWritable", method);

        // Fallbacki w metodzie walidacji ścieżki (po ??).
        string[] pathFallbacks =
        {
            "Ścieżka instalacji modów nie może być pusta",
            "Nieprawidłowa ścieżka",
            "Katalog instalacji modów nie może znajdować się w Program Files, folderze gry Steam ani w instalacji Among Us.",
            "Brak uprawnień zapisu w wybranym katalogu. Wybierz folder w profilu użytkownika (np. %APPDATA%\\\\Among Us - Mody).",
        };
        foreach (var fallback in pathFallbacks)
            Assert.Contains(fallback, method);

        // Nieznany kod: lokalizowany po PL/EN, z polskim fallbackiem, bez straszenia.
        Assert.Contains($"\"{UnknownKey}\"", method);
        Assert.Contains("GetUnknownFolderValidationMessage", method);
        Assert.DoesNotContain("Unknown validation error", method);

        // Fallbacki tytułów i dostępu (po ?? w SaveSettings) też muszą być polskie.
        Assert.Contains("Błąd walidacji", fullText);
        Assert.Contains("Błąd dostępu", fullText);
        Assert.Contains("Nie można utworzyć lub uzyskać dostępu do katalogu:\\n{0}\\n\\nSzczegóły zapisano w logu.", fullText);
        Assert.DoesNotContain("?? \"Validation error\"", fullText);
        Assert.DoesNotContain("?? \"Access error\"", fullText);
    }

    [Fact]
    public void UnknownCodeIsLocalizedInPolishAndEnglish()
    {
        var pl = Read("pl", _ => false, "validation-fallback");
        var en = Read("en", _ => false, "validation-fallback");

        Assert.True(pl.TryGetValue(UnknownKey, out var polish), $"Missing Polish: {UnknownKey}");
        Assert.True(en.TryGetValue(UnknownKey, out var english), $"Missing English: {UnknownKey}");

        // Ten sam klucz, brak placeholderów w obu językach.
        Assert.Empty(Placeholders(polish!));
        Assert.Empty(Placeholders(english!));

        // EN jest przetłumaczone (nie powtarza polskiego tekstu), PL neutralne i bez straszenia.
        Assert.NotEqual(polish, english);
        Assert.DoesNotContain("błąd", polish!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(UnknownEnContains, english, System.StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null, UnknownFallback)]
    [InlineData("", UnknownFallback)]
    [InlineData("[Settings.Paths.ModsInstallPath.Unknown]", UnknownFallback)]
    [InlineData("Choose another folder.", "Choose another folder.")]
    public void UnknownFolderMessage_UsesFallbackOnlyWhenTranslationIsUnavailable(string? value, string expected) =>
        Assert.Equal(expected, SUSModder.ViewModels.AppSettingsViewModel.GetUnknownFolderValidationMessage(value));

    private static string ReadSettingsSource(string root) =>
        File.ReadAllText(Path.Combine(root, "SUSModder", "ViewModels", "AppSettingsViewModel.cs"))
            .Replace("\r\n", "\n");

    private static string ReadMethod(string root, string methodName)
    {
        var file = Path.Combine(root, "SUSModder", "ViewModels", "AppSettingsViewModel.cs");
        var text = File.ReadAllText(file).Replace("\r\n", "\n");
        var match = Regex.Match(text, $@"private string {methodName}\(.*?\n        \}}", RegexOptions.Singleline);
        Assert.True(match.Success, $"Method not found: {methodName}");
        return match.Value;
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
