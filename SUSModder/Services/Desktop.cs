using System.Diagnostics;
using SUSModder.Core.Diagnostics;
using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace SUSModder.Services;

/// <summary>
/// Wspólne operacje pulpitu: okno główne, otwieranie linków/folderów, restart aplikacji.
/// Wszystkie metody są best-effort — NIGDY nie rzucają i nie pokazują tekstów użytkownikowi.
/// </summary>
public static class Desktop
{
    public static Window? GetMainWindow()
        => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;

    public static bool OpenUrl(string url) => OpenUrl(url, out _);

    /// <summary>Tylko testy: gdy ustawiony, <see cref="OpenUrl(string, out string?)"/> woła go zamiast otwierać przeglądarkę.</summary>
    internal static Func<string, bool>? OpenUrlOverride { get; set; }

    public static bool OpenUrl(string url, out string? errorMessage)
    {
        if (OpenUrlOverride is { } openOverride)
        {
            var opened = openOverride(url);
            errorMessage = opened ? null : "override";
            return opened;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
            errorMessage = null;
            return true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
            AppDiagnostics.Write($"[Desktop] Nie udało się otworzyć URL: {ex.Message}");
            return false;
        }
    }

    public static bool OpenFolder(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            AppDiagnostics.Write($"[Desktop] Nie udało się otworzyć folderu: {ex.Message}");
            return false;
        }
    }

    public static bool RevealInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            return true;
        }
        catch (Exception ex)
        {
            AppDiagnostics.Write($"[Desktop] Nie udało się pokazać pliku w Eksploratorze: {ex.Message}");
            return false;
        }
    }

    /// <summary>Tylko testy: gdy ustawiony, <see cref="RestartApp"/> woła go zamiast uruchamiać proces i kończyć aplikację.</summary>
    internal static Func<bool>? RestartAppOverride { get; set; }

    /// <summary>Uruchamia nową instancję i kończy tę. Gdy start się nie uda, aplikacja zostaje otwarta (zwraca false).</summary>
    public static bool RestartApp()
    {
        // Szew testowy: bez niego Environment.Exit(0) zabiłoby proces testów.
        if (RestartAppOverride is { } restartOverride)
            return restartOverride();

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = Environment.ProcessPath!,
                Arguments = RestartedArg,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppDiagnostics.Write($"[Desktop] Restart aplikacji nie powiódł się: {ex.Message}");
            return false;
        }

        Environment.Exit(0);
        return true;
    }

    /// <summary>Argument nowej instancji po restarcie: czeka na zwolnienie mutexu przez zamykającą się instancję.</summary>
    public const string RestartedArg = "--restarted";
}
