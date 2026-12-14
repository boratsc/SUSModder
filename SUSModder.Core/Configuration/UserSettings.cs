using System.Text.Json.Serialization;

namespace SUSModder.Core.Configuration
{
    /// <summary>
    /// Ustawienia użytkownika przechowywane w SQLite (tabela user_settings).
    /// Te ustawienia NIE są nadpisywane podczas aktualizacji aplikacji.
    /// </summary>
    public class UserSettings
    {
        /// <summary>
        /// Migawka wartości odczytanych z SQLite. Pozwala zapisać tylko pola zmienione od odczytu
        /// i wykryć konflikt (compare-and-set); nie jest serializowana, bo jest członem wewnętrznym.
        /// </summary>
        internal Dictionary<string, object?>? SqliteBaseline { get; set; }

        /// <summary>
        /// Surowe wartości kolumn z SQLite (przed normalizacją w <see cref="SqliteBaseline"/>) - warunek
        /// compare-and-set musi porównywać to, co faktycznie leży w bazie.
        /// </summary>
        internal Dictionary<string, object?>? SqliteRawBaseline { get; set; }

        internal UserSettings Copy()
        {
            var copy = (UserSettings)MemberwiseClone();
            copy.SqliteBaseline = SqliteBaseline == null ? null : new(SqliteBaseline);
            copy.SqliteRawBaseline = SqliteRawBaseline == null ? null : new(SqliteRawBaseline);
            return copy;
        }

        /// <summary>
        /// Tryb gry: "steam" lub "epic" (pusty = nie wybrano, wymusza dialog wyboru)
        /// </summary>
        [JsonPropertyName("mode")]
        public string Mode { get; set; } = string.Empty;

        /// <summary>
        /// ID ostatniego uruchomienia
        /// </summary>
        [JsonPropertyName("lastLaunchId")]
        public int LastLaunchId { get; set; } = 0;

        /// <summary>
        /// Motyw aplikacji: "dark", "light", "pink", "glass"
        /// </summary>
        [JsonPropertyName("theme")]
        public string Theme { get; set; } = "dark";

        /// <summary>
        /// Wymusza nieprzezroczysty fallback w motywie Szklany (lepsza czytelność / dostępność).
        /// </summary>
        [JsonPropertyName("glassReduceTransparency")]
        public bool GlassReduceTransparency { get; set; } = false;

        /// <summary>
        /// Język aplikacji (jeśli pusty - automatyczna detekcja)
        /// </summary>
        [JsonPropertyName("language")]
        public string Language { get; set; } = string.Empty;

        /// <summary>
        /// Czy telemetria jest włączona
        /// </summary>
        [JsonPropertyName("telemetryEnabled")]
        public bool TelemetryEnabled { get; set; } = true;

        /// <summary>
        /// Ścieżka instalacji modów (jeśli pusta - użyj DefaultModsPath)
        /// </summary>
        [JsonPropertyName("modsInstallPath")]
        public string ModsInstallPath { get; set; } = string.Empty;

        /// <summary>
        /// Czy użytkownik zaakceptował licencję (dla pierwszego uruchomienia)
        /// </summary>
        [JsonPropertyName("licenseAccepted")]
        public bool LicenseAccepted { get; set; } = false;

        /// <summary>
        /// Data pierwszego uruchomienia (dla statystyk)
        /// </summary>
        [JsonPropertyName("firstRunDate")]
        public string FirstRunDate { get; set; } = string.Empty;

        /// <summary>
        /// Kanał aktualizacji: "release" (stabilne wydania) lub "beta" (wersje testowe)
        /// </summary>
        [JsonPropertyName("updateChannel")]
        public string UpdateChannel { get; set; } = "release";

        /// <summary>
        /// Ostatnio wykryta ścieżka do Vanilla Among Us (katalog zawierający Among Us.exe)
        /// </summary>
        [JsonPropertyName("vanillaInstallPath")]
        public string VanillaInstallPath { get; set; } = string.Empty;

        /// <summary>
        /// Podpis zestawu antywirusów, dla którego użytkownik potwierdził ostrzeżenie.
        /// Gdy wykryty zestaw się zmieni, ostrzeżenie powinno zostać pokazane ponownie.
        /// </summary>
        [JsonPropertyName("antivirusWarningAcknowledgedSignature")]
        public string AntivirusWarningAcknowledgedSignature { get; set; } = string.Empty;

        /// <summary>
        /// Ostatnia wersja aplikacji, którą użytkownik widział w changelogu.
        /// Puste = nigdy nie pokazano. Służy do wyświetlania "Co nowego" po aktualizacji.
        /// </summary>
        [JsonPropertyName("lastSeenVersion")]
        public string LastSeenVersion { get; set; } = string.Empty;

        /// <summary>
        /// Czy minimalizować do zasobnika systemowego zamiast zamykania aplikacji.
        /// Domyślnie włączone od wersji 2.4.0 (migracja: UserSettingsService.RunMigrations).
        /// </summary>
        [JsonPropertyName("minimizeToTray")]
        public bool MinimizeToTray { get; set; } = true;

        /// <summary>
        /// Czy pokazywać szybkie uruchamianie (3 ostatnie mody) w menu zasobnika.
        /// Domyślnie włączone od wersji 2.4.0 (migracja: UserSettingsService.RunMigrations).
        /// </summary>
        [JsonPropertyName("showQuickLaunchInTray")]
        public bool ShowQuickLaunchInTray { get; set; } = true;

        /// <summary>
        /// Czy czat społeczności ma być zakotwiczony jako osobna kolumna.
        /// </summary>
        [JsonPropertyName("chatAnchored")]
        public bool ChatAnchored { get; set; } = false;

        /// <summary>
        /// Czy dymek informacyjny przy pierwszym minimalizowaniu został już pokazany.
        /// </summary>
        [JsonPropertyName("trayFirstMinimizeShown")]
        public bool TrayFirstMinimizeShown { get; set; } = false;

        /// <summary>
        /// Wersja schematu ustawień. Używana do migracji przy aktualizacjach.
        /// 0 = brak/niewersjonowany, 1 = pierwsza wersjonowana migracja (v2.4.0: domyślnie włączone tray).
        /// </summary>
        [JsonPropertyName("settingsVersion")]
        public int SettingsVersion { get; set; } = 0;

        /// <summary>
        /// ID aktywnego serwera Discord dla SUSTATS (GuildId).
        /// Ustawiane po wyborze serwera w UI. Null = brak wybranego serwera.
        /// Mapowane na kolumnę active_sustats_guild_id w SQLite.
        /// </summary>
        [JsonPropertyName("activeSustatsGuildId")]
        public string? ActiveSustatsGuildId { get; set; }

        /// <summary>
        /// Czy pokazywać opcje udostępniania zestawów modów.
        /// </summary>
        [JsonPropertyName("modPacksEnabled")]
        public bool ModPacksEnabled { get; set; } = true;

        /// <summary>
        /// Czy po deep linku od razu pokazywać instalację (bez dodatkowego kroku — nadal wymaga potwierdzenia w preview).
        /// </summary>
        [JsonPropertyName("modPacksAutoInstall")]
        public bool ModPacksAutoInstall { get; set; } = false;

        /// <summary>
        /// Ostatnio użyty nick autora przy udostępnianiu zestawu modów.
        /// </summary>
        [JsonPropertyName("modPackShareCreatorName")]
        public string ModPackShareCreatorName { get; set; } = string.Empty;

        /// <summary>
        /// Ostatnio użyty link Discord przy udostępnianiu zestawu modów.
        /// </summary>
        [JsonPropertyName("modPackShareDiscordInvite")]
        public string ModPackShareDiscordInvite { get; set; } = string.Empty;

        /// <summary>
        /// Czy pobierać Among Us vanilla przez DepotDownloader (Steam) zamiast paczek 7z SUSModder.
        /// Domyślnie wyłączone — funkcja eksperymentalna.
        /// </summary>
        [JsonPropertyName("preferDepotDownloader")]
        public bool PreferDepotDownloader { get; set; } = false;

        /// <summary>
        /// Tryb deweloperski (dodatkowe opcje diagnostyczne w UI).
        /// </summary>
        [JsonPropertyName("developerMode")]
        public bool DeveloperMode { get; set; } = false;

        /// <summary>
        /// UTC ISO-8601 czasu zamknięcia belki wsparcia (suppi.pl). Puste = nigdy nie zamknięto.
        /// Belka wraca po 7 dniach.
        /// </summary>
        [JsonPropertyName("supportBannerDismissedAt")]
        public string SupportBannerDismissedAt { get; set; } = string.Empty;

        /// <summary>
        /// Wersja zasad czatu, którą użytkownik już zobaczył i potwierdził.
        /// 0 = nigdy nie pokazano. Porównywane z <c>CommunityChatRules.Version</c>.
        /// To znacznik zapoznania się, nie formalna zgoda prawna.
        /// </summary>
        [JsonPropertyName("chatRulesAcknowledgedVersion")]
        public int ChatRulesAcknowledgedVersion { get; set; } = 0;

        /// <summary>
        /// Wersja obsłużonej propozycji diagnostyki środowiska; 0 = nigdy nie pokazano.
        /// „Pomiń” i ukończenie ustawiają bieżącą wersję; nie potwierdza ostrzeżeń AV.
        /// </summary>
        [JsonPropertyName("environmentCheckPromptVersion")]
        public int EnvironmentCheckPromptVersion { get; set; } = 0;

        [JsonPropertyName("chatReadWatermarkUnixMs")]
        public long ChatReadWatermarkUnixMs { get; set; } = 0;

        /// <summary>
        /// Czy legendary.exe ma używać przypiętej, przetestowanej wersji (true),
        /// czy wydania wybranego ręcznie (false). Wybór ręczny przeżywa aktualizację aplikacji.
        /// </summary>
        [JsonPropertyName("legendaryUsePinned")]
        public bool LegendaryUsePinned { get; set; } = true;

        /// <summary>Źródło ręcznie wybranego wydania: "Upstream" albo "Heroic" (puste = brak wyboru).</summary>
        [JsonPropertyName("legendaryReleaseSource")]
        public string LegendaryReleaseSource { get; set; } = string.Empty;

        /// <summary>Tag ręcznie wybranego wydania (np. "0.21.1").</summary>
        [JsonPropertyName("legendaryReleaseTag")]
        public string LegendaryReleaseTag { get; set; } = string.Empty;

        /// <summary>Asset ręcznie wybranego wydania (jawna nazwa pliku Windows x64).</summary>
        [JsonPropertyName("legendaryReleaseAsset")]
        public string LegendaryReleaseAsset { get; set; } = string.Empty;

        /// <summary>SHA-256 ręcznie wybranego wydania (z digestu assetu w API GitHub).</summary>
        [JsonPropertyName("legendaryReleaseSha256")]
        public string LegendaryReleaseSha256 { get; set; } = string.Empty;

        /// <summary>
        /// Sortowanie listy modów w katalogu (nazwa opcji ModSortOption z warstwy UI).
        /// Domyślnie "PopularityDesc"; nieznana/pusta wartość = domyślna.
        /// </summary>
        [JsonPropertyName("modListSort")]
        public string ModListSort { get; set; } = "PopularityDesc";
    }
}
