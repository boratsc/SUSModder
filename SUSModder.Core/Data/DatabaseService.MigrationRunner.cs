using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;

namespace SUSModder.Core.Data
{
    public partial class DatabaseService
    {
        /// <summary>
        /// Aplikuje pojedynczą migrację w jawnej transakcji: backup przed, rollback przy błędzie,
        /// ustawienie wersji po commicie. <paramref name="entryVersion"/> to migawka wersji z wejścia
        /// do <see cref="ApplyMigrations"/> – migracja już obecna w bazie jest pomijana (bez backupu).
        /// <paramref name="logFailure"/> włącza log błędu i sukcesu migracji (bloki v2–v19);
        /// bloki v20+ go wyłączają. Log sukcesu następuje wyłącznie po commicie i SetUserVersion.
        /// </summary>
        private void RunMigration(
            SqliteConnection conn,
            int version,
            int entryVersion,
            Action<SqliteConnection, SqliteTransaction, SqliteCommand> body,
            bool logFailure = true,
            Action<SqliteConnection, int>? setUserVersion = null)
        {
            if (entryVersion >= version)
                return;

            BackupDatabase();
            SqliteTransaction? tx = null;
            try
            {
                tx = conn.BeginTransaction();
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                body(conn, tx, cmd);
                tx.Commit();
                (setUserVersion ?? SetUserVersion)(conn, version);
                AfterVersionWritten?.Invoke(version);
                // Sukces logujemy dopiero po commicie i SetUserVersion (dziedziczony log v2–v19).
                if (logFailure)
                    WriteDiagnostic($"[DatabaseService] Migracja do v{version} zakończona pomyślnie.");
                WriteMigrationStatus(true, version);
            }
            catch (Exception ex) when (logFailure)
            {
                MigrationFailureInfo.Mark(ex, version); // numer dla diagnostyki startowej (SUS-40)
                WriteDiagnostic($"[DatabaseService] BŁĄD migracji do v{version}: {ex.Message}. Wycofywanie...");
                try { tx?.Rollback(); } catch { /* ignore */ }
                WriteMigrationStatus(false, version);
                throw;
            }
            catch (Exception ex)
            {
                MigrationFailureInfo.Mark(ex, version); // numer dla diagnostyki startowej (SUS-40)
                try { tx?.Rollback(); } catch { /* ignore */ }
                WriteMigrationStatus(false, version);
                throw;
            }
            finally
            {
                tx?.Dispose();
            }
        }

        /// <summary>
        /// Wywołuje <see cref="RunMigration"/> dla dowolnego numeru wersji – wyłącznie dla testów
        /// (obserwacja kolejności logu sukcesu i symulacja awarii). Nie zmienia logiki produkcyjnej.
        /// </summary>
        internal void RunMigrationForTests(
            SqliteConnection conn,
            int version,
            int entryVersion,
            Action<SqliteConnection, SqliteTransaction, SqliteCommand> body,
            bool logFailure = true)
            => RunMigration(conn, version, entryVersion, body, logFailure, SetUserVersionOverride);

        /// <summary>
        /// Zapisuje linię diagnostyczną migracji: do <see cref="DiagnosticSink"/> gdy ustawiony (testy),
        /// w przeciwnym razie do <see cref="System.Diagnostics.Debug"/> (produkcja).
        /// Best-effort: wyjątek odbiorcy diagnostyki nie zmienia wyniku migracji ani nie maskuje
        /// pierwotnego wyjątku (SUS-40).
        /// </summary>
        private void WriteDiagnostic(string line)
        {
            var sink = DiagnosticSink;
            if (sink == null)
            {
                System.Diagnostics.Debug.WriteLine(line);
                return;
            }
            try { sink(line); }
            catch { /* diagnostyka nie może zmienić wyniku migracji */ }
        }

        /// <summary>
        /// Bezpieczny status migracji (SUS-40) dla <see cref="IDiagnosticsOutput"/>: wyłącznie stały
        /// kod i numer wersji (2–24), bez komunikatów wyjątków ani ścieżek. Best-effort – wyjątek
        /// odbiorcy nigdy nie maskuje pierwotnego wyjątku ani nie przeszkadza rollbackowi.
        /// </summary>
        private void WriteMigrationStatus(bool success, int version)
        {
            var sink = _migrationDiagnostics;
            if (sink == null || version < MigrationFailureInfo.MinVersion || version > MigrationFailureInfo.MaxVersion)
                return;
            try { sink.Write(success ? MigrationDiagnosticCodes.Succeeded(version) : MigrationDiagnosticCodes.Failed(version)); }
            catch { /* diagnostyka nie może zmienić wyniku migracji */ }
        }

        /// <summary>Status startu migracji (bez wersji docelowej – wersje pojawiają się per migracja).</summary>
        private void WriteMigrationDiagnosticsStart()
        {
            var sink = _migrationDiagnostics;
            if (sink == null)
                return;
            try { sink.Write(MigrationDiagnosticCodes.MigrationStarted); }
            catch { /* diagnostyka nie może zmienić wyniku migracji */ }
        }

        /// <summary>
        /// Odrębny status bootstrapu schematu – bez numeru (to nie migracja v1). Wywoływany wyłącznie
        /// w catch bootstrapu; udany start po nim nie jest osobno raportowany.
        /// </summary>
        private void WriteBootstrapStatus()
        {
            var sink = _migrationDiagnostics;
            if (sink == null)
                return;
            try { sink.Write(MigrationDiagnosticCodes.BootstrapFailed); }
            catch { /* diagnostyka nie może zmienić wyniku migracji */ }
        }
    }
}
