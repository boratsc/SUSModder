using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// E8: pełne rodziny kluczy redesignu 4.0 (E2–E7) istnieją w PL i EN
/// z identycznymi placeholderami. Zakres prefiksowy — łapie też klucze
/// dodane po testach jednostkowych E3/E4.
/// </summary>
public class RedesignE8LocalizationTests
{
    private static readonly string[] KeyPrefixes =
    [
        "Settings.Main.",
        "UI.TopBar.",
        "UI.Sidebar.",
        "UI.Window.",
        "UI.Browser.",
        "UI.Tabs.",
        "UI.Roles.",
        "UI.Inspector.",
        "UI.Packs.",
        "UI.DllManager.",
        "UI.Bulk.Packs.",
        "UI.CommunityChat.Toast.",
        "Dialogs.PostInstallFailure.",
        "Dialogs.AmongUsNotFound."
    ];

    [Fact]
    public void RedesignKeysHaveBothLocalesAndMatchingPlaceholders()
    {
        var pl = Read("pl", IsRedesignKey, "redesign");
        var en = Read("en", IsRedesignKey, "redesign");
        var keys = pl.Keys.Concat(en.Keys).Where(IsRedesignKey).Distinct().ToArray();
        Assert.NotEmpty(keys);
        foreach (var key in keys)
        {
            Assert.True(pl.TryGetValue(key, out var polish), $"Missing Polish: {key}");
            Assert.True(en.TryGetValue(key, out var english), $"Missing English: {key}");
            Assert.False(string.IsNullOrWhiteSpace(polish), key);
            Assert.False(string.IsNullOrWhiteSpace(english), key);
            Assert.Equal(Placeholders(polish!), Placeholders(english!));
        }
    }

    private static bool IsRedesignKey(string key) =>
        KeyPrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal));

}
