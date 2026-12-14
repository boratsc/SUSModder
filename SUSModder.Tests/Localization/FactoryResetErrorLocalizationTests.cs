using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// Komunikat błędu resetu aplikacji: PL i EN istnieją, mają brak placeholderów
/// (szczegóły błędu trafiają do logu, nie do okna) i nie obiecują, że nic nie zostało usunięte.
/// </summary>
public class FactoryResetErrorLocalizationTests
{
    [Fact]
    public void FactoryResetErrorExistsInBothLocalesWithMatchingPlaceholder()
    {
        var pl = Read("pl", IsFactoryResetErrorKey, "factory-reset-error");
        var en = Read("en", IsFactoryResetErrorKey, "factory-reset-error");

        foreach (var key in new[] { "Tools.FactoryReset.ErrorTitle", "Tools.FactoryReset.ErrorMessage" })
        {
            Assert.True(pl.TryGetValue(key, out var polish), $"Missing Polish: {key}");
            Assert.True(en.TryGetValue(key, out var english), $"Missing English: {key}");
            Assert.False(string.IsNullOrWhiteSpace(polish));
            Assert.False(string.IsNullOrWhiteSpace(english));
        }

        Assert.Empty(Placeholders(pl["Tools.FactoryReset.ErrorTitle"]));
        Assert.Empty(Placeholders(en["Tools.FactoryReset.ErrorTitle"]));
        Assert.Empty(Placeholders(pl["Tools.FactoryReset.ErrorMessage"]));
        Assert.Equal(Placeholders(pl["Tools.FactoryReset.ErrorMessage"]), Placeholders(en["Tools.FactoryReset.ErrorMessage"]));
    }

    [Fact]
    public void FactoryResetErrorDoesNotClaimNothingWasRemovedAndAvoidsJargon()
    {
        var pl = Read("pl", IsFactoryResetErrorKey, "factory-reset-error");
        var en = Read("en", IsFactoryResetErrorKey, "factory-reset-error");

        // Komunikat nie może obiecywać, że nic nie usunięto - reset mógł się przerwać w połowie.
        foreach (var text in new[] { pl["Tools.FactoryReset.ErrorTitle"], pl["Tools.FactoryReset.ErrorMessage"] })
            foreach (var word in new[] { "nic nie zostało", "manifest", "ACF", "branch", "probe", "rejestr", "sygnatura", "dryf" })
                Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);

        foreach (var text in new[] { en["Tools.FactoryReset.ErrorTitle"], en["Tools.FactoryReset.ErrorMessage"] })
            foreach (var word in new[] { "nothing was", "manifest", "ACF", "branch", "probe" })
                Assert.DoesNotContain(word, text, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsFactoryResetErrorKey(string key) =>
        key.StartsWith("Tools.FactoryReset.Error", StringComparison.Ordinal);
}
