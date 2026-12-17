using System.Text.Json;

namespace SUSModder.Core.Tests.Support;

/// <summary>
/// Czyta prawdziwe zasoby lokalizacji aplikacji (SUSModder/Localization/*.json) w testach, żeby
/// sprawdzać teksty widoczne dla użytkownika, a nie kopię w kodzie testu. Nic nie dotyka %APPDATA%,
/// sieci ani bazy – tylko plik repozytorium.
/// </summary>
public static class LocalizedValues
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, JsonElement> Roots = new();
    private static string? _localizationDirectory;

    /// <summary>Zwraca tekst dla kultury i klucza z kropkami (np. <c>DatabaseUpdate.Failed</c>).</summary>
    public static string Get(string culture, string key)
    {
        lock (Gate)
        {
            if (!Roots.TryGetValue(culture, out var root))
            {
                var path = Path.Combine(LocalizationDirectory(), culture + ".json");
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                root = document.RootElement.Clone();
                Roots[culture] = root;
            }

            var current = root;
            foreach (var part in key.Split('.'))
                current = current.GetProperty(part);
            return current.GetString() ?? string.Empty;
        }
    }

    /// <summary>Wszystkie klucze liści drzewa (kropki), do porównania kompletności PL/EN.</summary>
    public static IReadOnlyList<string> Keys(string culture)
    {
        var keys = new List<string>();
        Collect(ReadRoot(culture), prefix: null, keys);
        keys.Sort(StringComparer.Ordinal);
        return keys;
    }

    private static void Collect(JsonElement element, string? prefix, List<string> keys)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                var name = prefix == null ? property.Name : prefix + "." + property.Name;
                if (property.Value.ValueKind == JsonValueKind.Object)
                    Collect(property.Value, name, keys);
                else
                    keys.Add(name);
            }
        }
        else if (prefix != null)
        {
            keys.Add(prefix);
        }
    }

    private static JsonElement ReadRoot(string culture)
    {
        lock (Gate)
        {
            if (!Roots.TryGetValue(culture, out var root))
            {
                using var document = JsonDocument.Parse(
                    File.ReadAllText(Path.Combine(LocalizationDirectory(), culture + ".json")));
                root = document.RootElement.Clone();
                Roots[culture] = root;
            }

            return root;
        }
    }

    private static string LocalizationDirectory()
    {
        lock (Gate)
        {
            if (_localizationDirectory != null)
                return _localizationDirectory;

            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                var candidate = Path.Combine(directory.FullName, "SUSModder", "Localization");
                if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "pl.json")))
                    return _localizationDirectory = candidate;
                directory = directory.Parent;
            }

            throw new InvalidOperationException("Nie znaleziono katalogu SUSModder/Localization.");
        }
    }
}
