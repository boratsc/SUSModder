using System.Text.Json;
using SUSModder.Core.Models;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.GameIntegration;

public sealed class VanillaCacheService
{
    public const string CacheMarkerFileName = ".vanilla-cache.json";

    public static string GetVanillaRoot(string modsInstallPath) =>
        Path.Combine(modsInstallPath, "Among Us - Vanilla");

    public static string GetExtractedPath(string vanillaRoot, string storageVersion) =>
        Path.Combine(vanillaRoot, "extracted", storageVersion);

    public static string GetArchivePath(string vanillaRoot, string storageVersion) =>
        Path.Combine(vanillaRoot, $"{storageVersion}.7z");

    /// <summary>
    /// Unikalny katalog roboczy producenta cache — na tym samym woluminie co <c>extracted/</c>,
    /// więc publikacja to atomowe przeniesienie katalogu bez kopiowania.
    /// </summary>
    public static string GetStagingPath(string vanillaRoot, string storageVersion) =>
        Path.Combine(
            Path.GetDirectoryName(GetExtractedPath(vanillaRoot, storageVersion))!,
            $".staging-{storageVersion}-{Guid.NewGuid():N}");

    /// <summary>
    /// Katalog z kompletną strukturą gry i bez markera to poprawny cache legacy (starsze wersje
    /// markera nie zapisywały). Porzucony staging nigdy tu nie trafia — ma wyłącznie nazwę
    /// <c>.staging-*</c> i nie jest udostępniany jako cache.
    /// </summary>
    public bool IsValidExtractedCache(string extractedPath, string? expectedManifestId = null)
    {
        if (!Directory.Exists(extractedPath))
            return false;

        var exePath = Path.Combine(extractedPath, "Among Us.exe");
        var dataPath = Path.Combine(extractedPath, "Among Us_Data");
        if (!File.Exists(exePath) || !Directory.Exists(dataPath))
            return false;

        var markerPath = Path.Combine(extractedPath, CacheMarkerFileName);
        if (!File.Exists(markerPath))
            return true;

        try
        {
            var json = File.ReadAllText(markerPath);
            var marker = JsonSerializer.Deserialize<VanillaCacheMarker>(json);
            if (marker is null)
                return false;

            if (!string.IsNullOrWhiteSpace(expectedManifestId)
                && !string.IsNullOrWhiteSpace(marker.ManifestId)
                && !string.Equals(marker.ManifestId, expectedManifestId, StringComparison.Ordinal))
            {
                return false;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public void WriteMarker(
        string extractedPath,
        string amongVersion,
        string storageVersion,
        VanillaAcquireSource source,
        string? manifestId = null,
        string? buildId = null)
    {
        Directory.CreateDirectory(extractedPath);
        var marker = new VanillaCacheMarker
        {
            AmongVersion = amongVersion,
            StorageVersion = storageVersion,
            ManifestId = manifestId,
            BuildId = buildId,
            Source = source.ToString(),
            FetchedAt = DateTimeOffset.UtcNow
        };

        var json = JsonSerializer.Serialize(marker, JsonPresets.Indented);
        File.WriteAllText(Path.Combine(extractedPath, CacheMarkerFileName), json);
    }

    public void CopyExtractedToTarget(string extractedPath, string targetDirectory)
    {
        if (File.Exists(targetDirectory)
            || (Directory.Exists(targetDirectory) && Directory.EnumerateFileSystemEntries(targetDirectory).Any()))
            throw new IOException("Katalog docelowy nie jest pusty lub jest plikiem.");

        Directory.CreateDirectory(targetDirectory);
        CopyDirectory(extractedPath, targetDirectory);
    }

    /// <summary>
    /// Usuwa archiwum 7z, gdy poprawny cache w <c>extracted/</c> już istnieje — nie trzymamy obu kopii.
    /// </summary>
    public bool TryDeleteArchiveWhenExtractedCacheValid(
        string vanillaRoot,
        string storageVersion,
        Action<string>? log = null)
    {
        var extractedPath = GetExtractedPath(vanillaRoot, storageVersion);
        if (!IsValidExtractedCache(extractedPath)
            || !File.Exists(Path.Combine(extractedPath, CacheMarkerFileName)))
            return false;

        var archivePath = GetArchivePath(vanillaRoot, storageVersion);
        if (!File.Exists(archivePath))
            return false;

        try
        {
            File.Delete(archivePath);
            log?.Invoke($"[Vanilla] Usunięto archiwum 7z (używany cache extracted): {archivePath}");
            return true;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[Vanilla] Nie udało się usunąć archiwum 7z: {ex.Message}");
            return false;
        }
    }

    /// <summary>Tworzy prywatny katalog stagingu producenta (waliduje granicę katalogu cache).</summary>
    public string CreateStaging(string vanillaRoot, string storageVersion)
    {
        var extractedParent = Path.GetDirectoryName(GetExtractedPath(vanillaRoot, storageVersion))!;
        Directory.CreateDirectory(extractedParent);
        if (FileSystemUtilities.IsReparsePoint(extractedParent) || HasReparsePointInAncestors(extractedParent))
            throw new IOException("Katalog cache vanilla jest dowiązaniem lub nie można go sprawdzić.");

        var stagingPath = GetStagingPath(vanillaRoot, storageVersion);
        Directory.CreateDirectory(stagingPath).CreateSubdirectory("payload");
        return stagingPath;
    }

    /// <summary>
    /// Publikuje ukończony staging jako cache: walidacja payloadu, marker, potem przeniesienie do
    /// nieistniejącego celu. Niekompletny payload nie jest publikowany. Istniejący (także
    /// niepoprawny) cel nie jest nadpisywany ani usuwany. Zwraca false przy przegranej wyścigu;
    /// wywołujący waliduje wtedy istniejący cel. Staging nie jest automatycznie usuwany (brak dowodu własności).
    /// </summary>
    public bool TryPublishStaging(
        string stagingPath,
        string extractedPath,
        string amongVersion,
        string storageVersion,
        VanillaAcquireSource source,
        string? manifestId,
        string? buildId,
        Action<string>? log = null)
    {
        var payloadPath = Path.Combine(stagingPath, "payload");

        // Odrzucenie dowiązań ogranicza ryzyko zapisu poza cache; podmiana po kontroli nadal jest możliwa.
        if (FileSystemUtilities.IsReparsePoint(payloadPath) || HasReparsePointInAncestors(payloadPath)
            || FileSystemUtilities.IsReparsePoint(extractedPath) || HasReparsePointInAncestors(extractedPath))
            throw new IOException("Ścieżka cache jest dowiązaniem lub nie można jej bezpiecznie sprawdzić.");

        // Struktura gry jest sprawdzana osobno: przed zapisem markera walidacja markerless to jedyny wykrywacz niekompletnego payloadu.
        if (!File.Exists(Path.Combine(payloadPath, "Among Us.exe"))
            || !Directory.Exists(Path.Combine(payloadPath, "Among Us_Data")))
        {
            log?.Invoke("[Vanilla] Nie publikuję niekompletnego payloadu stagingu.");
            return false;
        }

        WriteMarker(payloadPath, amongVersion, storageVersion, source, manifestId, buildId);
        if (!IsValidExtractedCache(payloadPath, manifestId))
        {
            log?.Invoke("[Vanilla] Marker stagingu nie przeszedł walidacji — publikacja wstrzymana.");
            return false;
        }

        var parent = Path.GetDirectoryName(extractedPath)!;
        try
        {
            Directory.CreateDirectory(parent);
        }
        catch (Exception ex)
        {
            log?.Invoke($"[Vanilla] Nie można utworzyć katalogu cache: {ex.Message}");
            return false;
        }

        // Bez warunku wstępnego i bez nadpisywania: Move do istniejącego celu zawsze kończy się błędem.
        if (Directory.Exists(extractedPath) || File.Exists(extractedPath))
            return false;

        try
        {
            Directory.Move(payloadPath, extractedPath);
            return true;
        }
        catch (Exception) when (Directory.Exists(extractedPath) || File.Exists(extractedPath))
        {
            return false;
        }
        catch (Exception ex)
        {
            log?.Invoke($"[Vanilla] Publikacja cache nie powiodła się: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Nie usuwa katalogu stagingu: sama nazwa <c>.staging-*</c> nie jest dowodem własności —
    /// dowolny katalog (także obcy lub z odzyskiwalnymi danymi) mógł powstać pod tą ścieżką.
    /// Porzucony staging zostaje na dysku do ręcznego sprawdzenia; nie jest udostępniany jako cache.
    /// </summary>
    public void TryDeleteOwnStaging(string stagingPath, Action<string>? log = null)
    {
        if (!Directory.Exists(stagingPath))
            return;

        log?.Invoke($"[Vanilla] Porzucony staging pozostawiony do sprawdzenia (brak dowodu własności): {stagingPath}");
    }

    public static void CopyDirectory(string sourceDir, string destDir)
    {
        // shortcut: kontrola atrybutu nie blokuje podmiany ścieżki; bezpieczne uchwyty są wymagane dla ochrony przed wyścigiem.
        if (SUSModder.Core.Utilities.FileSystemUtilities.IsReparsePoint(sourceDir) ||
            SUSModder.Core.Utilities.FileSystemUtilities.IsReparsePoint(destDir) ||
            HasReparsePointInAncestors(sourceDir) ||
            HasReparsePointInAncestors(destDir))
            throw new IOException("Katalog kopiowania jest dowiązaniem lub nie można go sprawdzić.");
        Directory.CreateDirectory(destDir);

        foreach (var file in Directory.GetFiles(sourceDir))
        {
            if (string.Equals(Path.GetFileName(file), CacheMarkerFileName, StringComparison.Ordinal))
                continue;

            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: false);
        }

        foreach (var dir in Directory.GetDirectories(sourceDir))
            CopyDirectory(dir, Path.Combine(destDir, Path.GetFileName(dir)));
    }

    private static bool HasReparsePointInAncestors(string path)
    {
        try
        {
            var current = Path.GetDirectoryName(Path.GetFullPath(path));
            while (!string.IsNullOrEmpty(current))
            {
                if (SUSModder.Core.Utilities.FileSystemUtilities.IsReparsePoint(current))
                    return true;
                var parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    break;
                current = parent;
            }
        }
        catch
        {
            return true;
        }

        return false;
    }

    private sealed class VanillaCacheMarker
    {
        public string AmongVersion { get; set; } = string.Empty;
        public string StorageVersion { get; set; } = string.Empty;
        public string? ManifestId { get; set; }
        public string? BuildId { get; set; }
        public string Source { get; set; } = string.Empty;
        public DateTimeOffset FetchedAt { get; set; }
    }
}
