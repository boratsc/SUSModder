using System;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Services;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Core.Data
{
    /// <summary>
    /// Docelowy odbiornik statusu migracji (SUS-40). Produkcja: bufor konsoli w UI; test: nagranie.
    /// </summary>
    public interface IMigrationStatusLog : IDiagnosticsOutput
    {
        /// <summary>Zamraża język i wypisuje zapamiętane statusy. Może być wołane wiele razy.</summary>
        void Flush(ILocalizationService localization);
    }

    /// <summary>
    /// Kolejność startu względem statusu migracji (SUS-40), bez czytania ustawień przed migracją:
    /// baza (migracja pisze statusy) → przypięcie repozytorium → wybór języka z repo → flush w tym języku.
    ///
    /// Repozytorium jest przypinane i czytane tylko po UDANEJ inicjalizacji bazy. Gdy baza zawiedzie,
    /// status dostaje język znany aplikacji przy wejściu (jeśli go zna), a inaczej bezpieczny polski
    /// fallback – bez czytania profilu. Błąd bazy leci dalej jako TEN SAM wyjątek (oryginalny stack),
    /// a jego wcześniejszy status nie ginie. Awaria lokalizacji lub zapisu statusów to wyłącznie wpis
    /// w logu: nigdy nie maskuje błędu bazy i nie zamienia udanego startu w porażkę.
    ///
    /// Współbieżność: migracja pisze status z wątku w tle, gdy start przygotowuje język. Jeden zamek
    /// serializuje zapis i domknięcie kolejki, więc kolejność zamrażania języka jest jednoznaczna,
    /// a nic nie ginie i nie duplikuje się.
    /// </summary>
    public static class StartupMigrationCoordinator
    {
        /// <summary>
        /// Prowadzi start: baza → repozytorium → język → flush.
        /// <paramref name="languageForFallback"/> to język znany aplikacji przy wejściu (może być null).
        /// <paramref name="getLanguage"/> czyta wybór z ustawień po migracji (null = brak).
        /// <paramref name="prepareLocalization"/> tworzy serwis dla języka lub domyślny (polski).
        /// <paramref name="onLocalizationReady"/> dostaje TEN sam serwis, by UI nie tworzyło drugiego.
        /// </summary>
        public static Task RunAsync(
            DatabaseService database,
            IMigrationStatusLog migrationStatus,
            IUserSettingsRepository? settingsRepository,
            Func<string?> getLanguage,
            Func<string?, ILocalizationService> prepareLocalization,
            string? languageForFallback,
            Action<ILocalizationService> onLocalizationReady)
        {
            ArgumentNullException.ThrowIfNull(database);
            ArgumentNullException.ThrowIfNull(migrationStatus);
            ArgumentNullException.ThrowIfNull(getLanguage);
            ArgumentNullException.ThrowIfNull(prepareLocalization);
            ArgumentNullException.ThrowIfNull(onLocalizationReady);

            return RunCoreAsync(database, migrationStatus, settingsRepository, getLanguage,
                prepareLocalization, languageForFallback, onLocalizationReady,
                () => database.InitializeAsync(migrationStatus));
        }

        /// <summary>
        /// Wyłącznie dla testów: identyczny start, ale z podstawionym krokiem inicjalizacji bazy
        /// (produkcyjnie <see cref="DatabaseService.InitializeAsync"/>), by test mógł wywołać wyjątek
        /// z własnej metody – jeden obiekt i jeden stack, jak w produkcji, bez zależności od treści
        /// błędu prawdziwej bazy.
        /// </summary>
        internal static Task RunAsyncForTests(
            DatabaseService database,
            IMigrationStatusLog migrationStatus,
            Func<Task> initialize,
            Func<string?> getLanguage,
            Func<string?, ILocalizationService> prepareLocalization,
            string? languageForFallback,
            Action<ILocalizationService> onLocalizationReady,
            IUserSettingsRepository? settingsRepository)
        {
            ArgumentNullException.ThrowIfNull(initialize);
            return RunCoreAsync(database, migrationStatus, settingsRepository, getLanguage,
                prepareLocalization, languageForFallback, onLocalizationReady, initialize);
        }

        private static async Task RunCoreAsync(
            DatabaseService database,
            IMigrationStatusLog migrationStatus,
            IUserSettingsRepository? settingsRepository,
            Func<string?> getLanguage,
            Func<string?, ILocalizationService> prepareLocalization,
            string? languageForFallback,
            Action<ILocalizationService> onLocalizationReady,
            Func<Task> initialize)
        {
            var gate = new object();
            var observing = new StatusObserver(migrationStatus, gate);
            Exception? failure = null;
            var initialized = false;

            try
            {
                await initialize();
                initialized = true;
            }
            catch (Exception ex)
            {
                failure = ex;
            }

            if (initialized)
            {
                // Repozytorium przypinamy dopiero po udanej bazie: wcześniej mogłoby czytać zepsutą bazę.
                if (settingsRepository != null)
                {
                    try { UserSettingsService.SetDefaultRepository(settingsRepository); }
                    catch (Exception ex) { Debug.WriteLine($"[Startup] Could not pin settings repository: {ex.Message}"); }
                }

                // Wybór języka z repo, a awaria lokalizacji/statusu trafia tylko do logu – udany start
                // nie może zamienić się w porażkę. Nieudany odczyt języka to nie awaria bazy.
                try
                {
                    string? language;
                    try { language = settingsRepository != null ? getLanguage() : null; }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[Startup] Could not read saved language: {ex.Message}");
                        language = null;
                    }
                    FinishStart(gate, migrationStatus, prepareLocalization, language, onLocalizationReady);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"[Startup] Could not prepare startup language: {ex}");
                }
                return;
            }

            // Awaria bazy: start awaryjny nie może zamienić prawdziwej przyczyny na własny wyjątek.
            // Statusy są już w buforze; bez języka z profilu zostaje polski domyślny (best-effort).
            ILocalizationService? fallbackLocalization = null;
            try { fallbackLocalization = prepareLocalization(languageForFallback); }
            catch (Exception ex) { Debug.WriteLine($"[Startup] Could not prepare fallback language: {ex.Message}"); }
            if (fallbackLocalization != null)
            {
                try { onLocalizationReady(fallbackLocalization); }
                catch (Exception ex) { Debug.WriteLine($"[Startup] Could not share fallback language: {ex.Message}"); }
                lock (gate)
                {
                    try { migrationStatus.Flush(fallbackLocalization); }
                    catch { /* status nie może przerwać startu */ }
                }
            }

            // Ten sam obiekt błędu co z bazy, z oryginalnym stackiem (bez opakowania i bez resetu).
            ExceptionDispatchInfo.Capture(failure!).Throw();
        }

        /// <summary>Język → serwis gotowy dla UI → domknięcie kolejki pod tym samym zamkiem co pisarz.</summary>
        private static void FinishStart(
            object gate,
            IMigrationStatusLog migrationStatus,
            Func<string?, ILocalizationService> prepareLocalization,
            string? language,
            Action<ILocalizationService> onLocalizationReady)
        {
            var localization = prepareLocalization(language);
            onLocalizationReady(localization);

            // Żaden status nie wpada w połowie: przygotowanie języka i flush są pod jednym zamkiem.
            lock (gate)
            {
                migrationStatus.Flush(localization);
            }
        }

        /// <summary>Pisarz statusów bazy; zapis serializowany z przygotowaniem języka i flush.</summary>
        private sealed class StatusObserver : IDiagnosticsOutput
        {
            private readonly IMigrationStatusLog _log;
            private readonly object _gate;

            public StatusObserver(IMigrationStatusLog log, object gate)
            {
                _log = log;
                _gate = gate;
            }

            public void Write(string line)
            {
                lock (_gate) _log.Write(line);
            }
        }
    }
}
