using System.Text.Json;
using System.Text.RegularExpressions;
using SUSModder.Services.Localization;
using SUSModder.ViewModels.Helpers;
using Xunit;

namespace SUSModder.Tests.Localization;

public sealed class ModPackRepairLocalizationTests
{
    private static readonly string[] RepairCodes =
    [
        "mod_instance_not_found",
        "mod_instance_installer_unavailable",
        "mod_pack_repair_pack_unavailable",
        "mod_pack_repair_platform_unsupported",
        "mod_pack_repair_external_dll_too_large",
        "mod_pack_repair_external_dll_size_mismatch",
        "mod_pack_repair_full_version_unknown",
        "mod_pack_repair_installed_version_unknown",
        "mod_pack_full_mod_among_version_unresolved",
        "custom_full_among_version_missing",
        "mod_pack_repair_pack_required",
        "mod_pack_repair_pack_mismatch",
        "mod_pack_repair_full_version_changed",
        "mod_pack_missing_full_mod",
        "mod_pack_full_mod_not_in_catalog",
        "mod_pack_repair_pack_blocked",
        "mod_pack_repair_external_dll_not_clean",
        "mod_pack_repair_full_download_missing",
        "mod_pack_repair_external_dll_download_missing",
        "custom_full_download_missing",
        "mod_pack_repair_map_missing",
        "mod_pack_repair_map_mismatch",
        "mod_pack_repair_map_version_mismatch",
        "mod_pack_repair_state_mismatch",
        "mod_pack_repair_target_missing",
        "mod_pack_repair_unsafe_path",
        "mod_pack_repair_path_is_link",
        "mod_pack_repair_path_unreadable",
        "mod_pack_repair_unsafe_dll_path",
        "mod_pack_repair_duplicate_dll",
        "mod_pack_repair_duplicate_dll_target",
        "mod_pack_repair_dll_version_unknown",
        "mod_pack_repair_dll_not_in_catalog",
        "mod_pack_repair_dll_unavailable",
        "mod_pack_repair_external_dll_hash_missing",
        "mod_pack_repair_external_dll_hash_mismatch",
        "mod_pack_repair_consent_required",
        "mod_pack_repair_check_required",
        "mod_pack_repair_in_progress",
        "mod_pack_repair_target_changed",
        "mod_pack_repair_cancelled",
        "mod_pack_repair_check_failed",
        "mod_pack_repair_recheck_failed",
        "mod_pack_repair_incomplete",
        "mod_pack_repair_safe_delete_unavailable",
        "mod_pack_repair_vanilla_auth_required",
        "mod_pack_repair_epic_vanilla_unavailable",
        "mod_pack_repair_vanilla_target_not_empty",
        "mod_pack_repair_failed",
        "mod_pack_repair_staged_version_mismatch",
        "mod_pack_repair_staged_dll_path_mismatch",
        "mod_pack_repair_external_dll_failed",
        "mod_pack_repair_commit_failed",
        "mod_pack_repair_vanilla_missing",
        "mod_pack_repair_vanilla_registered",
        "mod_pack_repair_dll_missing",
        "mod_pack_repair_state_cleanup_failed",
        "mod_pack_repair_unavailable"
    ];

    [Theory]
    [InlineData("pl")]
    [InlineData("en")]
    public void EveryRepairErrorIsLocalizedWithoutRawCodesOrPlaceholders(string culture)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture(culture);

        foreach (var code in RepairCodes)
        {
            var message = ModPackRepairMessages.Error(loc, code);
            Assert.False(string.IsNullOrWhiteSpace(message), code);
            Assert.DoesNotContain("UI.Packs.Repair", message, StringComparison.Ordinal);
            Assert.DoesNotContain("mod_pack_repair_", message, StringComparison.Ordinal);
            Assert.DoesNotContain("mod_pack_", message, StringComparison.Ordinal);
            Assert.DoesNotContain("custom_full_", message, StringComparison.Ordinal);
            Assert.DoesNotContain("mod_instance_", message, StringComparison.Ordinal);
            Assert.DoesNotContain("{0}", message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("pl", "external_dll_too_large")]
    [InlineData("pl", "external_dll_size_mismatch")]
    [InlineData("en", "external_dll_too_large")]
    [InlineData("en", "external_dll_size_mismatch")]
    public void DamagedAddonDownloadGetsItsOwnPlainExplanation(string culture, string code)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture(culture);

        var message = ModPackRepairMessages.Error(loc, "mod_pack_repair_" + code);

        Assert.Contains(culture == "pl" ? "pobr" : "download", message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(culture == "pl" ? "dodatk" : "add-on", message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(culture == "pl" ? "autor" : "author", message, StringComparison.OrdinalIgnoreCase);
        AssertDoesNotClaimSteamOnly(message);
    }

    [Theory]
    [InlineData("pl", "mod_pack_repair_platform_unsupported", "Zainstaluj jako nowy zestaw")]
    [InlineData("en", "mod_pack_repair_platform_unsupported", "Install as new pack")]
    [InlineData("pl", "mod_pack_repair_unavailable", "Zestaw")]
    [InlineData("en", "mod_pack_repair_unavailable", "pack")]
    public void RepairFailuresNeverClaimSteamOnlyAndKeepAUsefulExplanation(
        string culture,
        string code,
        string expectedFragment)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture(culture);

        var message = ModPackRepairMessages.Error(loc, code);

        Assert.Contains(expectedFragment, message, StringComparison.OrdinalIgnoreCase);
        AssertDoesNotClaimSteamOnly(message);
    }

    [Theory]
    [InlineData("pl")]
    [InlineData("en")]
    public void DeleteNoticeWarnsAllFilesAreRemovedWithoutCopyAndRequiresConsent(string culture)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture(culture);

        var text = loc.Get("UI.Packs.Repair.ConfirmMessage");
        Assert.Contains(culture == "pl" ? "WSZYSTKIE" : "ALL", text, StringComparison.Ordinal);
        Assert.Contains(culture == "pl" ? "kopii" : "copy", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(culture == "pl" ? "dodatki" : "add-ons", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            culture == "pl" ? "Tak, napraw zestaw" : "Yes, repair pack",
            text,
            StringComparison.Ordinal);
        AssertNotPlatformJargon(text);
    }

    [Theory]
    [InlineData("pl", "mod_pack_repair_safe_delete_unavailable")]
    [InlineData("pl", "mod_pack_repair_vanilla_auth_required")]
    [InlineData("en", "mod_pack_repair_safe_delete_unavailable")]
    [InlineData("en", "mod_pack_repair_vanilla_auth_required")]
    public void FailClosedRepairErrorsSayRepairNeverStartedAndFilesUntouched(
        string culture,
        string code)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture(culture);

        var message = ModPackRepairMessages.Error(loc, code);

        Assert.Contains(
            culture == "pl" ? "nie została rozpoczęta" : "was not started",
            message,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            culture == "pl" ? "nie zmieniliśmy żadnych plików" : "didn't change any files",
            message,
            StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            culture == "pl" ? "mogły zostać zmienione" : "may have changed",
            message,
            StringComparison.OrdinalIgnoreCase);
        AssertNotPlatformJargon(message);
        AssertDoesNotClaimSteamOnly(message);
    }

    [Theory]
    [InlineData("pl", "mod_pack_repair_safe_delete_unavailable")]
    [InlineData("en", "mod_pack_repair_safe_delete_unavailable")]
    [InlineData("pl", "mod_pack_repair_vanilla_auth_required")]
    [InlineData("en", "mod_pack_repair_vanilla_auth_required")]
    public void FailClosedRepairErrorsMakeNoFalsePromises(string culture, string code)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture(culture);

        var message = ModPackRepairMessages.Error(loc, code);

        Assert.Contains(
            culture == "pl" ? "nie jest obecnie dostępna" : "isn't available right now",
            message,
            StringComparison.OrdinalIgnoreCase);
        if (culture == "pl")
        {
            foreach (var forbidden in new[] { "innym komputerze", "ponownie", "działają jak dotąd", "zaloguj" })
                Assert.DoesNotContain(forbidden, message, StringComparison.OrdinalIgnoreCase);
        }
        else
        {
            foreach (var forbidden in new[] { "another computer", "try again", "still work", "sign in" })
                Assert.DoesNotContain(forbidden, message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("pl", "mod_pack_repair_installed_version_unknown", "UI.Packs.Repair.Errors.InstalledVersionUnknown", "nie udało się potwierdzić")]
    [InlineData("en", "mod_pack_repair_installed_version_unknown", "UI.Packs.Repair.Errors.InstalledVersionUnknown", "couldn't confirm")]
    [InlineData("pl", "mod_pack_repair_staged_version_mismatch", "UI.Packs.Repair.Errors.InstalledVersionMismatch", "nie pasuje")]
    [InlineData("en", "mod_pack_repair_staged_version_mismatch", "UI.Packs.Repair.Errors.InstalledVersionMismatch", "doesn't match")]
    public void PostRepairVersionFailuresExplainPossibleChangesAndOneRetryAction(
        string culture,
        string code,
        string expectedKey,
        string expectedReason)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture(culture);

        Assert.Equal(expectedKey, ModPackRepairMessages.ErrorKey(code));
        var message = ModPackRepairMessages.Error(loc, code);

        Assert.Contains(expectedReason, message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            culture == "pl" ? "Pliki zestawu mogły zostać zmienione" : "Pack files may have changed",
            message,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            culture == "pl" ? "1. Kliknij „Ponów naprawę”" : "1. Click \"Resume repair\"",
            message,
            StringComparison.Ordinal);
        foreach (var forbidden in culture == "pl"
                     ? new[] { "nie została uruchomiona", "nie zmieniliśmy żadnych plików", "nic się nie zmieniło" }
                     : new[] { "was not started", "didn't change any files", "nothing was changed" })
            Assert.DoesNotContain(forbidden, message, StringComparison.OrdinalIgnoreCase);
        AssertNotPlatformJargon(message);
        AssertDoesNotClaimSteamOnly(message);
    }

    private static void AssertDoesNotClaimSteamOnly(string text)
    {
        Assert.DoesNotContain("tylko dla zestawów ze Steam", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("works only for Steam", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("only for Steam", text, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("pl")]
    [InlineData("en")]
    public void OccupiedGameFolderSaysPreparationFailedAndRepairStoppedWithoutFileInstructions(string culture)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture(culture);

        var message = ModPackRepairMessages.Error(loc, "mod_pack_repair_vanilla_target_not_empty");

        // Katalog docelowy gry to wewnętrzny, losowy katalog naprawy — użytkownik go nie zna i przy kolejnej próbie
        // dostanie inny. Wolno więc powiedzieć tylko, że przygotowanie miejsca się nie udało i naprawa stanęła.
        Assert.Contains(
            culture == "pl" ? "przygotować miejsca na grę" : "prepare the place for the game",
            message,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            culture == "pl" ? "naprawa została zatrzymana" : "repair was stopped",
            message,
            StringComparison.OrdinalIgnoreCase);
        foreach (var forbidden in culture == "pl"
                     ? new[]
                     {
                         // brak fałszywej instrukcji przenoszenia/usuwania plików użytkownika
                         "przenieś", "przenieś te", "usuń", "skopiuj", "zrób kopię",
                         // brak twierdzeń o stanie plików (stara instalacja) i o „nic się nie zmieniło"
                         "stara instalacja", "starych plikach", "pliki", "nic się nie zmieniło",
                         "nie zmieniliśmy żadnych plików", "mogły zostać zmienione"
                     }
                     : new[]
                     {
                         "move ", "delete", "copy ", "back up", "backup",
                         "old installation", "files", "nothing was changed",
                         "didn't change any files", "may have changed"
                     })
            Assert.DoesNotContain(forbidden, message, StringComparison.OrdinalIgnoreCase);

        // Wycofanie twierdzenia nie może zakazywać ponowienia: kolejna próba ma sens.
        AssertNotPlatformJargon(message);
        AssertDoesNotClaimSteamOnly(message);
    }

    [Theory]
    [InlineData("pl", "wersja gry jest inna")]
    [InlineData("en", "installed game version is different")]
    public void WrongGameVersionExplanationStaysAvailable(string culture, string expectedFragment)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture(culture);

        Assert.Contains(expectedFragment, loc.Get("UI.Inspector.GameVersionMismatch"), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("pl", "2026.11.10", "2026.11.20")]
    [InlineData("en", "2026.11.10", "2026.11.20")]
    public void ConfirmationExplainsVersionsReinstallDeletionAndInterruption(
        string culture,
        string installed,
        string required)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture(culture);

        var text = ModPackRepairMessages.Confirmation(loc, new SUSModder.Core.Models.ModPackRepairCheckResult
        {
            InstanceId = "i1",
            NeedsRepair = true,
            CanRepair = true,
            InstalledAmongVersion = installed,
            RequiredAmongVersion = required,
            CheckToken = "token"
        });

        Assert.Contains(installed, text, StringComparison.Ordinal);
        Assert.Contains(required, text, StringComparison.Ordinal);
        Assert.Contains("1.", text, StringComparison.Ordinal);
        Assert.Contains("2.", text, StringComparison.Ordinal);
        Assert.Contains("3.", text, StringComparison.Ordinal);
        AssertNotPlatformJargon(text);
    }

    [Theory]
    [InlineData("pl", "naprawa nie została rozpoczęta", "nie jest teraz możliwa", "mogły zostać zmienione")]
    [InlineData("en", "Repair was not started", "isn't now possible", "may have changed")]
    public void EpicGameOnlySaysRepairNeverStartedWithoutGenericFailure(
        string culture,
        string expectedNeutral,
        string forbiddenFraming,
        string forbiddenGenericFailure)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture(culture);

        var message = ModPackRepairMessages.Error(loc, "mod_pack_repair_epic_vanilla_unavailable");

        // Ten sam zestaw pokazuje jedną, prawdziwą informację — bez drugiego, ogólnego „naprawa mogła zmienić pliki".
        Assert.Contains(expectedNeutral, message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(forbiddenFraming, message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(forbiddenGenericFailure, message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Epic", message, StringComparison.Ordinal);
        Assert.Contains("1.", message, StringComparison.Ordinal);
        Assert.Contains("2.", message, StringComparison.Ordinal);
        AssertNotPlatformJargon(message);
        AssertDoesNotClaimSteamOnly(message);
    }

    [Fact]
    public void PolishAndEnglishRepairKeysMatchWithSamePlaceholders()
    {
        var pl = LoadFlatKeys("pl");
        var en = LoadFlatKeys("en");

        var repairKeys = pl.Keys.Where(key => key.StartsWith("UI.Packs.Repair", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(repairKeys);
        Assert.Equal(
            repairKeys.OrderBy(key => key, StringComparer.Ordinal),
            en.Keys.Where(key => key.StartsWith("UI.Packs.Repair", StringComparison.Ordinal))
                .OrderBy(key => key, StringComparer.Ordinal));

        foreach (var key in repairKeys)
        {
            Assert.False(string.IsNullOrWhiteSpace(pl[key]), key);
            Assert.False(string.IsNullOrWhiteSpace(en[key]), key);
            Assert.Equal(
                Placeholders(pl[key]).OrderBy(x => x, StringComparer.Ordinal),
                Placeholders(en[key]).OrderBy(x => x, StringComparer.Ordinal));
        }
    }

    private static void AssertNotPlatformJargon(string text)
    {
        // "COM" is matched as a whole word: plain "computer"/"comes" must not trip the guard.
        foreach (var word in new[] { "manifest", "ACF", "branch", "probe", @"\bCOM\b", "rejestr", "sygnatura", "dryf" })
            Assert.DoesNotMatch(new Regex(word, RegexOptions.IgnoreCase), text);
    }

    private static IEnumerable<string> Placeholders(string value) =>
        Regex.Matches(value, @"\{(\d+)\}").Select(match => match.Groups[1].Value).Distinct();

    private static Dictionary<string, string> LoadFlatKeys(string culture)
    {
        var path = Path.Combine(RepoRoot(), "SUSModder", "Localization", culture + ".json");
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        Flatten(document.RootElement, string.Empty, result);
        return result;
    }

    private static void Flatten(JsonElement element, string prefix, Dictionary<string, string> result)
    {
        foreach (var property in element.EnumerateObject())
        {
            var key = prefix.Length == 0 ? property.Name : prefix + "." + property.Name;
            if (property.Value.ValueKind == JsonValueKind.Object)
                Flatten(property.Value, key, result);
            else
                result[key] = property.Value.GetString() ?? string.Empty;
        }
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}