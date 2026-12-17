using System.Text.Json;
using SUSModder.Core.Models;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.GameIntegration;

public sealed class VanillaCacheService
{
    public const string CacheMarkerFileName = ".vanilla-cache.json";
    internal const string StagingPrefix = ".staging-";
    /// <summary>Prefiks katalogu, do którego odkładany jest niepoprawny cache (nie jest kasowany od razu).</summary>
    internal const string InvalidPrefix = ".invalid-";
    /// <summary>Od tylu pozostawionych stagingów log ostrzega o zajętym miejscu (pełne kopie gry).</summary>
    internal const int LeftoverStagingWarningThreshold = 2;
    /// <summary>Staging starszy niż to jest porzucony (pobranie nie trwa dłużej niż godziny).</summary>
    internal static readonly TimeSpan StagingMaxAge = TimeSpan.FromHours(24);
    /// <summary>Odłożony niepoprawny cache zostaje dłużej, bo to jedyna kopia sprzed odłożenia.</summary>
    internal static readonly TimeSpan InvalidMaxAge = TimeSpan.FromDays(7);

    public static string GetVanillaRoot(string modsInstallPath) =>
        Path.Combine(modsInstallPath, "Among Us - Vanilla");

    public static string GetExtractedPath(string vanillaRoot, string storageVersion) =>
        Path.Combine(vanillaRoot, "extracted", storageVersion);

    public static string GetArchivePath(string vanillaRoot, string storageVersion) =>
        Path.Combine(vanillaRoot, $"{storageVersion}.7z");

    /// <summary>Hash wspólnego archiwum, którego rozpakowanie zawiodło (zapis po odmowie ponowienia).</summary>
    public static string GetFailedArchiveRecordPath(string vanillaRoot, string storageVersion) =>
        Path.Combine(vanillaRoot, $".{storageVersion}.7z.failed");

    /// <summary>
    /// Unikalny katalog roboczy producenta cache — na tym samym woluminie co <c>extracted/</c>,
    /// więc publikacja to atomowe przeniesienie katalogu bez kopiowania.
    /// </summary>
    public static string GetStagingPath(string vanillaRoot, string storageVersion) =>
        Path.Combine(
            Path.GetDirectoryName(GetExtractedPath(vanillaRoot, storageVersion))!,
            $"{StagingPrefix}{storageVersion}-{Guid.NewGuid():N}");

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
    public string CreateStaging(string vanillaRoot, string storageVersion, Action<string>? log = null)
    {
        var extractedParent = Path.GetDirectoryName(GetExtractedPath(vanillaRoot, storageVersion))!;
        Directory.CreateDirectory(extractedParent);
        if (FileSystemUtilities.IsReparsePoint(extractedParent) || HasReparsePointInAncestors(extractedParent))
            throw new IOException("Katalog cache vanilla jest dowiązaniem lub nie można go sprawdzić.");

        // Stare porzucone katalogi znikają same; świeże mogą należeć do trwającej operacji, więc tylko je wskazujemy w logu.
        CleanupStaleLeftovers(extractedParent, DateTime.UtcNow, log);
        var leftovers = Directory.GetDirectories(extractedParent, StagingPrefix + "*");
        if (leftovers.Length >= LeftoverStagingWarningThreshold)
            log?.Invoke($"[Vanilla] Uwaga: {leftovers.Length} pozostawionych stagingów zajmuje miejsce (do ręcznego sprawdzenia): {string.Join(", ", leftovers)}");

        var stagingPath = GetStagingPath(vanillaRoot, storageVersion);
        Directory.CreateDirectory(stagingPath).CreateSubdirectory("payload");
        return stagingPath;
    }

    /// <summary>
    /// Usuwa porzucone <c>.staging-*</c> (starsze niż <see cref="StagingMaxAge"/>) i odłożone <c>.invalid-*</c>
    /// (starsze niż <see cref="InvalidMaxAge"/>) z katalogu <c>extracted/</c>. Wiek liczony od ostatniej zmiany
    /// katalogu; dowiązania i cudze nazwy są pomijane. Błąd jednego katalogu nie przerywa pozostałych.
    /// </summary>
    internal static int CleanupStaleLeftovers(string extractedParent, DateTime utcNow, Action<string>? log = null)
    {
        var removed = 0;
        string[] directories;
        try
        {
            directories = Directory.GetDirectories(extractedParent);
        }
        catch (Exception ex)
        {
            log?.Invoke($"[Vanilla] Nie udało się wyliczyć pozostałości w {extractedParent}: {ex.Message}");
            return 0;
        }

        foreach (var directory in directories)
        {
            var name = Path.GetFileName(directory);
            var maxAge = name.StartsWith(StagingPrefix, StringComparison.Ordinal) ? StagingMaxAge
                : name.StartsWith(InvalidPrefix, StringComparison.Ordinal) ? InvalidMaxAge
                : (TimeSpan?)null;
            if (maxAge is null)
                continue;

            try
            {
                if (FileSystemUtilities.IsReparsePoint(directory)
                    || utcNow - Directory.GetLastWriteTimeUtc(directory) < maxAge.Value)
                    continue;

                FileSystemUtilities.ClearReadOnlyAttributesRecursive(directory);
                Directory.Delete(directory, recursive: true);
                removed++;
                log?.Invoke($"[Vanilla] Usunięto porzuconą pozostałość: {directory}");
            }
            catch (Exception ex)
            {
                log?.Invoke($"[Vanilla] Nie udało się usunąć pozostałości {directory}: {ex.Message}");
            }
        }

        return removed;
    }

    /// <summary>Wynik publikacji stagingu.</summary>
    public enum PublishResult
    {
        Published,
        /// <summary>Cel już zawiera poprawny cache (np. równoległej operacji) — wywołujący go używa.</summary>
        ValidTargetExists,
        /// <summary>Payload odrzucony albo błąd I/O (także nieudane odłożenie niepoprawnego celu); przyczyna jest w logu.</summary>
        Failed
    }

    // Walidacja celu, odłożenie niepoprawnego i publikacja są jedną sekcją krytyczną na ścieżkę cache,
    // żeby jedna operacja nie odłożyła cache świeżo opublikowanego przez drugą.
    // shortcut: blokada tylko w obrębie procesu; dwie instancje aplikacji nadal mogą się ścigać (dane zostają w .invalid-*).
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> PublishLocks =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Publikuje ukończony staging jako cache: walidacja payloadu, marker, potem przeniesienie do
    /// nieistniejącego celu. Niekompletny payload nie jest publikowany. Istniejący cel nie jest
    /// nadpisywany ani usuwany: poprawny zostaje (<see cref="PublishResult.ValidTargetExists"/>),
    /// niepoprawny jest przenoszony obok (<c>.invalid-*</c>) i dopiero wtedy publikujemy.
    /// </summary>
    public PublishResult TryPublishStaging(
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
            return PublishResult.Failed;
        }

        WriteMarker(payloadPath, amongVersion, storageVersion, source, manifestId, buildId);
        if (!IsValidExtractedCache(payloadPath, manifestId))
        {
            log?.Invoke("[Vanilla] Marker stagingu nie przeszedł walidacji — publikacja wstrzymana.");
            return PublishResult.Failed;
        }

        var parent = Path.GetDirectoryName(extractedPath)!;
        try
        {
            Directory.CreateDirectory(parent);
        }
        catch (Exception ex)
        {
            log?.Invoke($"[Vanilla] Nie można utworzyć katalogu cache: {ex.Message}");
            return PublishResult.Failed;
        }

        lock (PublishLocks.GetOrAdd(Path.GetFullPath(extractedPath), _ => new object()))
        {
            // Walidacja aktualnego celu dopiero w sekcji krytycznej: cache opublikowany przed chwilą zostaje.
            if (Directory.Exists(extractedPath) || File.Exists(extractedPath))
            {
                if (IsValidExtractedCache(extractedPath, manifestId))
                    return PublishResult.ValidTargetExists;

                // Niepoprawny cel (np. pusty po przerwanej starszej wersji) blokowałby instalację na stałe.
                // Odkładamy go pod nową nazwą zamiast kasować.
                var quarantine = Path.Combine(parent, $"{InvalidPrefix}{Path.GetFileName(extractedPath)}-{Guid.NewGuid():N}");
                try
                {
                    if (Directory.Exists(extractedPath))
                        Directory.Move(extractedPath, quarantine);
                    else
                        File.Move(extractedPath, quarantine);
                    log?.Invoke($"[Vanilla] Niepoprawny cache odłożony (nie usunięty): {quarantine}");
                }
                catch (Exception ex)
                {
                    log?.Invoke($"[Vanilla] Nie udało się odłożyć niepoprawnego cache {extractedPath}: {ex.Message}");
                    return PublishResult.Failed;
                }
            }

            try
            {
                Directory.Move(payloadPath, extractedPath);
                return PublishResult.Published;
            }
            catch (Exception ex)
            {
                // Cel mógł pojawić się spoza procesu; jego poprawność rozstrzyga walidacja, nie sam fakt istnienia.
                if (IsValidExtractedCache(extractedPath, manifestId))
                    return PublishResult.ValidTargetExists;
                log?.Invoke($"[Vanilla] Publikacja cache nie powiodła się: {ex.Message}");
                return PublishResult.Failed;
            }
        }
    }

    /// <summary>
    /// Usuwa staging, który utworzyła ta sama operacja (ścieżka z <see cref="CreateStaging"/> z losowym GUID)
    /// i którego producent już skończył. Wywołujący gwarantuje oba warunki — sama nazwa nie jest dowodem
    /// własności, więc nigdy nie wołamy tego dla katalogów znalezionych na dysku. Ścieżka bez prefiksu
    /// stagingu albo z dowiązaniem jest odrzucana.
    /// </summary>
    public void DeleteOwnStaging(string stagingPath, Action<string>? log = null)
    {
        if (!Directory.Exists(stagingPath))
            return;

        if (!Path.GetFileName(stagingPath).StartsWith(StagingPrefix, StringComparison.Ordinal)
            || FileSystemUtilities.IsReparsePoint(stagingPath) || HasReparsePointInAncestors(stagingPath))
        {
            log?.Invoke($"[Vanilla] Odmowa usunięcia — to nie jest własny staging: {stagingPath}");
            return;
        }

        try
        {
            Directory.Delete(stagingPath, recursive: true);
        }
        catch (Exception ex)
        {
            log?.Invoke($"[Vanilla] Nie udało się usunąć własnego stagingu {stagingPath}: {ex.Message}");
        }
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
