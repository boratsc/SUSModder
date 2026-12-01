using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SUSModder.Core.GameIntegration;

/// <summary>
/// Wskazuje katalog rozpakowanego archiwum moda, którego ZAWARTOŚĆ musi trafić bezpośrednio
/// obok <c>Among Us.exe</c> (stamtąd loader czytają gra i doorstop).
/// </summary>
/// <remarks>
/// Nazwa folderu nie dowodzi układu: archiwum CDN ToU Mira 1.7.9-beta2 ma katalog
/// <c>BepInEx/x64/</c>, w którym leży prawdziwy overlay (<c>winhttp.dll</c>,
/// <c>doorstop_config.ini</c>, <c>dotnet/</c>, <c>BepInEx/</c>). Poprzednia reguła
/// „istnieje BepInEx ⇒ katalog główny jest overlayem" kopiowała wtedy wrapper zamiast
/// payloadu i loader lądował dwa poziomy pod plikiem wykonywalnym gry.
/// Decydują więc markery loadera: katalog zawiera <c>BepInEx</c> oraz doorstop/winhttp.
/// Archiwa bez markerów (np. tylko <c>BepInEx/plugins</c>) dostają dawne reguły, więc
/// istniejące formaty nie zmieniają zachowania. Reguły dawne RÓŻNIŁY się między wywołującymi
/// i są zachowane osobno: <see cref="ResolveSourcePath"/> (ModManager, EpicVersionManager) bierze
/// pierwszy podkatalog nawet gdy jest ich wiele, a <see cref="ResolveSourcePathStrict"/>
/// (EpicModInstaller) układy wieloznaczne odrzuca. Dzięki temu poprawka nie zamienia
/// dotychczas działających archiwów w błąd instalacji.
/// </remarks>
public static class ModOverlayLayout
{
    // Głębiej niż "BepInEx/x64" albo "wrapper/BepInEx/x64"; podnieść przy nowym układzie archiwum.
    private const int MaxSearchDepth = 4;

    /// <summary>
    /// Wariant ModManager / EpicVersionManager. Bez markerów loadera: katalog z <c>BepInEx</c>,
    /// a inaczej pierwszy podkatalog — także gdy podkatalogów jest wiele (dawna reguła).
    /// </summary>
    /// <returns>Katalog do skopiowania lub <c>null</c>, gdy archiwum nie zawiera plików moda.</returns>
    public static string? ResolveSourcePath(string tempExtractPath) =>
        Resolve(tempExtractPath, rejectAmbiguousLayout: false);

    /// <summary>
    /// Wariant EpicModInstaller (instancje modpacków). Bez markerów loadera tylko układ
    /// jednoznaczny: pojedynczy wrapper albo pliki w korzeniu. Wiele podkatalogów bez plików
    /// w korzeniu to błąd, a nie zgadywanie pierwszego katalogu (dawna reguła tego wywołania).
    /// </summary>
    public static string? ResolveSourcePathStrict(string tempExtractPath) =>
        Resolve(tempExtractPath, rejectAmbiguousLayout: true);

    private static string? Resolve(string tempExtractPath, bool rejectAmbiguousLayout)
    {
        if (string.IsNullOrWhiteSpace(tempExtractPath) || !Directory.Exists(tempExtractPath))
            return null;

        var root = Path.GetFullPath(tempExtractPath);

        // Układ klasyczny: overlay leży w katalogu głównym archiwum.
        if (IsOverlayRoot(root))
            return root;

        // Overlay zagnieżdzony w wrapperze (nazwa dowolna: "BepInEx/x64", "TouMira-x64-...").
        var nested = FindOverlayRoot(root);
        if (nested != null)
            return nested;

        // Archiwum bez markerów loadera — dokładnie dawne reguły danego wywołującego.
        if (Directory.Exists(Path.Combine(root, "BepInEx")))
            return root;

        var subDirs = GetChildDirectories(root);

        if (!rejectAmbiguousLayout)
            return subDirs.Count > 0 ? subDirs[0] : null;

        if (subDirs.Count == 1)
            return subDirs[0];

        return HasFiles(root) ? root : null;
    }

    private static string? FindOverlayRoot(string root)
    {
        var queue = new Queue<(string Directory, int Depth)>();
        queue.Enqueue((root, 0));

        while (queue.Count > 0)
        {
            var (current, depth) = queue.Dequeue();
            if (depth >= MaxSearchDepth)
                continue;

            foreach (var child in GetChildDirectories(current))
            {
                if (IsOverlayRoot(child))
                    return child;

                queue.Enqueue((child, depth + 1));
            }
        }

        return null;
    }

    private static bool IsOverlayRoot(string directory) =>
        Directory.Exists(Path.Combine(directory, "BepInEx")) &&
        (File.Exists(Path.Combine(directory, "doorstop_config.ini")) ||
         File.Exists(Path.Combine(directory, "winhttp.dll")));

    /// <summary>
    /// Podkatalogi w ustalonej kolejności. Punkty ponownej analizy są pomijane, aby przeszukanie
    /// nigdy nie wyszło poza katalog tymczasowej ekstrakcji.
    /// </summary>
    private static IReadOnlyList<string> GetChildDirectories(string directory)
    {
        string[] entries;
        try
        {
            entries = Directory.GetDirectories(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Array.Empty<string>();
        }

        return entries
            .Where(entry => !IsReparsePoint(entry))
            // shortcut: "pierwszy katalog" liczony po kolejności alfabetycznej, a nie po kolejności
            // zwracanej przez system plików; przewidywalne i zgodne z NTFS, zmienić tylko razem z testami.
            .OrderBy(entry => entry, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsReparsePoint(string directory)
    {
        try
        {
            return File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private static bool HasFiles(string directory)
    {
        try
        {
            return Directory.EnumerateFiles(directory).Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
