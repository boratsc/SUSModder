using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// SUS-46: dialog aktualizacji Velopack pokazuje wszystkie widoczne komunikaty z zasobów PL/EN,
/// a proces aktualizacji i obsługa błędów pozostają bez zmian (ta sama kolejność dialogu i Close).
/// </summary>
public class VelopackUpdateDialogLocalizationTests
{
    private static readonly string[] Keys =
    {
        "Updates.MissingDependencies",
        "Updates.MissingUpdateInfo",
        "Updates.DownloadProgress",
        "Updates.DownloadFailed",
        "Updates.ApplyingUpdate",
        "Updates.UnexpectedUpdateError",
        "Dialogs.Error.Title"
    };

    [Fact]
    public void VelopackUpdateDialogKeysExistInBothLocalesWithMatchingPlaceholders()
    {
        var pl = Read("pl", key => Keys.Contains(key), "velopack-dialog");
        var en = Read("en", key => Keys.Contains(key), "velopack-dialog");

        foreach (var key in Keys)
        {
            Assert.True(pl.TryGetValue(key, out var polish), $"Missing Polish: {key}");
            Assert.False(string.IsNullOrWhiteSpace(polish));
            Assert.True(en.TryGetValue(key, out var english), $"Missing English: {key}");
            Assert.False(string.IsNullOrWhiteSpace(english));
            Assert.Equal(Placeholders(polish!), Placeholders(english!));
        }

        Assert.Equal(new[] { "0" }, Placeholders(pl["Updates.DownloadProgress"]));
        Assert.Equal(new[] { "0" }, Placeholders(pl["Updates.DownloadFailed"]));
        Assert.Equal(new[] { "0" }, Placeholders(pl["Updates.UnexpectedUpdateError"]));
    }

    [Fact]
    public void VelopackUpdateDialogWiresLocalizedTextOnEveryVisibleBranch()
    {
        var path = Path.Combine(RepoRoot(), "SUSModder", "Views", "VelopackUpdateDialog.axaml.cs");
        var source = File.ReadAllText(path);

        // Dialog resolves the DI localization service the same way the rest of the app does
        // (see DllUpdateConfirmDialog), with no invented fallback wrapper.
        Assert.Contains("using SUSModder.Core.Services.Localization;", source);
        Assert.Contains("private readonly ILocalizationService _localizationService;", source);
        Assert.Contains("_localizationService = App.GetService<ILocalizationService>();", source);
        Assert.DoesNotContain("private string T(", source);
        Assert.DoesNotContain("private string TF(", source);

        // Error dialog keeps the original order: create, await show, then close.
        Assert.Contains("new MessageDialog(_localizationService.Get(\"Dialogs.Error.Title\"), message)", source);
        Assert.Contains("await dialog.ShowDialog(this);", source);
        Assert.Matches(@"await dialog\.ShowDialog\(this\);\s*Close\(\);", source);

        // All six previously hardcoded update strings now come from resources.
        foreach (var key in Keys.Where(k => k.StartsWith("Updates.", StringComparison.Ordinal)))
            Assert.Contains($"\"{key}\"", source);

        Assert.DoesNotContain("Błąd aktualizacji", source);
        Assert.DoesNotContain("Pobieranie aktualizacji...", source);
        Assert.DoesNotContain("Zastosowywanie aktualizacji...", source);
        Assert.DoesNotContain("Nieoczekiwany błąd", source);

        Assert.Contains("GetFormatted(\"Updates.DownloadProgress\", percentage)", source);
        Assert.Contains("GetFormatted(\"Updates.DownloadFailed\", downloadResult.ErrorMessage ?? string.Empty)", source);
        Assert.Contains("GetFormatted(\"Updates.UnexpectedUpdateError\", ex.Message)", source);

        // Update process itself is untouched.
        Assert.Contains("await _updateService.DownloadUpdateAsync(updateInfo, progress);", source);
        Assert.Contains("await _updateService.ApplyUpdateAndRestartAsync(updateInfo);", source);
        Assert.Contains("Environment.Exit(0);", source);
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
