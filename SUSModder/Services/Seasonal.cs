using System;

namespace SUSModder.Services;

/// <summary>Sezonowe dodatki wyglądu (SUS-79).</summary>
public static class Seasonal
{
    /// <summary>Okno świąteczne: 21.12 - 01.01 włącznie.</summary>
    public static bool IsChristmas(DateTime date) =>
        (date.Month == 12 && date.Day >= 21) || (date.Month == 1 && date.Day == 1);

    // shortcut: liczone raz na odczyt z daty lokalnej; aplikacja otwarta przez północ 21.12 lub 02.01
    // zmieni wygląd dopiero po restarcie.
    // SUSMODDER_XMAS=1 wymusza tryb świąteczny poza oknem (podgląd i testy ręczne).
    public static bool IsChristmasNow =>
        IsChristmas(DateTime.Now) || Environment.GetEnvironmentVariable("SUSMODDER_XMAS") == "1";
}
