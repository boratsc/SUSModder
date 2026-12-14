using System;

namespace SUSModder.Core.GameIntegration
{
    /// <summary>
    /// Globalna blokada po niepewnym zakończeniu procesu legendary (timeout).
    /// </summary>
    /// <remarks>
    /// Blokada trwa do restartu aplikacji: wyjście procesu rodzica nie dowodzi, że zakończyły się
    /// jego potomki (legendary odpala procesy robocze), więc nie zwalniamy jej po zniknięciu PID-u.
    /// Użytkownik musi ręcznie upewnić się, że legendary nie działa, i zrestartować aplikację.
    /// Ustawienie blokady i decyzja o starcie procesu idą pod jednym zamkiem: proces startuje
    /// tylko wtedy, gdy w chwili startu blokada nie była ustawiona.
    /// </remarks>
    internal static class LegendaryProcessGuard
    {
        private static readonly object Sync = new();
        private static bool _blocked;

        internal static void MarkUnfinished()
        {
            lock (Sync)
                _blocked = true;
        }

        internal static bool IsBlocked()
        {
            lock (Sync)
                return _blocked;
        }

        /// <summary>
        /// Uruchamia proces, o ile blokada nie jest ustawiona. Sprawdzenie i start są atomowe względem
        /// <see cref="MarkUnfinished"/>. False = blokada ustawiona (start pominięty) albo start zwrócił false.
        /// </summary>
        internal static bool TryStart(Func<bool> start)
        {
            lock (Sync)
                return !_blocked && start();
        }

        /// <summary>Wyłącznie dla testów.</summary>
        internal static void Reset()
        {
            lock (Sync)
                _blocked = false;
        }
    }
}
