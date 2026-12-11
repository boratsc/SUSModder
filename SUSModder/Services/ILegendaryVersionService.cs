namespace SUSModder.Services;

// Pomocnik UI dla selektora wersji narzędzia legendary.exe (NIE wersji gry Among Us).
//
// Kontrakt danych i backend żyją w Core: SUSModder.Core.GameIntegration.ILegendaryVersionProvider
// (LegendaryReleaseInfo, LegendaryVersionState, LegendarySwitchResult, LegendaryErrorCodes,
// LegendaryProgressPhases). UI używa tych typów bezpośrednio — nie ma już lustrzanych typów ani adaptera.
//
// Jedyny element specyficzny dla UI to mapowanie kodu fazy z IProgress<string> na klucz lokalizacji PL/EN.
// Kody faz bierzemy z LegendaryProgressPhases (wartości identyczne), nigdy z tekstu do wyświetlenia.

/// <summary>Stabilne kody faz przełączania przesyłane przez IProgress&lt;string&gt; (techniczne, nie do wyświetlania wprost).</summary>
public static class LegendaryPhaseCodes
{
    public const string Downloading = SUSModder.Core.GameIntegration.LegendaryProgressPhases.Download;
    public const string Verifying = SUSModder.Core.GameIntegration.LegendaryProgressPhases.Verify;
    public const string Installing = SUSModder.Core.GameIntegration.LegendaryProgressPhases.Install;

    /// <summary>Klucz lokalizacji PL/EN dla kodu fazy; null = nieznany kod (UI użyje etykiety ogólnej).</summary>
    public static string? MapToKey(string? phaseCode) => phaseCode switch
    {
        Downloading => "Settings.LegendaryVersion.Phases.Downloading",
        Verifying => "Settings.LegendaryVersion.Phases.Verifying",
        Installing => "Settings.LegendaryVersion.Phases.Installing",
        _ => null,
    };
}
