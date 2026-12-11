using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// Komunikat restartu po zmianie kanału aktualizacji: oba teksty istnieją w PL i EN,
/// bez placeholderów i bez żargonu technicznego.
/// </summary>
public class UpdateChannelRestartLocalizationTests
{
    [Theory]
    [InlineData("Settings.UpdateChannel.RestartTitle")]
    [InlineData("Settings.UpdateChannel.RestartMessage")]
    public void RestartDialogIsLocalizedWithoutPlaceholdersOrJargon(string key)
    {
        var pl = Read("pl", IsRestartKey, "update-channel-restart");
        var en = Read("en", IsRestartKey, "update-channel-restart");

        Assert.True(pl.TryGetValue(key, out var polish), $"Missing Polish: {key}");
        Assert.True(en.TryGetValue(key, out var english), $"Missing English: {key}");
        Assert.False(string.IsNullOrWhiteSpace(polish));
        Assert.False(string.IsNullOrWhiteSpace(english));
        Assert.Empty(Placeholders(polish!));
        Assert.Empty(Placeholders(english!));
        foreach (var text in new[] { polish!, english! })
            foreach (var word in new[] { "manifest", "ACF", "branch", "probe", "rejestr", "sygnatura" })
                Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RestartDialogMentionsAutomaticRestartInBothLocales()
    {
        var pl = Read("pl", IsRestartKey, "update-channel-restart");
        var en = Read("en", IsRestartKey, "update-channel-restart");

        Assert.Contains("ponownie", pl["Settings.UpdateChannel.RestartTitle"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("zrobi się to samo", pl["Settings.UpdateChannel.RestartMessage"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("restart", en["Settings.UpdateChannel.RestartMessage"], StringComparison.OrdinalIgnoreCase);
        Assert.Contains("automatically", en["Settings.UpdateChannel.RestartMessage"], StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsRestartKey(string key) =>
        key.StartsWith("Settings.UpdateChannel.Restart", StringComparison.Ordinal);
}
