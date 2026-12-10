using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using SUSModder.ViewModels;
using SUSModder.Views;
using SUSModder.Services;
using SUSModder.Services.Localization;
using SUSModder.Core.Api;
using SUSModder.Core.Services;
using SUSModder.Core.Services.Localization;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Diagnostics.Environment;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Services.Discord;
using SUSModder.Core.Utilities;
using SUSModder.ViewModels.Helpers;

namespace SUSModder;

/// <summary>
/// Prosta implementacja IDiagnosticsOutput dla startu aplikacji (przed inicjalizacją UI).
/// Przekierowuje komunikaty do Debug.WriteLine.
/// </summary>
internal class DebugDiagnosticsOutput : IDiagnosticsOutput
{
    public static readonly DebugDiagnosticsOutput Instance = new();
    public void Write(string message) => System.Diagnostics.Debug.WriteLine($"[App/Diag] {message}");
}

public partial class App : Application
{
    /// <summary>Deep link susmodder://pack/... przekazany przy starcie (Program.Main).</summary>
    public static string? PendingModPackCode { get; set; }
    public static bool PendingModPackAutoInstall { get; set; }

    private SplashWindow? _splashWindow;
    private static ServiceProvider? _serviceProvider;
    private TelemetryService? _telemetryService;
    private DatabaseService? _databaseService;
    private UserSettingsService? _dbUserSettingsService;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
#if DEBUG
        // Bridge for the standalone Avalonia Developer Tools (F12 in DEBUG).
        // Replaces the legacy Avalonia.Diagnostics AttachDevTools() integration.
        this.AttachDeveloperTools();
#endif
        ConfigureServices();
    }

    private void ConfigureServices()
    {
        var services = new ServiceCollection();

        // Zbuduj IConfiguration raz i zarejestruj jako singleton
        var exeDir = SUSModder.Core.Utilities.ApplicationPaths.GetApplicationDirectory();
        var appSettingsPath = Path.Combine(exeDir, "appsettings.json");
        var configuration = new ConfigurationBuilder()
            .AddJsonFile(appSettingsPath, optional: false, reloadOnChange: true)
            .Build();
        services.AddSingleton<IConfiguration>(configuration);

        // Rejestracja serwisu powiadomień toast
        services.AddSingleton<ToastService>();

        // Rejestracja DatabaseService i repozytoriów SQLite
        services.AddSingleton<DatabaseService>();
        services.AddSingleton<IUserSettingsRepository>(sp =>
        {
            var db = sp.GetRequiredService<DatabaseService>();
            return new UserSettingsRepository(db);
        });
        services.AddSingleton<IModRepository>(sp =>
        {
            var db = sp.GetRequiredService<DatabaseService>();
            var api = sp.GetRequiredService<ISUSModderApiClient>();
            return new ModRepository(db, api);
        });
        services.AddSingleton<CatalogSyncStateRepository>(sp =>
        {
            var db = sp.GetRequiredService<DatabaseService>();
            return new CatalogSyncStateRepository(db);
        });
        services.AddSingleton<CompatibilityCacheRepository>(sp =>
        {
            var db = sp.GetRequiredService<DatabaseService>();
            return new CompatibilityCacheRepository(db);
        });
        services.AddSingleton<FavoriteModsRepository>(sp =>
            new FavoriteModsRepository(sp.GetRequiredService<DatabaseService>()));
        services.AddSingleton<IconAssignmentRepository>(sp =>
            new IconAssignmentRepository(sp.GetRequiredService<DatabaseService>()));
        services.AddSingleton<SUSModder.Core.Storage.StorageSizeMeasurementService>(_ =>
            new SUSModder.Core.Storage.StorageSizeMeasurementService());
        services.AddSingleton<CatalogSyncService>(sp => new CatalogSyncService(
            sp.GetRequiredService<ISUSModderApiClient>(),
            sp.GetRequiredService<IModRepository>(),
            sp.GetRequiredService<CatalogSyncStateRepository>(),
            sp.GetRequiredService<CompatibilityCacheRepository>(),
            sp.GetRequiredService<IDiagnosticsOutput>(),
            sp.GetRequiredService<IconAssignmentRepository>()));
        services.AddSingleton<CompatibilityService>(sp =>
        {
            var api = sp.GetRequiredService<ISUSModderApiClient>();
            var diag = sp.GetRequiredService<IDiagnosticsOutput>();
            var cache = sp.GetRequiredService<CompatibilityCacheRepository>();
            return new CompatibilityService(diag, api, cache);
        });
        services.AddSingleton<TouConfigRepository>(sp =>
        {
            var db = sp.GetRequiredService<DatabaseService>();
            return new TouConfigRepository(db);
        });
        services.AddSingleton<IModInstanceRepository>(sp =>
        {
            var db = sp.GetRequiredService<DatabaseService>();
            return new ModInstanceRepository(db);
        });

        // Rejestracja serwisu lokalizacji
        services.AddSingleton<ILocalizationService>(sp =>
        {
            var locService = new LocalizationService();

            // Odczytaj zapisany język z user settings (JSON fallback przed inicjalizacją bazy)
            var userSettingsService = new UserSettingsService();
            var userSettings = userSettingsService.LoadUserSettings();
            var savedLanguage = userSettings.Language;

            // Jeśli język jest ustawiony i dostępny, użyj go
            if (!string.IsNullOrEmpty(savedLanguage) && locService.IsCultureAvailable(savedLanguage))
            {
                locService.ChangeCulture(savedLanguage);
            }
            // W przeciwnym razie pozostaw domyślny język "pl" z LocalizationService

            return locService;
        });

        // Rejestracja diagnostyki
        services.AddSingleton<IDiagnosticsOutput>(_ => DebugDiagnosticsOutput.Instance);

        // Selektor wersji legendary.exe (Settings, tylko Epic).
        // UI używa kontraktu Core bezpośrednio — bez adaptera i lustrzanych typów.
        services.AddSingleton<SUSModder.Core.GameIntegration.ILegendaryVersionProvider>(
            sp => new SUSModder.Core.GameIntegration.LegendaryVersionService(
                sp.GetRequiredService<IUserSettingsRepository>(),
                httpClient: null,
                sp.GetRequiredService<IDiagnosticsOutput>()));

        services.AddSingleton<ISUSModderApiClient>(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var diag = sp.GetRequiredService<IDiagnosticsOutput>();
            return new SUSModderApiClient(config, diag);
        });

        services.AddSingleton<ModSecurityScanService>(sp =>
        {
            var api = sp.GetRequiredService<ISUSModderApiClient>();
            var diag = sp.GetRequiredService<IDiagnosticsOutput>();
            var modRepo = sp.GetRequiredService<IModRepository>();
            return new ModSecurityScanService(api, diag, modRepo);
        });

        services.AddSingleton<ConfigService>();
        services.AddSingleton<DllModificationService>();
        services.AddSingleton<IDllModInstanceInstaller, DllModificationServiceInstanceInstaller>();
        services.AddSingleton<IFullModInstanceInstaller>(sp =>
            new PlatformFullModInstanceInstaller(sp.GetRequiredService<IConfiguration>()));
        services.AddSingleton<ModInstanceInstaller>(sp => new ModInstanceInstaller(
            sp.GetRequiredService<IModInstanceRepository>(),
            sp.GetRequiredService<IFullModInstanceInstaller>(),
            sp.GetRequiredService<IDllModInstanceInstaller>()));

        // Rejestracja IHardwareIdProvider
        services.AddSingleton<IHardwareIdProvider, WindowsHardwareIdProvider>();

        // Rejestracja globalnego komunikatora (adapter istniejącego API v2, stały kanał modId=1)
        services.AddSingleton<ICommunityChatService>(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var diag = sp.GetRequiredService<IDiagnosticsOutput>();
            var hwid = sp.GetRequiredService<IHardwareIdProvider>();
            var api = sp.GetRequiredService<ISUSModderApiClient>();
            return new CommunityChatService(config, diag, hwid, api);
        });
        services.AddSingleton<IChatReadStateStore>(sp =>
            new UserSettingsChatReadStateStore(new UserSettingsService(
                sp.GetRequiredService<IUserSettingsRepository>())));

        // Mod Pack Sharing
        services.AddSingleton<IModPackService>(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var diag = sp.GetRequiredService<IDiagnosticsOutput>();
            var hwid = sp.GetRequiredService<IHardwareIdProvider>();
            var api = sp.GetRequiredService<ISUSModderApiClient>();
            return new ModPackService(config, diag, hwid, api);
        });

        // Rejestracja OAuthLoopbackListener dla Discord OAuth2 flow
        services.AddSingleton<OAuthLoopbackListener>();

        // Rejestracja serwisów Discord OAuth2 (Core)
        services.AddSingleton<DiscordAuthRepository>(sp =>
        {
            var db = sp.GetRequiredService<DatabaseService>();
            return new DiscordAuthRepository(db);
        });
        services.AddSingleton<ISustatsCredentialsRepository>(sp =>
        {
            var db = sp.GetRequiredService<DatabaseService>();
            return new SustatsCredentialsRepository(db);
        });
        services.AddSingleton<DiscordOAuthService>(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var authRepo = sp.GetRequiredService<DiscordAuthRepository>();
            var diag = sp.GetRequiredService<IDiagnosticsOutput>();
            return new DiscordOAuthService(config, authRepo, diag);
        });
        services.AddSingleton<ClairDiscordService>(sp =>
        {
            var config = sp.GetRequiredService<IConfiguration>();
            var diag = sp.GetRequiredService<IDiagnosticsOutput>();
            return new ClairDiscordService(config, diag);
        });

        _serviceProvider = services.BuildServiceProvider();
        SUSModderApiClientProvider.SetDefault(_serviceProvider.GetRequiredService<ISUSModderApiClient>());
        CatalogSyncServiceProvider.SetDefault(_serviceProvider.GetRequiredService<CatalogSyncService>());
    }

    /// <summary>
    /// Pobiera serwis z DI container.
    /// </summary>
    public static T GetService<T>() where T : class
    {
        return _serviceProvider?.GetService<T>()
            ?? throw new InvalidOperationException($"Service {typeof(T)} not registered in DI container");
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Show splash screen immediately
            _splashWindow = new SplashWindow();
            desktop.MainWindow = _splashWindow;
            _splashWindow.Show();

            // Start async initialization in background
            Task.Run(async () => await InitializeApplicationAsync(desktop));
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async Task InitializeApplicationAsync(IClassicDesktopStyleApplicationLifetime desktop)
    {
        // 3.1: inventory is read-only until cleanup shares identity/activity protection with installers.
        // Do not recursively delete workspaces belonging to another running instance at startup.
        bool mainWindowShown = false;

        try
        {
            ApplicationFactoryResetService.CompletePendingApplicationDataResetIfNeeded();

            var forceOnboardingFlagPath = ApplicationFactoryResetService.ForceOnboardingFlagPath;
            var forceOnboarding = File.Exists(forceOnboardingFlagPath);

            // KROK 0: Inicjalizacja bazy danych SQLite (przed ustawieniami)
            _splashWindow?.UpdateProgress(0.0, "Inicjalizacja bazy danych...");
            _databaseService = _serviceProvider?.GetService<DatabaseService>();
            if (_databaseService != null)
            {
                await _databaseService.InitializeAsync();
                System.Diagnostics.Debug.WriteLine("[App] Baza danych SQLite zainicjalizowana.");

                // Ustaw repozytoria w ConfigManager (migracja z JSON na SQLite)
                var modRepo = _serviceProvider?.GetService<IModRepository>();
                if (modRepo != null)
                {
                    ConfigManager.SetRepository(modRepo);
                    System.Diagnostics.Debug.WriteLine("[App] ConfigManager -> SQLite repository set.");
                }

                var touRepo = _serviceProvider?.GetService<TouConfigRepository>();
                if (touRepo != null)
                {
                    ConfigManager.SetTouConfigRepository(touRepo);
                    System.Diagnostics.Debug.WriteLine("[App] ConfigManager -> TouConfig repository set.");
                }
            }

            // Utwórz UserSettingsService z repozytorium SQLite (po inicjalizacji bazy)
            var userSettingsRepo = _serviceProvider?.GetService<IUserSettingsRepository>();
            _dbUserSettingsService = userSettingsRepo != null
                ? new UserSettingsService(userSettingsRepo)
                : new UserSettingsService();

            // Ustaw domyślne repozytorium, aby wszystkie nowe UserSettingsService() używały SQLite
            if (userSettingsRepo != null)
            {
                UserSettingsService.SetDefaultRepository(userSettingsRepo);
                System.Diagnostics.Debug.WriteLine("[App] UserSettingsService default repository set (SQLite).");
            }

            await _splashWindow?.AnimateProgressAsync(0.1)!;

            // KROK 1.5: Sprawdź czy język jest ustawiony, jeśli nie - pokaż dialog wyboru języka
            var userSettingsService = _dbUserSettingsService;
            if (forceOnboarding)
            {
                userSettingsService.UpdateUserSetting(settings => settings.Language = string.Empty);
            }

            var currentLanguage = userSettingsService.LoadUserSettings().Language;

            // Singleton lokalizacji mógł powstać wcześniej (splash) i odczytać ustawienia przed
            // SetDefaultRepository, więc widzi pusty język. Zastosuj zapisany, obsługiwany język
            // na Dispatcherze, aby poinformować już związane kontrolki. Pusty/nieobsługiwany -> PL.
            if (!string.IsNullOrEmpty(currentLanguage))
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    var localization = _serviceProvider?.GetService<ILocalizationService>();
                    if (localization != null)
                    {
                        StartupCultureApplier.ApplySavedCulture(localization, currentLanguage);
                    }
                });
            }

            if (string.IsNullOrEmpty(currentLanguage))
            {
                // Język nie jest ustawiony - pokaż dialog wyboru
                string? selectedLanguage = null;
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var languageDialog = new LanguageSelectionDialog();
                    selectedLanguage = await languageDialog.ShowDialog<string>(_splashWindow);
                });

                // Jeśli użytkownik zamknął dialog bez wyboru, użyj polskiego jako domyślnego
                if (string.IsNullOrEmpty(selectedLanguage))
                {
                    userSettingsService.UpdateUserSetting(settings => settings.Language = "pl");
                }

                // Dialog języka zapisuje ustawienia przez inny UserSettingsService (inna instancja).
                // Odśwież cache bieżącej instancji, aby odczytać aktualną wartość z pliku.
                userSettingsService.ClearCache();
            }

            // KROK 1.6: Sprawdź czy platforma jest ustawiona, jeśli nie - pokaż dialog wyboru platformy
            if (forceOnboarding)
            {
                userSettingsService.UpdateUserSetting(settings => settings.Mode = string.Empty);
            }

            var currentMode = userSettingsService.LoadUserSettings().Mode;
            var firstSetupCompletedThisSession = false;
            if (forceOnboarding || string.IsNullOrEmpty(currentMode))
            {
                // Platforma nie jest ustawiona - pokaż dialog wyboru (wymagany wybór!)
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var platformDialog = new PlatformSelectionDialog();
                    await platformDialog.ShowDialog<string>(_splashWindow);
                });

                // Dialog platformy zapisuje ustawienia przez inny UserSettingsService (inna instancja).
                // Odśwież cache bieżącej instancji przed walidacją wyniku.
                userSettingsService.ClearCache();

                // Wymagany wybór: jeśli nadal pusto (np. zamknięto dialog), zamknij aplikację.
                currentMode = userSettingsService.LoadUserSettings().Mode;
                if (string.IsNullOrWhiteSpace(currentMode))
                {
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktopLifetime)
                            desktopLifetime.Shutdown();
                        else
                            Environment.Exit(0);
                    });
                    return;
                }

                // Pierwsza konfiguracja (język + platforma) została ukończona w tym przebiegu.
                firstSetupCompletedThisSession = true;
            }

            if (forceOnboarding)
            {
                try
                {
                    File.Delete(forceOnboardingFlagPath);
                }
                catch
                {
                    // Flaga zostanie usunięta przy kolejnym poprawnym starcie.
                }
            }

            // KROK 1.7: Jeśli tryb Epic – zweryfikuj logowanie (pobierz legendary jeśli trzeba).
            // Uwaga: tryb może się tu zmienić (user wybiera Steam albo zamyka aplikację),
            // dlatego po tym kroku czytamy tryb PONOWNIE z ustawień.
            var modeBeforeAuth = userSettingsService.LoadUserSettings().Mode;
            if (string.Equals(modeBeforeAuth, "epic", StringComparison.OrdinalIgnoreCase))
            {
                await HandleEpicAuthenticationAsync(userSettingsService);
            }

            // KROK 1.8: Aktualizacja wersji legendary.exe w tle — tylko gdy tryb Epic
            // został OSTATECZNIE potwierdzony (po odrzuceniu logowania może być Steam).
            // Aktualizacja respektuje świadomy wybór ręczny i nie nadpisuje go przypiętą wersją.
            var finalMode = userSettingsService.LoadUserSettings().Mode;
            if (string.Equals(finalMode, "epic", StringComparison.OrdinalIgnoreCase))
            {
                SUSModder.Core.GameIntegration.LegendaryBackgroundUpdater.Schedule(
                    finalMode,
                    _serviceProvider?.GetService<SUSModder.Core.GameIntegration.ILegendaryVersionProvider>(),
                    _serviceProvider?.GetService<IDiagnosticsOutput>());
            }

            // KROK 2: Inicjalizacja ConsoleLogger (20%)
            _splashWindow?.UpdateProgress(0.1, "Uruchamianie logowania...");
            await Dispatcher.UIThread.InvokeAsync(() => ConsoleLogger.Initialize());

            // Telemetria jest teraz inicjalizowana po pokazaniu MainWindow (Point 1 optymalizacji)

            await _splashWindow?.AnimateProgressAsync(0.2)!;

            // KROK 3: Tworzenie MainWindow i ViewModel (40%)
            _splashWindow?.UpdateProgress(0.2, "Ładowanie interfejsu...");
            MainWindow? mainWindow = null;
            MainWindowViewModel? viewModel = null;

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                viewModel = new MainWindowViewModel();
                mainWindow = new MainWindow(viewModel);
            });

            // Inicjalizuj ciężkie serwisy w tle (ClearEpicLogsOnStartup itd.)
            if (viewModel != null)
            {
                _ = viewModel.InitializeServicesAsync();
            }

            await _splashWindow?.AnimateProgressAsync(0.4)!;

            if (mainWindow == null || viewModel == null)
            {
                throw new InvalidOperationException("Nie udało się utworzyć MainWindow lub ViewModel");
            }

            // KROK 4: Asynchroniczna inicjalizacja danych w ViewModel (90%)
            _splashWindow?.UpdateProgress(0.4, "Ładowanie konfiguracji...");
            await viewModel.InitializeApplicationAsync((progress, status) =>
            {
                // Callback do aktualizacji progressu (0.0 - 1.0 mapowane na 40% - 90%)
                var mappedProgress = 0.4 + (progress * 0.5);
                _splashWindow?.UpdateProgress(mappedProgress, status);
            });
            await _splashWindow?.AnimateProgressAsync(0.9)!;

            // KROK 5: Zamiana okien (100%)
            _splashWindow?.UpdateProgress(0.9, "Finalizacja...");
            await _splashWindow?.AnimateProgressAsync(1.0)!;

            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                desktop.MainWindow = mainWindow;
                mainWindow.Show();
                mainWindowShown = true;

                // Zamknij splash z fade out
                if (_splashWindow != null)
                {
                    await _splashWindow.CloseWithFadeAsync();
                }

                // Inicjalizuj SystemTrayService po pokazaniu MainWindow
                mainWindow.InitializeSystemTray();
                // Podepnij podpięcie aktualizacji modów w tray
                mainWindow.UpdateTrayModsList();

                // Po załadowaniu głównego okna uruchom zadania post-startowe.
                _ = RunPostStartupTasksAsync(mainWindow, viewModel, userSettingsService, firstSetupCompletedThisSession);

                // IPC: druga instancja może przekazać susmodder://pack/...
                viewModel.StartModPackDeepLinkServer();

                // Deep link mod pack (susmodder://pack/CODE) z argumentów startowych
                if (!string.IsNullOrEmpty(PendingModPackCode))
                {
                    var code = PendingModPackCode;
                    var auto = PendingModPackAutoInstall;
                    PendingModPackCode = null;
                    PendingModPackAutoInstall = false;
                    _ = viewModel.HandlePendingModPackDeepLinkAsync(code, auto);
                }

                // Inicjalizuj telemetrię i wyślij heartbeat w tle (tylko Windows)
                // Przeniesione z KROK 2 - WMI queries w HardwareIdProvider trwają 1-5s
                if (OperatingSystem.IsWindows())
                {
                    _ = Task.Run(InitializeTelemetryAndSendHeartbeatAsync);
                }
            });

            // Hook do zamknięcia aplikacji - wyślij końcowy heartbeat (tylko Windows)
            if (OperatingSystem.IsWindows())
            {
                desktop.ShutdownRequested += OnShutdownRequested;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Błąd podczas inicjalizacji aplikacji: {ex.Message}");

            string? logPath = null;
            try
            {
                var directory = Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "SUSModder");
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, "error.log");
                File.AppendAllText(path, $"{DateTimeOffset.Now:O} {ex}{System.Environment.NewLine}");
                logPath = path;
            }
            catch (Exception logError)
            {
                Debug.WriteLine($"[Startup] Could not write error log: {logError}");
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                try
                {
                    ILocalizationService? localization;
                    try
                    {
                        localization = _serviceProvider?.GetService<ILocalizationService>();
                    }
                    catch (Exception localizationError)
                    {
                        Debug.WriteLine($"[Startup] Could not load saved language: {localizationError}");
                        localization = null;
                    }
                    localization ??= new LocalizationService();
                    var message = mainWindowShown
                        ? logPath != null
                            ? localization.GetFormatted("Errors.StartupPartialWithLog", logPath)
                            : localization.Get("Errors.StartupPartialNoLog")
                        : logPath != null
                            ? localization.GetFormatted("Errors.StartupFailedWithLog", logPath)
                            : localization.Get("Errors.StartupFailedNoLog");
                    if (OperatingSystem.IsWindows())
                        MessageBoxW(IntPtr.Zero, message, "SUSModder", mainWindowShown ? 0x00002030u : 0x00002010u);
                    else
                        Console.Error.WriteLine(message);
                }
                catch (Exception displayError)
                {
                    Debug.WriteLine($"[Startup] Could not show error: {displayError}");
                }
                finally
                {
                    if (!mainWindowShown)
                    {
                        _splashWindow?.Close();
                        desktop.Shutdown();
                    }
                }
            });
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private void InitializeTelemetry()
    {
        try
        {
            var configuration = GetService<IConfiguration>();
            _telemetryService = new TelemetryService(configuration);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to initialize telemetry: {ex.Message}");
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private async Task InitializeTelemetryAndSendHeartbeatAsync()
    {
        InitializeTelemetry();
        if (_telemetryService != null)
            await _telemetryService.SendHeartbeatAsync();
    }

    private async Task RunPostStartupTasksAsync(
        MainWindow mainWindow,
        MainWindowViewModel viewModel,
        UserSettingsService userSettingsService,
        bool firstSetupCompletedThisSession)
    {
        try
        {
            await viewModel.PromptAmongUsPathOnStartupIfNeededAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[App] Błąd podczas monitu Among Us: {ex.Message}");
        }

        // Aktualizacje startują PRZED koordynatorem środowiska: modal propozycji (pokazywany
        // każdemu userowi jednorazowo) nie może wstrzymywać aktualizacji — to regresja względem
        // starego flow, gdzie modal AV dotyczył tylko części userów. Toasty aktualizacji są
        // niemodalne, więc nie nakładają się na dialogi; kolejność modalów koordynatora bez zmian.
        _ = viewModel.CheckForUpdatesAfterMainWindowLoadAsync();

        try
        {
            await RunEnvironmentCheckCoordinatorAsync(mainWindow, userSettingsService);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[App] Błąd podczas sprawdzania środowiska: {ex.Message}");
        }

        // Główna pętla wystartowała — dopiero teraz bezpieczny headless-test logowania Steam
        // po ŚWIEŻO ukończonej pierwszej konfiguracji z wybranym Steam (jednorazowo w procesie).
        // Wymagane świeże odczytanie trybu: użytkownik mógł zmienić platformę w trakcie startu.
        try
        {
            var postStartupMode = userSettingsService.LoadUserSettings().Mode;
            if (firstSetupCompletedThisSession
                && string.Equals(postStartupMode, "steam", StringComparison.OrdinalIgnoreCase))
            {
                viewModel.ScheduleSteamLoginCheckAfterFirstSetup();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[App] Błąd planowania testu logowania Steam: {ex.Message}");
        }
    }

    /// <summary>
    /// Jeden koordynator startowy zamiast osobnego ostrzeżenia AV:
    /// (a) detekcja AV w tle (LastDetectionResult dostępny dla instalacji),
    /// (b) jednorazowa propozycja sprawdzenia środowiska (także dla istniejących userów),
    /// (c) gdy propozycja już była — dotychczasowa karta AV po zmianie zestawu.
    /// Aktualizacje startują przed koordynatorem (nie czeka na modal); headless-test Steam dopiero po nim.
    /// </summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private async Task RunEnvironmentCheckCoordinatorAsync(MainWindow mainWindow, UserSettingsService userSettingsService)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // Detekcja od razu — LastDetectionResult jest dostępny przy błędach Access Denied podczas instalacji.
        var avResult = await Task.Run(() => new AntivirusDetectionService().DetectInstalledThirdPartyAntivirus());
        var decision = EnvironmentCheckFlow.Decide(userSettingsService.LoadUserSettings(), avResult);
        if (decision == EnvironmentCheckFlowDecision.Nothing)
        {
            return;
        }

        if (decision == EnvironmentCheckFlowDecision.ShowAvWarning)
        {
            await ShowAntivirusWarningForDetectionAsync(mainWindow, userSettingsService, avResult);
            return;
        }

        await Task.Delay(1200);

        // Zamknięcie dialogu bez wyboru (Esc/X) = Nie teraz (ShowDialog<bool> zwraca false).
        var check = await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var dialog = new EnvironmentCheckProposalDialog();
            return await dialog.ShowDialog<bool>(mainWindow);
        });

        // Propozycja jednorazowa: wersję zapisujemy przy obu wyborach.
        userSettingsService.UpdateUserSetting(settings =>
            settings.EnvironmentCheckPromptVersion = EnvironmentCheckPrompt.CurrentVersion);

        if (!check)
        {
            // Nie teraz: bez checków; legacy ostrzeżenie AV, jeśli sygnatura zestawu się zmieniła.
            await ShowAntivirusWarningForDetectionAsync(mainWindow, userSettingsService, avResult);
            return;
        }

        // Sprawdź: raport zawiera check AV, więc nie dublujemy modala AV — po raporcie
        // potwierdzamy sygnaturę tylko, gdy AV był wykryty i pokazany w raporcie.
        if (mainWindow.ViewModel == null)
        {
            return;
        }

        var report = await mainWindow.ViewModel.ShowEnvironmentCheckReportAsync();
        if (report != null
            && EnvironmentCheckFlow.ShouldAcknowledgeAntivirusAfterReport(
                report, avResult, userSettingsService.LoadUserSettings()))
        {
            userSettingsService.UpdateUserSetting(settings =>
                settings.AntivirusWarningAcknowledgedSignature = avResult.Signature);
        }
    }

    /// <summary>Legacy karta AV: tylko gdy wykryto inny antywirus i sygnatura nie została potwierdzona.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private async Task ShowAntivirusWarningForDetectionAsync(
        MainWindow mainWindow, UserSettingsService userSettingsService, AntivirusDetectionResult result)
    {
        if (!result.HasThirdPartyAntivirus)
        {
            return;
        }

        var userSettings = userSettingsService.LoadUserSettings();
        if (string.Equals(
                userSettings.AntivirusWarningAcknowledgedSignature,
                result.Signature,
                StringComparison.OrdinalIgnoreCase))
        {
            Debug.WriteLine("[App] Ostrzeżenie antywirusowe już potwierdzone dla bieżącego zestawu AV.");
            return;
        }

        await Task.Delay(1200);

        await Dispatcher.UIThread.InvokeAsync(async () =>
        {
            if (mainWindow.ViewModel == null)
            {
                return;
            }

            await mainWindow.ViewModel.ShowAntivirusWarningAsync(result.ProductNames, PathSettings.ModsInstallPath);
            userSettingsService.UpdateUserSetting(settings =>
                settings.AntivirusWarningAcknowledgedSignature = result.Signature);
        });
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private async void OnShutdownRequested(object? sender, ShutdownRequestedEventArgs e)
    {
        // No fire-and-forget file deletion during shutdown: an installer may still own its workspace.

        // Wyślij końcowy heartbeat przed zamknięciem
        if (_telemetryService != null)
        {
            await _telemetryService.SendShutdownHeartbeatAsync();
        }
    }

    /// <summary>
    /// Weryfikuje logowanie do Epic Games przy starcie aplikacji w trybie Epic.
    /// Pobiera legendary.exe jeśli potrzeba, sprawdza status sesji,
    /// i w pętli wyświetla EpicLoginRequiredDialog aż użytkownik się zaloguje,
    /// przełączy na Steam lub zamknie aplikację.
    /// </summary>
    private async Task HandleEpicAuthenticationAsync(UserSettingsService userSettingsService)
    {
        try
        {
            _splashWindow?.UpdateProgress(0.1, "Sprawdzanie logowania Epic Games...");

            var diagnostics = new StartupDiagnosticsOutput();
            var userInteraction = new StartupEpicUserInteraction(_splashWindow);
            var epicManager = new EpicVersionManager(diagnostics, userInteraction);

            // Pobierz legendary.exe jeśli nie istnieje
            _splashWindow?.UpdateProgress(0.1, "Przygotowywanie Epic Games...");
            await epicManager.EnsureLegendaryExistsAsync();

            // Uszkodzony lub nieznany plik naprawiamy przed logowaniem, nigdy go nie uruchamiając.
            var legendaryProvider = _serviceProvider?.GetService<SUSModder.Core.GameIntegration.ILegendaryVersionProvider>();
            if (legendaryProvider != null)
            {
                var inspection = await legendaryProvider.InspectInstalledAsync();
                if (inspection.Trust is SUSModder.Core.GameIntegration.LegendaryToolTrust.Untrusted
                    or SUSModder.Core.GameIntegration.LegendaryToolTrust.Missing)
                {
                    var repair = await legendaryProvider.EnsureInstalledAsync();
                    if (!repair.Success)
                    {
                        Debug.WriteLine($"[App] Nie udało się przygotować Legendary: {repair.ErrorCode}");
                        return;
                    }
                }
            }

            // Sprawdź status logowania
            _splashWindow?.UpdateProgress(0.12, "Weryfikacja sesji Epic Games...");
            bool isLoggedIn = await epicManager.CheckAuthStatusAsync();

            if (isLoggedIn)
            {
                Debug.WriteLine("[App] Epic Games: sesja aktywna, kontynuuję start aplikacji.");
                return;
            }

            // Sesja nieaktywna – pokaż dialog w pętli
            Debug.WriteLine("[App] Epic Games: brak aktywnej sesji, wyświetlam EpicLoginRequiredDialog.");

            while (true)
            {
                string? dialogResult = null;
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var dialog = new EpicLoginRequiredDialog();
                    if (_splashWindow != null)
                        dialogResult = await dialog.ShowDialog<string>(_splashWindow);
                    else
                        dialogResult = "close";
                });

                if (dialogResult == "login")
                {
                    // Próba logowania przez EpicAuthDialog
                    _splashWindow?.UpdateProgress(0.12, "Logowanie do Epic Games...");
                    bool loginSuccess = await epicManager.LoginAsync();

                    if (loginSuccess)
                    {
                        Debug.WriteLine("[App] Epic Games: logowanie pomyślne.");
                        return;
                    }

                    // Logowanie nie powiodło się - pokaż dialog ponownie (pętla kontynuuje)
                    Debug.WriteLine("[App] Epic Games: logowanie nieudane, wyświetlam dialog ponownie.");
                }
                else if (dialogResult == "steam")
                {
                    // Zmień tryb na Steam
                    userSettingsService.UpdateUserSetting(settings => settings.Mode = "steam");
                    Debug.WriteLine("[App] Zmieniono tryb na Steam.");
                    return;
                }
                else
                {
                    // "close" lub null (dialog zamknięty) – zamknij aplikację
                    Debug.WriteLine("[App] Użytkownik wybrał zamknięcie aplikacji.");
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
                            desktop.Shutdown();
                        else
                            Environment.Exit(0);
                    });
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[App] Błąd podczas weryfikacji Epic auth: {ex.Message}");
            // Nie blokujemy startu aplikacji w przypadku błędu weryfikacji
        }
    }

    // -------------------------------------------------------------------------
    // Adaptery uproszczone na potrzeby wczesnego startu (przed MainWindowViewModel)
    // -------------------------------------------------------------------------

    /// <summary>
    /// Uproszczony IDiagnosticsOutput używany podczas startup – loguje do Debug.
    /// </summary>
    private sealed class StartupDiagnosticsOutput : IDiagnosticsOutput
    {
        public void Write(string message)
        {
            Debug.WriteLine($"[EpicStartup] {message}");
        }
    }

    /// <summary>
    /// Uproszczony IEpicUserInteraction używany podczas startup.
    /// ShowEpicAuthDialogAsync pokazuje EpicAuthDialog z splash window jako parentem.
    /// </summary>
    private sealed class StartupEpicUserInteraction : IEpicUserInteraction
    {
        private readonly SplashWindow? _parentWindow;

        public StartupEpicUserInteraction(SplashWindow? parentWindow)
        {
            _parentWindow = parentWindow;
        }

        public bool Confirm(string message) => true;

        public void ShowError(string message)
        {
            Debug.WriteLine($"[EpicStartup] Error: {message}");
        }

        public string? Prompt(string message, string title = "") => null;

        public async Task<string?> ShowEpicAuthDialogAsync(string browserUrl)
        {
            return await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var dialog = new EpicAuthDialog(browserUrl);
                bool? dialogResult;
                if (_parentWindow != null)
                    dialogResult = await dialog.ShowDialog<bool?>(_parentWindow);
                else
                    dialogResult = await dialog.ShowDialog<bool?>(dialog);

                if (dialogResult == true && dialog.DataContext is EpicAuthDialogViewModel vm)
                    return vm.Result;

                return null;
            });
        }
    }
}
