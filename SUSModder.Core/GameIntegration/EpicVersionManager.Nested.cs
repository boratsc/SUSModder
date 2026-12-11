namespace SUSModder.Core.GameIntegration
{
    public partial class EpicVersionManager
    {
        private class OwnedGame
        {
            public string app_name { get; set; } = string.Empty;
            public string app_title { get; set; } = string.Empty;
        }

        /// <summary>
        /// Stan zarejestrowanej w legendary ścieżki instalacji względem oczekiwanego katalogu gry.
        /// </summary>
        private enum RegisteredInstallPathStatus
        {
            /// <summary>Zarejestrowana ścieżka wskazuje na oczekiwany katalog gry.</summary>
            Matches,

            /// <summary>Brak wpisu instalacji w legendary (świeża instalacja).</summary>
            Missing,

            /// <summary>Zarejestrowana ścieżka wskazuje na inny katalog.</summary>
            Mismatch,

            /// <summary>Stan nieznany - pliku nie da się odczytać albo JSON jest uszkodzony.</summary>
            Unknown
        }

        /// <summary>
        /// Stan base_urls w konfiguracji legendary.
        /// </summary>
        private enum BaseUrlState
        {
            /// <summary>Adresy CDN są dostępne.</summary>
            Ready,

            /// <summary>
            /// Odświeżenie się nie powiodło, ale proces zakończył się czysto - próbujemy install
            /// z przypiętym manifestem tak jak wcześniej (HasBaseUrls może nie umieć odczytać
            /// konfiguracji, a legendary umie).
            /// </summary>
            Unavailable,

            /// <summary>
            /// Proces mógł przeżyć (timeout) - nie uruchamiamy kolejnych komend legendary.
            /// </summary>
            Uncertain
        }
    }
}
