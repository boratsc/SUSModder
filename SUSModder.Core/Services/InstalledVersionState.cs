using System;
using System.Threading.Tasks;
using SUSModder.Core.Diagnostics;

namespace SUSModder.Core.Services;

/// <summary>
/// Zapis stanu zainstalowanej wersji (wersja, przypięcie, beta) w mapie instalacji moda.
/// </summary>
public static class InstalledVersionState
{
    /// <summary>
    /// Zapisuje stan i sprawdza go ponownym odczytem mapy. False, gdy mapy brak, zapis się nie udał
    /// albo odczyt nie zgadza się z zapisem - wywołujący w transakcji ma wtedy nie zgłaszać sukcesu.
    /// </summary>
    public static async Task<bool> PersistAndVerifyAsync(
        string installPath,
        string? installedVersion,
        bool disableAutoUpdatePrompt,
        string? pinnedInstallVersion,
        bool installedIsBeta,
        IDiagnosticsOutput? log = null)
    {
        var expectedPin = disableAutoUpdatePrompt ? pinnedInstallVersion : null;
        try
        {
            await InstallationMapManager.UpdateInstallationMapAsync(installPath, installMap =>
            {
                if (installMap.FullMod == null)
                    return false;

                if (!string.IsNullOrWhiteSpace(installedVersion))
                    installMap.FullMod.ModVersion = installedVersion;

                installMap.FullMod.DisableAutoUpdatePrompt = disableAutoUpdatePrompt;
                installMap.FullMod.PinnedInstallVersion = expectedPin;
                installMap.FullMod.AutoUpdateEnabled = !disableAutoUpdatePrompt;
                installMap.FullMod.IsBeta = installedIsBeta;
                installMap.FullMod.LastUpdated = DateTime.Now;
                return true;
            });

            var saved = (await InstallationMapManager.LoadInstallationMapAsync(installPath))?.FullMod;
            var ok = saved != null
                && saved.DisableAutoUpdatePrompt == disableAutoUpdatePrompt
                && saved.PinnedInstallVersion == expectedPin
                && saved.IsBeta == installedIsBeta
                && (string.IsNullOrWhiteSpace(installedVersion) || saved.ModVersion == installedVersion);
            if (!ok)
                log?.Write($"[InstalledVersionState] Stan wersji nie został zapisany w mapie: {installPath}");
            return ok;
        }
        catch (Exception ex)
        {
            log?.Write($"[InstalledVersionState] Nie udało się zapisać stanu wersji ({installPath}): {ex.Message}");
            return false;
        }
    }
}
