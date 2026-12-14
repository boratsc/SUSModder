using SUSModder.Core.Diagnostics;

namespace SUSModder.Core.Services;

/// <summary>Replaces an installed mod directory with rollback on installation failure.</summary>
public sealed class ModInstallTransaction
{
    public enum Outcome { Success, RolledBack, RollbackPartial, Blocked }
    public sealed record Result(Outcome Outcome, string? Code, string? BackupPath, string? RecoveryPath, string? ErrorMessage);

    /// <summary>Tożsamość moda, do którego ma należeć katalog docelowy.</summary>
    public sealed record ExpectedOwner(int ModId, string ModName);

    private readonly IDiagnosticsOutput? _log;
    public ModInstallTransaction(IDiagnosticsOutput? log = null) => _log = log;

    /// <param name="keepBackupOnSuccess">
    /// Pytane po udanej instalacji: true = kopia poprzedniego katalogu zostaje (np. nie wszystkie lokalne
    /// dodatki dało się odtworzyć) i wraca jako <see cref="Result.RecoveryPath"/>, żeby wskazać ją użytkownikowi.
    /// </param>
    public async Task<Result> RunAsync(string targetDirectory, Func<Task<bool>> install, ExpectedOwner? expectedOwner = null,
        Func<bool>? keepBackupOnSuccess = null)
    {
        ArgumentNullException.ThrowIfNull(install);
        string target;
        try
        {
            if (string.IsNullOrWhiteSpace(targetDirectory) || !Path.IsPathFullyQualified(targetDirectory))
                return new(Outcome.Blocked, "mod_target_path_invalid", null, null, null);
            target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetDirectory));
            if (string.Equals(target, Path.TrimEndingDirectorySeparator(Path.GetPathRoot(target)!), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                return new(Outcome.Blocked, "mod_target_path_invalid", null, null, null);
            if (File.Exists(target))
                return new(Outcome.Blocked, "mod_target_is_file", null, null, null);
        }
        catch (Exception ex)
        {
            return new(Outcome.Blocked, "mod_target_path_invalid", null, null, ex.Message);
        }

        // Cel istnieje i nie jest pusty: bez dowodu własności nie wolno go zastąpić, bo po udanej
        // instalacji kopia zapasowa zostałaby skasowana razem z cudzymi danymi. Brak mapy albo
        // mapa uszkodzona = brak dowodu = odmowa (fail closed).
        if (expectedOwner != null)
        {
            try
            {
                if (Directory.Exists(target)
                    && Directory.EnumerateFileSystemEntries(target).Any()
                    && !await IsOwnedByAsync(target, expectedOwner))
                {
                    var detail = $"Target directory is not empty and its installation map does not match mod '{expectedOwner.ModName}' (id {expectedOwner.ModId}): {target}";
                    Log(detail);
                    return new(Outcome.Blocked, "mod_target_not_owned", null, null, detail);
                }
            }
            catch (Exception ex)
            {
                Log(ex.Message);
                return new(Outcome.Blocked, "mod_target_not_owned", null, null, ex.Message);
            }
        }

        string? backup = null;
        try
        {
            if (Directory.Exists(target))
            {
                // shortcut: backup jako rodzeństwo = ten sam wolumin; copy+verify+delete gdyby staging miał być poza katalogiem docelowym
                var candidate = target + ".backup-" + Guid.NewGuid().ToString("N");
                Directory.Move(target, candidate);
                backup = candidate;
            }
        }
        catch (Exception ex)
        {
            Log(ex.Message);
            return new(Outcome.Blocked, "mod_backup_failed", null, null, ex.Message);
        }

        string cause;
        try
        {
            Directory.CreateDirectory(target);
            if (await install())
            {
                if (!(Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()))
                {
                    // Instalator zgłosił sukces, ale katalog docelowy jest pusty, czyli nic nie zostało
                    // zainstalowane (np. katalog modów zmieniono w trakcie pobierania i instalator pisał
                    // gdzie indziej). Backup jest wtedy jedyną kopią danych i nie wolno go skasować.
                    cause = "install reported success but the target directory is empty";
                }
                else if (expectedOwner != null && !await IsOwnedByAsync(target, expectedOwner))
                {
                    // Instalatory tolerują błąd zapisu mapy, ale bez niej następna transakcja odmówi
                    // zastąpienia tego katalogu - kopia nie może zniknąć na podstawie samych plików.
                    cause = "install reported success but the installation map is missing or does not match the mod";
                }
                else
                {
                    if (backup != null && keepBackupOnSuccess?.Invoke() == true)
                    {
                        Log($"mod_backup_kept: backup={backup}");
                        return new(Outcome.Success, null, backup, backup, null);
                    }
                    if (backup != null)
                    {
                        try { Directory.Delete(backup, true); }
                        catch (Exception ex) { Log($"mod_backup_cleanup_failed: backup={backup}; {ex.Message}"); }
                    }
                    return new(Outcome.Success, null, backup, null, null);
                }
                Log(cause);
            }
            else
            {
                cause = "install returned false";
            }
        }
        catch (Exception ex) { cause = ex.Message; }

        var errors = new List<string>();
        try
        {
            // Nie znamy właściciela plików powstałych podczas instalacji; zachowaj niepusty cel.
            if (Directory.Exists(target)) Directory.Delete(target, false);
            else if (File.Exists(target)) throw new IOException("Rollback target is a file and was preserved.");
        }
        catch (Exception ex) { errors.Add(ex.Message); }

        if (errors.Count == 0 && backup != null)
        {
            try { Directory.Move(backup, target); }
            catch (Exception ex) { errors.Add(ex.Message); }
        }
        if (errors.Count == 0)
            return new(Outcome.RolledBack, null, backup, null, cause);

        string? recovery = null;
        if (backup != null)
        {
            try
            {
                var candidate = target + ".recovery-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
                Directory.Move(backup, candidate);
                recovery = candidate;
            }
            catch (Exception ex) { errors.Add(ex.Message); }
        }
        var message = $"{cause}; backup={backup ?? "none"}; rollback={string.Join("; ", errors)}";
        Log(message);
        return new(Outcome.RollbackPartial, "mod_restore_partial", backup, recovery, message);
    }

    /// <summary>
    /// Czy katalog jest pozostałością przerwanej transakcji (kopia zapasowa lub katalog odzyskiwania).
    /// Takie katalogi zawierają pełną mapę instalacji, więc bez tego rozróżnienia wyglądałyby
    /// na zwykłą instalację moda.
    /// </summary>
    public static bool IsTransactionLeftover(string path) =>
        // Pełny sufiks (guid / znacznik czasu), żeby mod z „.backup-" w nazwie nie wypadł z wykrywania.
        System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path),
            @"\.(backup-[0-9a-f]{32}|recovery-[0-9]{14})$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// Katalogi do skanu pozostałości: bieżący katalog modów oraz katalogi nadrzędne zapisanych
    /// instalacji. Instalacja może nadal wskazywać poprzedni katalog modów, a transakcja robi kopię
    /// obok rzeczywistego celu - skan samego bieżącego katalogu by jej nie znalazł.
    /// </summary>
    public static IReadOnlyList<string> BackupScanRoots(string modsInstallPath, IEnumerable<string?> installPaths)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        return installPaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p))
            .Select(p => Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(p!)))
            .Where(p => !string.IsNullOrEmpty(p))
            .Select(p => p!)
            .Prepend(modsInstallPath)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => Path.TrimEndingDirectorySeparator(p))
            .Distinct(comparer)
            .ToList();
    }

    public static IReadOnlyList<string> FindOrphanedBackups(IEnumerable<string> rootDirectories)
    {
        var results = new List<string>();
        foreach (var root in rootDirectories)
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (var directory in Directory.GetDirectories(root))
                {
                    if (IsTransactionLeftover(directory))
                    {
                        results.Add(directory);
                        continue;
                    }

                    // Epic robi kopię jako rodzeństwo celu, czyli <katalog moda>\AmongUs.backup-…,
                    // a to poziom niżej niż katalog modów przekazany przez wywołującego.
                    try
                    {
                        results.AddRange(Directory.GetDirectories(directory).Where(IsTransactionLeftover));
                    }
                    catch (Exception) { }
                }
            }
            catch (Exception) { }
        }
        // Korzeń i jego podkatalog mogą być oba skanowane (katalog modów i katalog moda Epic).
        return results.Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).ToList();
    }

    private static async Task<bool> IsOwnedByAsync(string target, ExpectedOwner owner)
    {
        var map = await InstallationMapManager.LoadInstallationMapAsync(target);
        if (map?.FullMod == null)
            return false;

        // Gdy oba identyfikatory są znane, rozstrzyga id — sama zgodność nazw to za mało,
        // bo dwa różne mody mogą mieć tę samą nazwę katalogu po zmianie katalogu modów.
        if (owner.ModId > 0 && map.FullMod.ModId > 0)
            return map.FullMod.ModId == owner.ModId;

        // Jedno z id nieznane (legacy mapa bez id albo wpis katalogu bez id) -> dopasowanie po nazwie.
        return !string.IsNullOrWhiteSpace(owner.ModName)
            && string.Equals(map.FullMod.ModName, owner.ModName, StringComparison.OrdinalIgnoreCase);
    }

    private void Log(string message)
    {
        try { _log?.Write($"[ModInstallTransaction] {message}"); }
        catch (Exception) { }
    }
}
