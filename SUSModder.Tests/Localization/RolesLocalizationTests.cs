using SUSModder.Services.Localization;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// E14: migracja tekstów ról do UI.Roles.* — stare sekcje RolesWindow.* i RoleDetail.*
/// usunięte z obu locale; klucz przycisku „Role" w drawerze zostaje.
/// </summary>
public class RolesLocalizationTests
{
    [Fact]
    public void LegacyRolesWindowAndRoleDetailSectionsAreRemoved()
    {
        foreach (var locale in new[] { "pl", "en" })
        {
            var keys = LocalizationTestHelpers.Read(locale, _ => false, "roles");
            Assert.DoesNotContain(keys.Keys, k => k.StartsWith("RolesWindow.", StringComparison.Ordinal));
            Assert.DoesNotContain(keys.Keys, k => k.StartsWith("RoleDetail.", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void RolesButtonKeySurvivesMigration()
    {
        var loc = new LocalizationService();
        Assert.Equal("Role", loc.Get("UI.Buttons.Roles"));
        loc.ChangeCulture("en");
        Assert.Equal("Roles", loc.Get("UI.Buttons.Roles"));
    }

    [Fact]
    public void RolesTabAndFilterLabelsRenderInBothLocales()
    {
        var loc = new LocalizationService();
        Assert.Equal("Role", loc.Get("UI.Tabs.Roles"));
        Assert.Equal("Wszystkie kategorie", loc.Get("UI.Roles.AllCategories"));
        Assert.Equal("3 z 12 ról", loc.GetFormatted("UI.Roles.ModRoleCount", 3, 12));
        loc.ChangeCulture("en");
        Assert.Equal("Roles", loc.Get("UI.Tabs.Roles"));
        Assert.Equal("All categories", loc.Get("UI.Roles.AllCategories"));
        Assert.Equal("3 of 12 roles", loc.GetFormatted("UI.Roles.ModRoleCount", 3, 12));
    }

    /// <summary>E16 (W1) + E18 (M1): nagłówek i hint stanu pustego nie twierdzą faktu o katalogu (online+fail = pustka); retry w obu językach.</summary>
    [Fact]
    public void EmptyModsHeaderAndHintAreNeutralWithRetryInBothLocales()
    {
        var loc = new LocalizationService();
        Assert.Equal("Nie widzimy tu modów z rolami", loc.Get("UI.Roles.EmptyMods"));
        Assert.Equal("Nie udało się potwierdzić, czy katalog ma mody z rolami.", loc.Get("UI.Roles.EmptyModsHint"));
        Assert.Equal("Spróbuj ponownie", loc.Get("UI.Roles.Retry"));
        loc.ChangeCulture("en");
        Assert.Equal("We don't see any mods with roles here", loc.Get("UI.Roles.EmptyMods"));
        Assert.Equal("We couldn't confirm whether the catalog has mods with roles.", loc.Get("UI.Roles.EmptyModsHint"));
        Assert.Equal("Try again", loc.Get("UI.Roles.Retry"));
    }

}