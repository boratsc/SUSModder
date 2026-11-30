using System.Collections.Generic;
using SUSModder.Services.Localization;
using SUSModder.ViewModels.Helpers;
using Xunit;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// Kody błędów z Core muszą mieć własny, prosty komunikat — nie mogą wpadać w ogólne „pliki mogły zostać zmienione",
/// gdy naprawa niczego nie zmieniła. Mapa kluczy nie może też zgubić wcześniejszych kodów przy dopisywaniu nowych.
/// </summary>
public sealed class ModPackRepairErrorMessagesTests
{
    [Theory]
    [InlineData("mod_pack_repair_map_unreadable", "UI.Packs.Repair.Errors.MapUnreadable")]
    [InlineData("mod_pack_repair_map_missing", "UI.Packs.Repair.Errors.InstallationChanged")]
    [InlineData("mod_pack_repair_vanilla_config_missing", "UI.Packs.Repair.Errors.EpicSetupMissing")]
    [InlineData("mod_pack_repair_vanilla_manifest_missing", "UI.Packs.Repair.Errors.EpicDownloadMissing")]
    [InlineData("mod_pack_repair_vanilla_auth_required", "UI.Packs.Repair.Errors.EpicLoginRequired")]
    [InlineData("mod_pack_repair_epic_vanilla_unavailable", "UI.Packs.Repair.Errors.EpicGameOnly")]
    public void CoreErrorCodesKeepTheirOwnSeparateMessage(string code, string expectedKey) =>
        Assert.Equal(expectedKey, ModPackRepairMessages.ErrorKey(code));

    [Fact]
    public void RepairWasNotStartedCodesNeverSayFilesMayHaveBeenChanged()
    {
        string[] notStarted =
        [
            "mod_pack_repair_map_unreadable",
            "mod_pack_repair_vanilla_config_missing",
            "mod_pack_repair_vanilla_manifest_missing"
        ];

        foreach (var culture in new[] { "pl", "en" })
        {
            var loc = new LocalizationService();
            loc.ChangeCulture(culture);
            var failedKey = loc.Get("UI.Packs.Repair.Errors.Failed");

            foreach (var code in notStarted)
            {
                var message = ModPackRepairMessages.Error(loc, code);
                Assert.NotEqual(failedKey, message);
                Assert.DoesNotContain("mogły zostać zmienione", message);
                Assert.DoesNotContain("may have changed", message);
                Assert.False(message.StartsWith('['), "Brak tłumaczenia: " + message);
            }
        }
    }

    [Theory]
    [InlineData("mod_pack_repair_map_unreadable")]
    [InlineData("mod_pack_repair_vanilla_config_missing")]
    [InlineData("mod_pack_repair_vanilla_manifest_missing")]
    public void NewMessagesArePlainAndLocalizedInBothLanguages(string code)
    {
        var messages = new Dictionary<string, string>();
        foreach (var culture in new[] { "pl", "en" })
        {
            var loc = new LocalizationService();
            loc.ChangeCulture(culture);
            messages[culture] = ModPackRepairMessages.Error(loc, code);
        }

        Assert.NotEqual(messages["pl"], messages["en"]);
        foreach (var message in messages.Values)
        {
            Assert.False(string.IsNullOrWhiteSpace(message));
            Assert.DoesNotContain("UI.Packs.Repair", message);
            foreach (var forbidden in new[] { "manifest", "ACF", "branch", "probe", "sygnatura" })
                Assert.DoesNotContain(forbidden, message, System.StringComparison.OrdinalIgnoreCase);
        }
    }
}