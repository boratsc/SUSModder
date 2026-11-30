using SUSModder.Services.Localization;
using SUSModder.ViewModels;

namespace SUSModder.Tests.Support;

/// <summary>
/// Ustawia lokalizację etykiet wiersza zestawu (<see cref="ModInstanceItem"/>) na czas testu. Każde użycie
/// zostawia własny serwis, więc żaden test nie zależy od języka ustawionego wcześniej przez inny.
/// </summary>
internal static class ItemLabels
{
    public static void Initialize(LocalizationService localization, string culture = "pl")
    {
        localization.ChangeCulture(culture);
        ModInstanceItem.InitializeLocalization(localization);
    }
}