using SUSModder.Core.Services.Localization;

namespace SUSModder.Services.Localization;

/// <summary>
/// Stosuje zapisany, obsługiwany język do już utworzonego singletonu lokalizacji przy starcie.
/// Singleton mógł zostać rozwiązkowany wcześniej (np. przez splash) i wczytać ustawienia przed
/// inicjalizacją bazy, więc widzi pusty język. Pusty/nieobsługiwany kod zostawia PL (fallback).
/// </summary>
internal static class StartupCultureApplier
{
    internal static void ApplySavedCulture(ILocalizationService localization, string? savedLanguage)
    {
        if (string.IsNullOrEmpty(savedLanguage))
            return;

        if (localization.IsCultureAvailable(savedLanguage))
        {
            localization.ChangeCulture(savedLanguage);
        }
    }
}
