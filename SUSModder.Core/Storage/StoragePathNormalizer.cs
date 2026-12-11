namespace SUSModder.Core.Storage;

/// <summary>
/// Normalizacja ścieżek używana przez pomiar i planowanie sprzątania.
/// Kanoniczna ścieżka jest kluczem cache — dzięki temu ten sam katalog
/// (różny zapis, wielka litera, „..”) jest mierzony i liczony tylko raz.
/// </summary>
public static class StoragePathNormalizer
{
    /// <summary>
    /// Zwraca kanoniczną ścieżkę (pełna, bez końcowego separatora) albo pusty string
    /// dla pustej wejściowej ścieżki. Rzuca wyjątek dla ścieżki niepoprawnej.
    /// </summary>
    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        var expanded = Environment.ExpandEnvironmentVariables(path.Trim());
        var full = Path.GetFullPath(expanded);
        return TrimTrailingSeparators(full);
    }

    /// <summary>Jak <see cref="Normalize"/>, ale zwraca null zamiast rzucać wyjątek.</summary>
    public static string? TryNormalize(string? path)
    {
        try
        {
            return Normalize(path);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Czy <paramref name="child"/> leży bezpośrednio wewnątrz <paramref name="parent"/> (ściśle pod nim).</summary>
    public static bool IsSubPath(string? parent, string? child)
    {
        if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(child))
            return false;

        if (string.Equals(parent, child, StringComparison.OrdinalIgnoreCase))
            return false;

        var prefix = parent!.EndsWith(Path.DirectorySeparatorChar) || parent.EndsWith(Path.AltDirectorySeparatorChar)
            ? parent
            : parent + Path.DirectorySeparatorChar;

        return child!.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Czy <paramref name="child"/> to <paramref name="parent"/> albo leży wewnątrz niego.</summary>
    public static bool IsSameOrSubPath(string? parent, string? child)
    {
        if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(child))
            return false;

        if (string.Equals(parent, child, StringComparison.OrdinalIgnoreCase))
            return true;

        return IsSubPath(parent, child);
    }

    private static string TrimTrailingSeparators(string full)
    {
        var root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && full.Length == root!.Length)
            return full;

        if (full.Length <= 2)
            return full;

        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
