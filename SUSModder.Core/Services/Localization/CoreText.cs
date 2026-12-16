namespace SUSModder.Core.Services.Localization;

/// <summary>
/// Udostępnia lokalizację tekstów dla użytkownika zwracanych z Core (kod statyczny i klasy tworzone przez new()).
/// Ustawiana podczas startu aplikacji z kontenera DI.
/// </summary>
public static class CoreText
{
    private static ILocalizationService? _loc;

    public static void SetDefault(ILocalizationService loc)
    {
        _loc = loc ?? throw new ArgumentNullException(nameof(loc));
    }

    /// <summary>Przeznaczone wyłącznie dla testów jednostkowych.</summary>
    internal static void ResetForTests() => _loc = null;

    // Bez serwisu (testy Core) zwraca klucz, więc testy sprawdzają klucz, a nie polską treść.
    public static string Get(string key) => _loc?.Get(key) ?? key;

    public static string GetFormatted(string key, params object[] args) =>
        _loc?.GetFormatted(key, args) ?? (args.Length == 0 ? key : key + "|" + string.Join("|", args));
}
