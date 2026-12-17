using System.Text.Json;
using System.Text.RegularExpressions;
using SUSModder.Services.Localization;
using Xunit;

namespace SUSModder.Tests.Localization;

internal static class LocalizationTestHelpers
{
    internal static string[] Placeholders(string value) =>
        Regex.Matches(value, @"\{([A-Za-z0-9_]+)(?:[},:])")
            .Select(match => match.Groups[1].Value).Distinct().Order().ToArray();

    // Loader (System.Text.Json do słownika) zachowuje tylko ostatnią z powtórzonych sekcji i po cichu gubi resztę kluczy,
    // a Flatten w testach je scala, więc duplikat trzeba wykryć osobno.
    internal static void AssertNoDuplicateJsonProperties(string locale)
    {
        using var stream = typeof(LocalizationService).Assembly.GetManifestResourceStream($"SUSModder.Localization.{locale}.json");
        Assert.NotNull(stream);
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
    }

    internal static Dictionary<string, string> Read(string locale, Func<string, bool> isKey, string category)
    {
        var assembly = typeof(LocalizationService).Assembly;
        using var stream = assembly.GetManifestResourceStream($"SUSModder.Localization.{locale}.json");
        Assert.NotNull(stream);
        using var document = JsonDocument.Parse(stream);
        var result = new Dictionary<string, string>();
        Flatten(document.RootElement, string.Empty, result, isKey, category);
        return result;
    }

    private static void Flatten(JsonElement element, string prefix, Dictionary<string, string> result, Func<string, bool> isKey, string category)
    {
        foreach (var property in element.EnumerateObject())
        {
            var key = prefix.Length == 0 ? property.Name : prefix + "." + property.Name;
            if (property.Value.ValueKind == JsonValueKind.Object)
                Flatten(property.Value, key, result, isKey, category);
            else if (property.Value.ValueKind == JsonValueKind.String)
            {
                if (result.ContainsKey(key) && isKey(key))
                    Assert.Fail($"Duplicate {category} translation: {key}");
                // Legacy resources contain unrelated duplicates; retain the runtime's last-value semantics.
                result[key] = property.Value.GetString()!;
            }
        }
    }
}
