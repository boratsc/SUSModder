using Xunit;

namespace SUSModder.Tests.Localization;

// SUS-93: GetFormatted używa pozycyjnego string.Format, więc nazwany placeholder ({platform}) trafiał do UI dosłownie.
public sealed class NamedPlaceholderTests
{
    // Klucze formatowane przez .Replace("{nazwa}", ...), nie przez GetFormatted.
    private static readonly HashSet<string> ReplaceFormattedKeys = ["Changelog.VersionDate"];

    [Theory]
    [InlineData("pl")]
    [InlineData("en")]
    public void Translations_UseOnlyPositionalPlaceholders(string locale)
    {
        var offenders = LocalizationTestHelpers.Read(locale, _ => false, "named-placeholder")
            .Where(kv => !ReplaceFormattedKeys.Contains(kv.Key))
            .Where(kv => LocalizationTestHelpers.Placeholders(kv.Value).Any(p => !p.All(char.IsDigit)))
            .Select(kv => $"{kv.Key}: {kv.Value}")
            .ToList();

        Assert.True(offenders.Count == 0, "Nazwane placeholdery nie działają z GetFormatted:\n" + string.Join("\n", offenders));
    }
}
