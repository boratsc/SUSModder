using System;
using System.IO;
using SUSModder.Core.Configuration;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Utilities;

namespace SUSModder.Services;

/// <summary>
/// Jedno miejsce liczące folder moda, który ma być zastąpiony nową wersją. Musi to być dokładnie ten sam
/// katalog, który policzą instalatory (EpicVersionManager i ModManager liczą go osobno, ze swojego stanu),
/// bo transakcja (ModInstallTransaction) zabezpiecza tylko ten wskazany tutaj.
/// Dwa wzory = rozjazd ścieżek = kasowanie folderu innej instalacji (SUS-20, SUS-58).
/// </summary>
internal static class ModInstallTargetResolver
{
    /// <summary>
    /// Zamienia zapis ustawień na kanoniczną platformę (<c>steam</c>/<c>epic</c>) albo <c>null</c>,
    /// gdy wartość jest pusta, ma wyjątek albo cokolwiek innego niż te dwie nazwy. Spacje wokół
    /// poprawnej wartości są tolerowane (ustawienia zapisane ręcznie), ale wynik jest zawsze normalizowany,
    /// więc dalsze gałęzie widzą tylko <c>steam</c>/<c>epic</c> — nigdy surową wartość.
    /// Jedno miejsce walidacji przed aktualizacją i zmianą wersji, żeby nieznany tryb nie wybrał
    /// Steam po cichu (SUS-44).
    /// </summary>
    internal static string? TryNormalizePlatform(string? raw)
    {
        if (raw == null) return null;
        var trimmed = raw.Trim();
        if (trimmed.Equals("steam", StringComparison.OrdinalIgnoreCase)) return "steam";
        if (trimmed.Equals("epic", StringComparison.OrdinalIgnoreCase)) return "epic";
        return null;
    }

    internal static string ReadPlatform(Func<string?> loadRawMode) => TryNormalizePlatform(loadRawMode())
        ?? throw new InvalidOperationException("Platform mode is missing or unknown.");

    /// <summary>
    /// <paramref name="modConfig"/> musi mieć zachowane <c>InstallPath</c> — inaczej cel liczony jest
    /// z katalogu domyślnego i nie zgadza się z faktyczną instalacją moda.
    /// </summary>
    internal static string Resolve(string? platform, ModConfiguration modConfig)
    {
        if (platform is not null && platform.Equals("epic", StringComparison.OrdinalIgnoreCase))
            return Path.GetDirectoryName(EpicInstallPathResolver.GetExpectedGameExePath(
                EpicInstallPathResolver.GetBaseInstallDirectory(
                    modConfig.InstallPath, PathSettings.ModsInstallPath, modConfig.ModName)))!;

        // Jawna gałąź Steam: nieznana wartość nie może po cichu trafić do instalacji Steam (SUS-44).
        if (platform is not null && platform.Equals("steam", StringComparison.OrdinalIgnoreCase))
            return ModManager.ResolveDefaultInstallDirectory(modConfig.ModName);

        throw new InvalidOperationException("Platform mode is missing or unknown.");
    }
}
