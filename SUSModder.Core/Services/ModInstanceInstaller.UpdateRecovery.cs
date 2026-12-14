using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;

namespace SUSModder.Core.Services
{
    /// <summary>
    /// Współbieżność i odzysk aktualizacji instancji zestawu (SUS-4).
    /// </summary>
    public sealed partial class ModInstanceInstaller
    {
        // ModInstanceInstaller jest singletonem w DI, więc zbiór na poziomie obiektu obejmuje wszystkie ścieżki UI.
        private readonly HashSet<string> _updatingInstances = new(StringComparer.OrdinalIgnoreCase);

        private bool TryEnterInstanceUpdate(string instanceId)
        {
            lock (_updatingInstances)
                return _updatingInstances.Add(instanceId ?? string.Empty);
        }

        private void ExitInstanceUpdate(string instanceId)
        {
            lock (_updatingInstances)
                _updatingInstances.Remove(instanceId ?? string.Empty);
        }

        internal sealed class InstanceUpdateJournal
        {
            public const string PhaseInstalling = "installing";
            public const string PhaseCommitted = "committed";

            public string InstanceId { get; set; } = string.Empty;
            public string BackupPath { get; set; } = string.Empty;
            public string? OldVersion { get; set; }
            public string? OldAmongVersion { get; set; }
            public string? NewVersion { get; set; }
            public string? NewAmongVersion { get; set; }
            public string Phase { get; set; } = PhaseInstalling;
        }

        /// <summary>Plik obok katalogu instancji: skan katalogów (mapy, pozostałości) go nie widzi.</summary>
        internal static string UpdateJournalPath(string installPath) =>
            Path.TrimEndingDirectorySeparator(installPath) + ".update-journal.json";

        private static void WriteUpdateJournal(string journalPath, InstanceUpdateJournal journal)
        {
            var temp = journalPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(journal));
            File.Move(temp, journalPath, overwrite: true);
        }

        private static void MarkUpdateJournalCommitted(string journalPath, IDiagnosticsOutput log)
        {
            // Błąd zapisu fazy nie cofa udanej aktualizacji: odzysk rozpozna zatwierdzenie po wersji w bazie.
            try
            {
                var journal = JsonSerializer.Deserialize<InstanceUpdateJournal>(File.ReadAllText(journalPath));
                if (journal == null) return;
                journal.Phase = InstanceUpdateJournal.PhaseCommitted;
                WriteUpdateJournal(journalPath, journal);
            }
            catch (Exception ex)
            {
                log.Write($"[ModInstanceInstaller] Nie udało się oznaczyć dziennika aktualizacji jako zatwierdzonego: {ex.Message}");
            }
        }

        private static void TryDeleteFile(string path, IDiagnosticsOutput log)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception ex)
            {
                log.Write($"[ModInstanceInstaller] Nie udało się usunąć {path}: {ex.Message}");
            }
        }

        /// <summary>
        /// Domyka aktualizację przerwaną crashem lub zabiciem procesu. Kopia nigdy nie jest kasowana:
        /// przed zatwierdzeniem w bazie wraca na miejsce (częściowe pliki trafiają do katalogu
        /// .recovery-), po zatwierdzeniu zostaje dla skanu pozostałości przy starcie.
        /// </summary>
        private static ModInstance RecoverInterruptedUpdate(ModInstance instance, IDiagnosticsOutput log)
        {
            var installPath = Path.TrimEndingDirectorySeparator(instance.InstallPath);
            var journalPath = UpdateJournalPath(installPath);
            if (!File.Exists(journalPath))
                return instance;

            InstanceUpdateJournal? journal;
            try
            {
                journal = JsonSerializer.Deserialize<InstanceUpdateJournal>(File.ReadAllText(journalPath));
            }
            catch (Exception ex)
            {
                throw new IOException($"mod_instance_update_recovery_required: journal={journalPath}; {ex.Message}", ex);
            }

            // Dziennik musi wskazywać kopię tej instancji obok jej katalogu; inaczej nie ruszamy niczego.
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (journal == null
                || !string.Equals(journal.InstanceId, instance.InstanceId, StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(journal.BackupPath)
                || !journal.BackupPath.StartsWith(installPath + ".backup-", comparison)
                || !ModInstallTransaction.IsTransactionLeftover(journal.BackupPath))
            {
                throw new IOException($"mod_instance_update_recovery_required: journal={journalPath}");
            }

            if (IsUpdateCommitted(journal, instance))
            {
                log.Write($"[ModInstanceInstaller] Przerwana aktualizacja {instance.InstanceId} była zatwierdzona w bazie - zostawiam pliki i kopię {journal.BackupPath}.");
                File.Delete(journalPath);
                return instance;
            }

            if (Directory.Exists(journal.BackupPath))
            {
                if (File.Exists(installPath))
                    throw new IOException($"mod_instance_update_recovery_required: target_is_file={installPath}");
                if (Directory.Exists(installPath))
                {
                    if (Directory.GetFileSystemEntries(installPath).Length == 0)
                    {
                        Directory.Delete(installPath, recursive: false);
                    }
                    else
                    {
                        // Częściowa instalacja może zawierać dane użytkownika z gry - przenosimy, nie kasujemy.
                        var recovery = installPath + ".recovery-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", System.Globalization.CultureInfo.InvariantCulture);
                        if (Directory.Exists(recovery) || File.Exists(recovery))
                            throw new IOException($"mod_instance_update_recovery_required: recovery_exists={recovery}");
                        Directory.Move(installPath, recovery);
                        log.Write($"[ModInstanceInstaller] Częściowa instalacja {instance.InstanceId} przeniesiona do {recovery}.");
                    }
                }
                Directory.Move(journal.BackupPath, installPath);
                log.Write($"[ModInstanceInstaller] Przywrócono poprzednią wersję instancji {instance.InstanceId} z {journal.BackupPath}.");
            }
            else if (!Directory.Exists(installPath))
            {
                // Ani katalogu, ani kopii: nie ma czego przywrócić, a instalacja w pusty cel ukryłaby stratę.
                throw new IOException($"mod_instance_update_recovery_required: backup_missing={journal.BackupPath}");
            }
            // Brak kopii przy istniejącym katalogu: proces przerwano przed przeniesieniem, pliki są nietknięte.

            File.Delete(journalPath);
            return instance;
        }

        private static bool IsUpdateCommitted(InstanceUpdateJournal journal, ModInstance instance)
        {
            if (journal.Phase == InstanceUpdateJournal.PhaseCommitted)
                return true;

            // Crash między zapisem w bazie a zapisem fazy: baza ma już nową parę wersji.
            // Przy reinstalacji tej samej wersji para się nie różni i przywrócenie kopii jest z bazą zgodne.
            bool isNew = instance.FullModVersion == journal.NewVersion && instance.AmongVersion == journal.NewAmongVersion;
            bool isOld = instance.FullModVersion == journal.OldVersion && instance.AmongVersion == journal.OldAmongVersion;
            return isNew && !isOld;
        }
    }
}
