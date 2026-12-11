namespace SUSModder.Core.GameIntegration
{
    /// <summary>
    /// Globalna blokada po niepewnym zakończeniu procesu legendary (timeout).
    /// </summary>
    /// <remarks>
    /// Blokada trwa do restartu aplikacji: wyjście procesu rodzica nie dowodzi, że zakończyły się
    /// jego potomki (legendary odpala procesy robocze), więc nie zwalniamy jej po zniknięciu PID-u.
    /// Użytkownik musi ręcznie upewnić się, że legendary nie działa, i zrestartować aplikację.
    /// </remarks>
    internal static class LegendaryProcessGuard
    {
        private static bool _blocked;

        internal static void MarkUnfinished() => _blocked = true;

        internal static bool IsBlocked() => _blocked;

        /// <summary>Wyłącznie dla testów.</summary>
        internal static void Reset() => _blocked = false;
    }
}
