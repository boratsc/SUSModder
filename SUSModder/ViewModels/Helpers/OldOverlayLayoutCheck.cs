using System;
using System.IO;
using System.Threading.Tasks;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Services.Localization;

namespace SUSModder.ViewModels.Helpers;

/// <summary>
/// Wykrywa jeden znany układ plików moda: błędną instalację ze starej wersji aplikacji,
/// w której pliki startowe moda („loader”) trafiły dwa poziomy pod <c>Among Us.exe</c>
/// (podkatalog <c>BepInEx\x64</c>) zamiast leżeć obok pliku gry. Gra takiego moda nie widzi,
/// więc uruchamia się bez niego.
/// </summary>
/// <remarks>
/// Sprawdza wyłącznie istnienie czterech stałych ścieżek — bez chodzenia po drzewie katalogów,
/// bez zapisu, bez przenoszenia i bez usuwania czegokolwiek. Instalacje sprawne nie są zgłaszane:
/// jeśli loader leży tam gdzie trzeba (obok <c>Among Us.exe</c>), pozostałości w
/// <c>BepInEx\x64</c> są ignorowane. Nazwy plików i ścieżki nigdy nie trafiają do tekstu
/// dla użytkownika — patrz <see cref="BuildWarning"/>.
/// </remarks>
public static class OldOverlayLayoutCheck
{
    /// <summary>Układ katalogu gry na Epic: pliki bywają o poziom głębiej, w podkatalogu AmongUs.</summary>
    private const string EpicGameSubdirectory = "AmongUs";

    /// <summary>
    /// true = znaleziony dokładnie ten błędny układ. <paramref name="fileExists"/> i
    /// <paramref name="directoryExists"/> pozwalają testom podstawić wirtualny dysk.
    /// </summary>
    public static bool IsDetected(
        string? installPath,
        Func<string, bool> fileExists,
        Func<string, bool> directoryExists)
    {
        if (string.IsNullOrWhiteSpace(installPath))
            return false;

        // Steam: pliki gry w katalogu moda. Epic: ten sam katalog poziom niżej, w podkatalogu AmongUs.
        return IsDetectedIn(installPath, fileExists, directoryExists) ||
               IsDetectedIn(Path.Combine(installPath, EpicGameSubdirectory), fileExists, directoryExists);
    }

    private static bool IsDetectedIn(
        string gameDirectory,
        Func<string, bool> fileExists,
        Func<string, bool> directoryExists)
    {
        // Bez pliku gry to nie katalog gry — nie zgadujemy.
        if (!fileExists(Path.Combine(gameDirectory, AmongUsPathDiscovery.GameExeName)))
            return false;

        // Sprawna instalacja: loader leży obok gry. Nawet przy pozostałościach niżej nie ostrzegamy.
        if (fileExists(Path.Combine(gameDirectory, "winhttp.dll")))
            return false;

        var misplaced = Path.Combine(gameDirectory, "BepInEx", "x64");
        return fileExists(Path.Combine(misplaced, "winhttp.dll")) &&
               directoryExists(Path.Combine(misplaced, "BepInEx"));
    }

    /// <summary>
    /// Buduje tytuł, treść i oba przyciski ostrzeżenia. Wszystko z lokalizacji.
    /// Treść jedynie oznajmia fakt: pliki moda są źle wypakowane i mod trzeba przeinstalować.
    /// Bez instrukcji — żadnych numerowanych kroków, żadnego kopiowania, usuwania ani wskazywania
    /// przycisków w menu — i bez obietnic co do skutku przeinstalowania. Wybór pozostaje przy
    /// użytkowniku: uruchomić mimo to albo anulować.
    /// </summary>
    public static OldOverlayLayoutWarning BuildWarning(ILocalizationService loc, string modName)
    {
        ArgumentNullException.ThrowIfNull(loc);

        return new OldOverlayLayoutWarning(
            loc.Get("Dialogs.OldModLayout.Title"),
            loc.GetFormatted("Dialogs.OldModLayout.Summary", modName),
            loc.Get("Dialogs.OldModLayout.LaunchWithoutMod"),
            loc.Get("Dialogs.OldModLayout.ReinstallFirst"));
    }

    /// <summary>
    /// Kolejność decyzji przed startem gry: przy sprawnym układzie plików od razu
    /// <paramref name="proceed"/>, przy wadzie najpierw ostrzeżenie i decyzja użytkownika.
    /// <paramref name="proceed"/> to dalsza część uruchamiania (UI „busy”, zapisy konfiguracji,
    /// start gry) — wywołujemy ją wyłącznie gdy nie ma wady albo użytkownik na to pozwolił.
    /// Odmowa, anulowanie i zamknięcie okna = żadnego zapisu i żadnego startu.
    /// </summary>
    public static async Task GuardLaunchAsync(
        string? installPath,
        string modName,
        ILocalizationService loc,
        Func<string, bool> fileExists,
        Func<string, bool> directoryExists,
        Func<OldOverlayLayoutWarning, Task<bool>> confirm,
        Func<Task> proceed)
    {
        ArgumentNullException.ThrowIfNull(loc);
        ArgumentNullException.ThrowIfNull(confirm);
        ArgumentNullException.ThrowIfNull(proceed);

        if (!IsDetected(installPath, fileExists, directoryExists))
        {
            await proceed();
            return;
        }

        if (await confirm(BuildWarning(loc, modName)))
            await proceed();
    }
}

/// <summary>Gotowy komunikat ostrzeżenia (tytuł, treść, przyciski) — wszystko z lokalizacji.</summary>
public sealed record OldOverlayLayoutWarning(
    string Title,
    string Message,
    string LaunchWithoutMod,
    string ReinstallFirst);
