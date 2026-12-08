using SUSModder.Core.Diagnostics;

namespace SUSModder.Core.Services;

/// <summary>Replaces an installed mod directory with rollback on installation failure.</summary>
public sealed class ModInstallTransaction
{
    public enum Outcome { Success, RolledBack, RollbackPartial, Blocked }
    public sealed record Result(Outcome Outcome, string? Code, string? BackupPath, string? RecoveryPath, string? ErrorMessage);

    private readonly IDiagnosticsOutput? _log;
    public ModInstallTransaction(IDiagnosticsOutput? log = null) => _log = log;

    public async Task<Result> RunAsync(string targetDirectory, Func<Task<bool>> install)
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
                if (backup != null)
                {
                    try { Directory.Delete(backup, true); }
                    catch (Exception ex) { Log($"mod_backup_cleanup_failed: backup={backup}; {ex.Message}"); }
                }
                return new(Outcome.Success, null, backup, null, null);
            }
            cause = "install returned false";
        }
        catch (Exception ex) { cause = ex.Message; }

        var errors = new List<string>();
        try
        {
            if (Directory.Exists(target)) Directory.Delete(target, true);
            else if (File.Exists(target)) File.Delete(target);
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

    public static IReadOnlyList<string> FindOrphanedBackups(IEnumerable<string> rootDirectories)
    {
        var results = new List<string>();
        foreach (var root in rootDirectories)
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                results.AddRange(Directory.GetDirectories(root).Where(path =>
                {
                    var name = Path.GetFileName(path);
                    return name.Contains(".backup-", StringComparison.OrdinalIgnoreCase) || name.Contains(".recovery-", StringComparison.OrdinalIgnoreCase);
                }));
            }
            catch (Exception) { }
        }
        return results;
    }

    private void Log(string message)
    {
        try { _log?.Write($"[ModInstallTransaction] {message}"); }
        catch (Exception) { }
    }
}
