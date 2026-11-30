namespace SUSModder.Core.Models
{
    /// <summary>
    /// Wartości pola origin w mod_instances. Tylko „prawdziwe” zestawy trafiają do UI Moje zestawy.
    /// </summary>
    public static class ModInstanceOrigins
    {
        public const string Manual = "manual";
        public const string SharedPack = "shared_pack";
        public const string Clone = "clone";

        /// <summary>Zestaw z kodu paczki z własnym modem głównym (custom full). Starsze wersje pisały tę wartość.</summary>
        public const string SharedPackCustomFull = "shared_pack_custom_full";

        /// <summary>
        /// Wpis zsynchronizowany z katalogowym mods.InstallPath — nie jest zestawem użytkownika.
        /// </summary>
        public const string Legacy = "legacy";

        /// <summary>
        /// Zestaw wstrzymany naprawą: stara instalacja usunięta, wpis czeka na ponowną instalację tej samej paczki.
        /// Nie jest gotowym zestawem, ale pozwala ponowić naprawę (także po restarcie aplikacji).
        /// </summary>
        public const string RepairInProgress = "repair_in_progress";

        internal static bool IsRepairInProgress(string? origin) =>
            string.Equals(origin, RepairInProgress, StringComparison.OrdinalIgnoreCase);

        public static bool IsUserPack(string? origin) =>
            string.Equals(origin, Manual, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(origin, SharedPack, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(origin, SharedPackCustomFull, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(origin, Clone, StringComparison.OrdinalIgnoreCase);
    }
}
