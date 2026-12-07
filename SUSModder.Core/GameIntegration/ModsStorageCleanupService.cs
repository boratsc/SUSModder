using SUSModder.Core.Utilities;

namespace SUSModder.Core.GameIntegration;

/// <summary>
/// Usuwa zbędne pliki cache vanilla (7z z gotowym extracted) oraz katalogi <c>temp/</c>
/// z pobranymi, niewypakowanymi archiwami modów — te pliki są małe i zawsze można je pobrać ponownie.
/// </summary>
public static class ModsStorageCleanupService
{
    /// <summary>
    /// Usuwa katalog roboczy instalacji (mod.zip / extractMod). Bezpieczne po zakończeniu lub przerwaniu instalacji.
    /// </summary>
    public static bool TryDeleteInstallTempDirectory(string tempDirectory, Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(tempDirectory) || !Directory.Exists(tempDirectory))
            return false;

        try
        {
            FileSystemUtilities.ClearReadOnlyAttributesRecursive(tempDirectory);
            Directory.Delete(tempDirectory, recursive: true);
            log?.Invoke($"[Cleanup] Usunięto katalog temp: {tempDirectory}");
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[Cleanup] Nie udało się usunąć temp {tempDirectory}: {ex.Message}");
            return false;
        }
    }
}
