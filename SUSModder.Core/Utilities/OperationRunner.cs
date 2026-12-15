using System;
using System.Threading.Tasks;

namespace SUSModder.Core.Utilities
{
    public enum OperationOutcome { Succeeded, Failed, Cancelled, Busy }

    /// <summary>
    /// Karta, na której biegnie operacja (mod albo zestaw). Adapter trzyma się flag konkretnej klasy UI.
    /// </summary>
    public interface IOperationTarget
    {
        /// <summary>Klucz rezerwacji; mod: nazwa (ten sam co aktualizacja), zestaw: "pack:&lt;InstanceId&gt;".</summary>
        string Key { get; }

        /// <summary>Flaga zajętości karty (np. IsInstalling, IsBusy).</summary>
        bool IsBusy { get; }

        /// <summary>true: blokada akcji (+ pasek postępu, gdy showProgress); false: zdjęcie blokady i wyzerowanie postępu.</summary>
        void SetBusy(bool busy, bool showProgress);
    }

    public sealed class OperationOptions
    {
        /// <summary>Licznik instalacji (FAB, wstrzymanie odświeżenia listy, blokada zapisu ustawień).</summary>
        public bool CountsAsInstallation { get; init; }

        /// <summary>false: karta zablokowana, ale bez paska (postęp pokazywany gdzie indziej).</summary>
        public bool ShowProgress { get; init; } = true;

        /// <summary>
        /// Wejście sprawdza tylko rezerwację, nie flagę karty (aktualizacja moda: celowo, żeby odmowa nie zależała
        /// od flagi ustawianej przez wołającego). Karta zajęta już przy wejściu nie jest ruszana ani przy wejściu,
        /// ani przy sprzątaniu: flagę zdejmuje ten, kto ją ustawił.
        /// </summary>
        public bool IgnoreTargetBusy { get; init; }

        /// <summary>Odmowa (karta zajęta albo rezerwacja u kogoś innego). null = cicho (kolejki).</summary>
        public Func<Task>? OnBusy { get; init; }

        /// <summary>Wyjątek z operacji; wołane po zwolnieniu karty.</summary>
        public Func<Exception, Task>? OnError { get; init; }

        /// <summary>Odświeżenia po operacji, po zwolnieniu rezerwacji i licznika.</summary>
        public Func<OperationOutcome, Task>? After { get; init; }
    }

    /// <summary>
    /// Wspólna obwiednia operacji na modzie lub zestawie (SUS-49). Gwarancje:
    /// 1. wyłączność (rezerwacja klucza) i blokada karty zawsze razem, w jednym kroku na wątku UI;
    /// 2. zdjęcie blokady, zwolnienie rezerwacji i licznika zawsze, także gdy coś rzuci w kroku 1;
    /// 3. żaden wyjątek (operacja, odświeżenie, komunikat) nie wychodzi z <see cref="RunAsync(IOperationTarget, OperationOptions, Func{Task{OperationOutcome}})"/>.
    /// </summary>
    public sealed class OperationRunner
    {
        private readonly Func<Action, Task> _onUiThread;
        private readonly ModOperationReservations _reservations;
        private readonly Action _enterInstallation;
        private readonly Action _exitInstallation;
        private readonly Action<string> _log;

        /// <param name="enterInstallation">Musi podbić licznik przed czymkolwiek, co może rzucić: wyjątek z niej i tak kończy się wywołaniem exitInstallation.</param>
        public OperationRunner(
            Func<Action, Task> onUiThread,
            ModOperationReservations reservations,
            Action enterInstallation,
            Action exitInstallation,
            Action<string> log)
        {
            _onUiThread = onUiThread;
            _reservations = reservations;
            _enterInstallation = enterInstallation;
            _exitInstallation = exitInstallation;
            _log = log;
        }

        public Task<OperationOutcome> RunAsync(IOperationTarget target, OperationOptions options, Func<Task> body) =>
            RunAsync(target, options, async () =>
            {
                await body();
                return OperationOutcome.Succeeded;
            });

        public async Task<OperationOutcome> RunAsync(IOperationTarget target, OperationOptions options, Func<Task<OperationOutcome>> body)
        {
            // Klucz raz przy wejściu: zwalniamy dokładnie to, co zarezerwowaliśmy, nawet gdy źródło klucza
            // (np. nazwa moda) zmieni się w trakcie operacji.
            var key = target.Key;
            bool reserved = false, busySet = false, counted = false;
            Exception? error = null;
            var outcome = OperationOutcome.Failed;

            try
            {
                await _onUiThread(() =>
                {
                    var cardBusy = target.IsBusy;
                    if (!_reservations.TryBegin(key, cardBusy && !options.IgnoreTargetBusy))
                        return;
                    reserved = true;
                    if (!cardBusy)
                    {
                        busySet = true; // przed wywołaniem: częściowo ustawioną flagę też trzeba zdjąć
                        target.SetBusy(true, options.ShowProgress);
                    }
                    if (options.CountsAsInstallation)
                    {
                        counted = true;
                        _enterInstallation();
                    }
                });
            }
            catch (Exception ex)
            {
                error = ex;
            }

            if (error == null && !reserved)
            {
                await SafeAsync(key, "OnBusy", options.OnBusy);
                return OperationOutcome.Busy;
            }

            if (error == null)
            {
                try
                {
                    outcome = await body();
                }
                catch (Exception ex)
                {
                    error = ex;
                    outcome = OperationOutcome.Failed;
                }
            }

            await CleanupAsync(target, key, busySet, reserved, counted);

            if (error != null)
            {
                _log($"[Operation {key}] {error}");
                await SafeAsync(key, "OnError", options.OnError == null ? null : () => options.OnError(error));
            }

            await SafeAsync(key, "After", options.After == null ? null : () => options.After(outcome));
            return outcome;
        }

        private async Task CleanupAsync(IOperationTarget target, string key, bool busySet, bool reserved, bool counted)
        {
            try
            {
                if (busySet)
                    await _onUiThread(() => target.SetBusy(false, false));
            }
            catch (Exception ex)
            {
                _log($"[Operation {key}] Reset karty: {ex}");
            }
            finally
            {
                // Rezerwacja i licznik zwalniane nawet gdy dispatcher nie przyjmie resetu (zamykanie aplikacji).
                if (reserved)
                    _reservations.Release(key);
                if (counted)
                {
                    try
                    {
                        _exitInstallation();
                    }
                    catch (Exception ex)
                    {
                        _log($"[Operation {key}] Zwolnienie licznika: {ex}");
                    }
                }
            }
        }

        private async Task SafeAsync(string key, string stage, Func<Task>? action)
        {
            if (action == null)
                return;
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                _log($"[Operation {key}] {stage}: {ex}");
            }
        }
    }
}
