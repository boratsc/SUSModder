using System;
using System.IO;
using System.Text.Json;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Data;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Services
{
    /// <summary>
    /// Zarządza ustawieniami użytkownika przechowywanymi w SQLite (przez IUserSettingsRepository).
    /// Te ustawienia NIE są nadpisywane podczas aktualizacji aplikacji.
    /// </summary>
    public class UserSettingsService
    {
        // Internal, nie readonly: szew dla testów, żeby flagi resetu fabrycznego nie lądowały w prawdziwym %APPDATA%.
        internal static string AppDataFolder = AppPaths.Roaming();

        // Internal, nie readonly: szew dla testów, żeby nie pisać version.json do katalogu bin.
        internal static string VersionFilePath = Path.Combine(AppContext.BaseDirectory, "version.json");

        private readonly IUserSettingsRepository? _repository;
        private UserSettings? _cachedSettings;
        private AppVersion? _cachedVersion;

        /// <summary>
        /// Domyślne repozytorium używane gdy tworzona jest instancja bez parametrów.
        /// Ustawiane przez App.axaml.cs podczas inicjalizacji.
        /// </summary>
        private static IUserSettingsRepository? _defaultRepository;

        /// <summary>
        /// Ustawia domyślne repozytorium dla wszystkich instancji tworzonych bez parametrów.
        /// </summary>
        public static void SetDefaultRepository(IUserSettingsRepository repository)
        {
            _defaultRepository = repository ?? throw new ArgumentNullException(nameof(repository));
        }

        /// <summary>
        /// Przywraca stan początkowy (brak domyślnego repozytorium). Przeznaczone wyłącznie
        /// dla testów jednostkowych, które nie mogą dotykać ustawień użytkownika.
        /// </summary>
        internal static void ResetDefaultRepositoryForTests() => _defaultRepository = null;

        /// <summary>
        /// Konstruktor bezparametrowy - używa repozytorium SQLite ustawionego przez <see cref="SetDefaultRepository"/>.
        /// </summary>
        public UserSettingsService() : this(_defaultRepository)
        {
        }

        /// <summary>
        /// Konstruktor z repozytorium SQLite.
        /// </summary>
        /// <param name="repository">Repozytorium ustawień (null = brak trwałego magazynu).</param>
        public UserSettingsService(IUserSettingsRepository? repository)
        {
            _repository = repository;
        }

        /// <summary>
        /// Czy używamy SQLite do przechowywania ustawień.
        /// </summary>
        private bool UseSqlite => _repository != null;

        /// <summary>
        /// Ścieżka do katalogu z danymi aplikacji w %APPDATA%
        /// </summary>
        public static string GetAppDataFolder() => AppDataFolder;

        /// <summary>
        /// Wczytuje ustawienia użytkownika z SQLite.
        /// </summary>
        public UserSettings LoadUserSettings()
        {
            if (_cachedSettings != null)
                return _cachedSettings.Copy();

            try
            {
                if (UseSqlite)
                {
                    var loaded = _repository!.LoadSettings().Copy();
                    _cachedSettings = loaded;
                    RunMigrations(loaded);
                    // Nieudany zapis migracji (np. konflikt) czyści cache; ustawienia z bazy nadal obowiązują.
                    _cachedSettings ??= loaded;
                    if (SanitizeModsInstallPathIfNeeded(_cachedSettings))
                        SaveUserSettings(_cachedSettings);
                }
                else
                {
                    // Zawsze ustawiane przez SetDefaultRepository w starcie aplikacji (App). Bez repozytorium
                    // nie ma trwałego magazynu — czytamy domyślne, ale nie zapisujemy do %APPDATA%.
                    _cachedSettings = new UserSettings();
                }

                return _cachedSettings.Copy();
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[UserSettingsService] Błąd wczytywania ustawień: {ex.Message}");
                _cachedSettings = null;
                throw;
            }
        }

        /// <summary>
        /// Zapisuje ustawienia użytkownika do SQLite.
        /// </summary>
        public void SaveUserSettings(UserSettings settings)
        {
            try
            {
                bool updateTelemetry = _cachedSettings == null || settings.TelemetryEnabled != _cachedSettings.TelemetryEnabled;
                if (UseSqlite)
                {
                    if (_repository is UserSettingsRepository sqliteRepository)
                    {
                        sqliteRepository.SaveSettings(settings);
                        _cachedSettings = sqliteRepository.LoadSettings().Copy();
                    }
                    else
                    {
                        var toSave = settings.Copy();
                        if (!updateTelemetry)
                            toSave.TelemetryEnabled = _repository!.LoadSettings().TelemetryEnabled;
                        _repository!.SaveSettings(toSave);
                        _cachedSettings = toSave.Copy();
                    }
                }
                else
                {
                    // Brak trwałego magazynu (poza startem aplikacji) — tylko cache w pamięci.
                    _cachedSettings = settings.Copy();
                }

            }
            catch (UserSettingsConflictException)
            {
                _cachedSettings = null;
                _repository?.ClearCache();
                throw;
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[UserSettingsService] Błąd zapisu ustawień: {ex.Message}");
                throw;
            }
        }

        /// <summary>
        /// Wczytuje informacje o wersji aplikacji z version.json.
        /// (NIE migruje do SQLite - version.json zostaje jako plik)
        /// </summary>
        public AppVersion LoadAppVersion()
        {
            if (_cachedVersion != null)
                return _cachedVersion;

            try
            {
                if (File.Exists(VersionFilePath))
                {
                    var json = File.ReadAllText(VersionFilePath);
                    _cachedVersion = JsonSerializer.Deserialize<AppVersion>(json) ?? new AppVersion();
                }
                else
                {
                    _cachedVersion = new AppVersion();
                    SaveAppVersion(_cachedVersion);
                }

                return _cachedVersion;
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[UserSettingsService] Błąd wczytywania wersji: {ex.Message}");
                _cachedVersion = new AppVersion();
                return _cachedVersion;
            }
        }

        /// <summary>
        /// Zapisuje informacje o wersji aplikacji do version.json.
        /// (NIE migruje do SQLite - version.json zostaje jako plik)
        /// </summary>
        public void SaveAppVersion(AppVersion version)
        {
            try
            {
                var json = JsonSerializer.Serialize(version, JsonPresets.Indented);
                File.WriteAllText(VersionFilePath, json);

                _cachedVersion = version;
                AppDiagnostics.Write($"[UserSettingsService] Zapisano wersję do: {VersionFilePath}");
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[UserSettingsService] Błąd zapisu wersji: {ex.Message}");
                throw;
            }
        }

        /// <summary>
        /// Zapisuje ostatnią widzianą wersję changeloga (co nowego).
        /// </summary>
        public void SaveLastSeenVersion(string version)
        {
            UpdateUserSetting(s => s.LastSeenVersion = version);
        }

        /// <summary>
        /// Aktualizuje pojedyncze pole w ustawieniach użytkownika.
        /// </summary>
        public void UpdateUserSetting(Action<UserSettings> updateAction)
        {
            var settings = LoadUserSettings();
            updateAction(settings);
            SaveUserSettings(settings);
        }

        /// <summary>
        /// Aktualizuje pole tylko jeśli aktualna wartość jest pusta.
        /// </summary>
        public void UpdateIfEmpty(Func<UserSettings, string?> getCurrentValue, Action<UserSettings, string> setValue, string? newValue)
        {
            if (string.IsNullOrWhiteSpace(newValue))
                return;

            var settings = LoadUserSettings();
            var current = getCurrentValue(settings);
            if (!string.IsNullOrWhiteSpace(current))
                return;

            setValue(settings, newValue);
            SaveUserSettings(settings);
        }

        /// <summary>
        /// Resetuje cache - używaj po aktualizacji aplikacji.
        /// </summary>
        public void ClearCache()
        {
            _cachedSettings = null;
            _cachedVersion = null;

            if (UseSqlite)
            {
                _repository!.ClearCache();
            }
        }

        /// <summary>
        /// Uruchamia migracje konfiguracji użytkownika po aktualizacji aplikacji.
        /// Każda migracja jest identyfikowana przez SettingsVersion.
        /// Błąd zapisu jest tylko logowany (fail-safe): aplikacja działa na wczytanych ustawieniach z zastosowaną
        /// migracją w pamięci, a w bazie zostaje stara SettingsVersion, więc migracja powtórzy się przy kolejnym starcie.
        /// </summary>
        private void RunMigrations(UserSettings settings)
        {
            try
            {
                bool changed = false;

                // Migration 1 (v2.4.0): Domyślnie włącz opcje system tray
                while (settings.SettingsVersion < 1)
                {
                    AppDiagnostics.Write("[UserSettingsService] Migracja ustawień do wersji 1: włączanie domyślnych opcji tray");

                    if (!settings.MinimizeToTray)
                    {
                        settings.MinimizeToTray = true;
                        changed = true;
                    }
                    if (!settings.ShowQuickLaunchInTray)
                    {
                        settings.ShowQuickLaunchInTray = true;
                        changed = true;
                    }

                    settings.SettingsVersion = 1;
                    changed = true;
                }

                // --- przyszłe migracje (SettingsVersion < 2, < 3, ...) dodawać tutaj ---

                if (changed)
                {
                    SaveUserSettings(settings);
                    AppDiagnostics.Write($"[UserSettingsService] Migracja ustawień zakończona (SettingsVersion={settings.SettingsVersion})");
                }
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[UserSettingsService] Błąd migracji ustawień (zostanie ponowiona przy następnym starcie): {ex.Message}");
            }
        }

        /// <summary>
        /// Naprawia nieprawidłowy mods_install_path (np. folder gry Steam) i zapisuje domyślną ścieżkę.
        /// </summary>
        internal bool SanitizeModsInstallPathIfNeeded(UserSettings settings)
        {
            if (string.IsNullOrWhiteSpace(settings.ModsInstallPath))
                return false;

            var validation = ModsInstallPathGuard.Validate(settings.ModsInstallPath, probeWriteAccess: false);
            if (validation.IsValid)
                return false;

            var correctedPath = PathSettings.DefaultModsPath;
            AppDiagnostics.Write(
                $"[UserSettingsService] Korekta mods_install_path: '{settings.ModsInstallPath}' -> '{correctedPath}' ({validation.ErrorCode})");

            settings.ModsInstallPath = correctedPath;
            PathSettings.RefreshSettings();
            return true;
        }

    }
}
