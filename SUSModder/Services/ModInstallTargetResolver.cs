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
    /// <paramref name="modConfig"/> musi mieć zachowane <c>InstallPath</c> — inaczej cel liczony jest
    /// z katalogu domyślnego i nie zgadza się z faktyczną instalacją moda.
    /// </summary>
    internal static string Resolve(string platform, ModConfiguration modConfig)
    {
        if (string.Equals(platform, "epic", StringComparison.OrdinalIgnoreCase))
            return Path.GetDirectoryName(EpicInstallPathResolver.GetExpectedGameExePath(
                EpicInstallPathResolver.GetBaseInstallDirectory(
                    modConfig.InstallPath, PathSettings.ModsInstallPath, modConfig.ModName)))!;

        return ModManager.ResolveDefaultInstallDirectory(modConfig.ModName);
    }
}
