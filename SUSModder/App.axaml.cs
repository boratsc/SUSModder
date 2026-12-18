using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using System;
using System.Collections.Generic;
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
/// Debug.WriteLine (tylko DEBUG) + plik logu %APPDATA%\SUSModder\logs\susmodder.log (SUS-38 faza 2).
/// </summary>
internal class DebugDiagnosticsOutput : IDiagnosticsOutput
{
    public static readonly DebugDiagnosticsOutput Instance = new();
    private readonly FileDiagnosticsOutput _file = new(AppPaths.Roaming("logs", "susmodder.log"));

    public void Write(string message)
    {
        System.Diagnostics.Debug.WriteLine($"[App/Diag] {message}"); // diag-fallback: sink nie może pisać do siebie
#if !DEBUG
        // W DEBUG wpis do okna konsoli trafia już przez DebugTraceListener (Debug.WriteLine), więc bez duplikatu.
        // W Release Debug.WriteLine jest usuwane, więc okno konsoli dostaje wpis tą ścieżką.
        SUSModder.Services.ConsoleLogger.WriteDiagnostic(message);
#endif
        _file.Write(message);
    }
}

/// <summary>
/// Odbiornik WYŁĄCZNIE statusu migracji bazy (SUS-40). Start uruchamia bazę z tym adapterem już po
/// przygotowaniu języka (<see cref="SUSModder.Core.Data.StartupMigrationCoordinator"/>), więc każdy
/// status od razu ma tekst z zasobów w języku użytkownika. Bufor jest mimo to ograniczony i chroniony
/// zamkiem: późniejszy start/restart bazy nie może zgubić ani zdublować wcześniejszych wpisów.
/// Zasoby lokalizacji są embedded, więc adapter nie potrzebuje kursora ani profilu użytkownika.
/// Brak zasobów (uszkodzona instalacja) → domyślny język serwisu (polski) zamiast pustki. Gdy start
/// zawiedzie, osobna ścieżka dopisuje błąd do error.log (nie kasuje istniejącego pliku).
/// </summary>
public sealed class DatabaseMigrationConsoleOutput : IDiagnosticsOutput, SUSModder.Core.Data.IMigrationStatusLog
{
    public static readonly DatabaseMigrationConsoleOutput Instance = new();

    // Metryki migracji (najwyżej ~30 linii na start) – ciasna granica na wypadek przyszłych zmian.
    private const int MaxPending = 64;

    private readonly object _lock = new();
    private readonly Queue<string> _pending = new();
    private volatile ILocalizationService? _localization;

    /// <summary>
    /// Przechwytuje wyłącznie rozpoznane kody statusu (stały kod + numer wersji). Inne treści
    /// są ignorowane – diagnostyka migracji niczego więcej nie loguje. Przed flush wpis czeka
    /// w kolejce; po flush renderuje się od razu, w języku, który wybrano przy starcie.
    /// </summary>
    public void Write(string line)
    {
        if (line == null
            || !(line.StartsWith(MigrationDiagnosticCodes.ErrorPrefix, StringComparison.Ordinal)
                 || line.StartsWith(MigrationDiagnosticCodes.InfoPrefix, StringComparison.Ordinal)))
            return;

        lock (_lock)
        {
            if (_localization != null)
            {
                Render(line); // już po flush (restart/ponowna rejestracja) – od razu
                return;
            }
            if (_pending.Count >= MaxPending)
                _pending.Dequeue();
            _pending.Enqueue(line);
        }
    }

    /// <summary>
    /// Ustawia język i dopisuje zapamiętane statusy. Wołane raz przy starcie, po wyborze języka.
    /// Kolejne statusy (restart serwisu) renderują się od razu; powtórny flush nie duplikuje.
    /// Poziomy z prefiksu kodu (stałe), nigdy z tłumaczenia.
    /// </summary>
    public void Flush(ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(localization);
        string[] codes;
        lock (_lock)
        {
            _localization = localization; // od tej chwili Write renderuje od razu
            codes = _pending.ToArray();
            _pending.Clear();
            foreach (var code in codes)
                Render(code);
        }
    }

    // Tekst z zasobów w języku z momentu flush; poziom zawsze z prefiksu kodu (stałe).
    private void Render(string code)
    {
        var text = Format(code, _localization!);
        if (text == null)
            return;
        ConsoleWindow.WriteLog(text,
            code.StartsWith(MigrationDiagnosticCodes.ErrorPrefix, StringComparison.Ordinal)
                ? LogLevel.Error
                : LogLevel.Info);
    }

    /// <summary>
    /// Kod protokołu → tekst z zasobów. Null dla kodu spoza protokołu (cisza, bez straszenia).
    /// </summary>
    public static string? Format(string code, ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(code);
        ArgumentNullException.ThrowIfNull(localization);

        if (code.StartsWith(MigrationDiagnosticCodes.ErrorPrefix, StringComparison.Ordinal))
            return FormatError(code.Substring(MigrationDiagnosticCodes.ErrorPrefix.Length), localization);

        if (code.StartsWith(MigrationDiagnosticCodes.InfoPrefix, StringComparison.Ordinal))
        {
            var body = code.Substring(MigrationDiagnosticCodes.InfoPrefix.Length);
            if (body == "Start")
                return localization.Get("DatabaseUpdate.Started");

            const string migratedPrefix = "Migrated:";
            if (body.StartsWith(migratedPrefix, StringComparison.Ordinal)
                && int.TryParse(body.AsSpan(migratedPrefix.Length), out var version))
                return localization.GetFormatted("DatabaseUpdate.Succeeded", version);
        }

        return null;
    }

    private static string? FormatError(string body, ILocalizationService localization)
    {
        const string failedPrefix = "Failed:";
        if (body.StartsWith(failedPrefix, StringComparison.Ordinal))
        {
            if (!int.TryParse(body.AsSpan(failedPrefix.Length), out var version))
                return null;
            // Neutralnie: rollback jest best-effort, a SetUserVersion może zawieść już po trwałym
            // commicie body – nie obiecujemy przywrócenia stanu ani dostępności error.log.
            return localization.GetFormatted("DatabaseUpdate.Failed", version);
        }

        return body == "BootstrapFailed:"
            ? localization.Get("DatabaseUpdate.BootstrapFailed")
            : null;
    }

    /// <summary>Dla testów: tekst kodu z prawdziwych zasobów aplikacji w danej kulturze.</summary>
    public static string? FormatFromResources(string code, string culture)
    {
        var localization = new LocalizationService();
        localization.ChangeCulture(culture);
        return Format(code, localization);
    }
}

public partial class App : Application
{
    /// <summary>Deep link susmodder://pack/... przekazany przy starcie (Program.Main).</summary>
    public static string? PendingModPackCode { get; set; }
    public static bool PendingModPackAutoInstall { get; set; }

    private SplashWindow? _splashWindow;
    private static ServiceProvider? _serviceProvider;
    private TelemetryService? _telemetryService;

    /// <summary>Ustawienia bieżącego startu (po przypięciu repozytorium); czytane przez pozostałe kroki.</summary>
    public static UserSettingsService? StartupSettings { get; private set; }

    /// <summary>
    /// Serwis lokalizacji przygotowany przy starcie – TEN SAM obiekt co w DI (widoki, bindingi, status bazy).
    /// </summary>
    public static ILocalizationService? StartupLocalization { get; private set; }

    /// <summary>Tekst postępu splasha w języku startu; fallback (polski) gdy serwisu jeszcze nie ma.</summary>
    private static string SplashText(string key, string fallback) =>
        (StartupLocalization ?? ResolveLocalizationFromServices())?.Get(key) ?? fallback;

    /// <summary>Domyślny odczyt języka z DI (null przed zbudowaniem kontenera).</summary>
    internal static Func<ILocalizationService?> ResolveLocalizationFromServices { get; set; } =
        () => _serviceProvider?.GetService<ILocalizationService>();

    public override void Initialize()
    {
        // SUS-38 faza 3: klasy statyczne Core (bez DI) logują tym samym sinkiem co reszta aplikacji.
        SUSModder.Core.Diagnostics.AppDiagnostics.Current = DebugDiagnosticsOutput.Instance;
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
            .AddApiV2BaseUrlOverride()
            .Build();
        services.AddSingleton<IConfiguration>(configuration);

        // Rejestracja serwisu powiadomień toast
        services.AddSingleton<ToastService>();

        // Rejestracja DatabaseService i repozytoriów SQLite.
        // Statusy migracji podaje start: InitializeAsync(adapter) – adapter ma już język użytkownika (SUS-40).
        services.AddSingleton<DatabaseService>(_ => new DatabaseService());
        services.AddSingleton<IUserSettingsRepository>(sp =>
        {
            var db = sp.GetRequiredService<DatabaseService>();
            return new UserSettingsRepository(db);
        });
        services.AddSingleton<IModRepository>(sp =>
        {
            var db = sp.GetRequiredService<DatabaseService>();
            var api = sp.GetRequiredService<ISUSModderApiClient>();
            return new ModRepository(db, api, sp.GetRequiredService<IDiagnosticsOutput>());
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
            new FavoriteModsRepository(sp.GetRequiredService<DatabaseService>(), sp.GetRequiredService<IDiagnosticsOutput>()));
        services.AddSingleton<IconAssignmentRepository>(sp =>
            new IconAssignmentRepository(sp.GetRequiredService<DatabaseService>(), sp.GetRequiredService<IDiagnosticsOutput>()));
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

        // Rejestracja serwisu lokalizacji. JEDNA instancja dla całej aplikacji: start (koordynator, status
        // bazy, onboarding) i widoki pobierają TĘ SAMĄ referencję – wybór języka w dialogu nie może
        // zostawić widoków w innym języku (SUS-40). Profil czyta WYŁĄCZNIE start, po migracji bazy i przez
        // przypięte repozytorium; samo pobranie serwisu nie dotyka bazy.
        services.AddSingleton<ILocalizationService>(_ => new LocalizationService());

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
        CoreText.SetDefault(_serviceProvider.GetRequiredService<ILocalizationService>());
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

    /// <summary>
    /// Język startu na instancji z DI: wybrany po migracji, a przy awarii bazy tylko wcześniej znany
    /// (bez profilu) – inaczej zostaje domyślny polski. Ta SAMA instancja jest serwisem widoków, więc
    /// ustawiony tu język obowiązuje całe UI. Zasoby są embedded – bez czytania profilu i bazy.
    /// </summary>
    internal static ILocalizationService PrepareStartupLocalization(ILocalizationService localization, string? language)
    {
        ArgumentNullException.ThrowIfNull(localization);
        if (!string.IsNullOrEmpty(language) && localization.IsCultureAvailable(language))
            localization.ChangeCulture(language);
        return localization; // brak/nieznany język → domyślny polski serwisu
    }

    /// <summary>
    /// Start działa na wątku roboczym (Task.Run), a <c>ChangeCulture</c> od razu wysyła PropertyChanged do
    /// bindingów Avalonii (m.in. <c>Splash.Loading</c>), których ReactiveObject nie przenosi na wątek UI.
    /// Dlatego zmiana kultury idzie przez Dispatcher: splash dostaje właściwy język, a późniejsze
    /// <c>ApplySavedCulture</c> nie ponawia powiadomienia (kultura już ustawiona) (SUS-68).
    /// Parametry <paramref name="checkAccess"/>/<paramref name="invoke"/> pozwalają przetestować gałęzie bez Avalonii.
    /// </summary>
    internal static ILocalizationService PrepareStartupLocalizationOnUiThread(
        ILocalizationService localization,
        string? language,
        Func<bool>? checkAccess = null,
        Func<Func<ILocalizationService>, ILocalizationService>? invoke = null)
    {
        checkAccess ??= () => Dispatcher.UIThread.CheckAccess();
        invoke ??= work => Dispatcher.UIThread.Invoke(work);
        return checkAccess()
            ? PrepareStartupLocalization(localization, language)
            : invoke(() => PrepareStartupLocalization(localization, language));
    }

    /// <summary>Animacja postępu splasha; brak okna nie może zamienić <c>await null</c> w NullReferenceException.</summary>
    private Task AnimateSplashAsync(double targetProgress) =>
        _splashWindow?.AnimateProgressAsync(targetProgress) ?? Task.CompletedTask;

    /// <summary>
    /// Język znany bez bazy: z konfiguracji startu (<c>AppSettings.Language</c>), o ile aplikacja go
    /// obsługuje. Wyłącznie podpowiedź dla awaryjnego statusu – żadnego profilu ani kultury systemu,
    /// bo użytkownik mógł wcześniej wybrać inny język. Null → polski domyślny; funkcja nigdy nie rzuca.
    /// </summary>
    internal static string? KnownLanguageHint(ILocalizationService? localization)
    {
        if (localization == null)
            return null;
        try
        {
            var language = _serviceProvider?.GetService<IConfiguration>()?.GetSection("AppSettings:Language").Value;
            return !string.IsNullOrWhiteSpace(language) && localization.IsCultureAvailable(language)
                ? language
                : null;
        }
        catch { return null; }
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

            // KROK 0: baza → repozytorium → język → status. Koordynator w Core trzyma tę kolejność
            // (test pokrywa sekwencję bez UI): przed migracją nic nie czyta ustawień, repozytorium jest
            // przypinane tylko po udanej inicjalizacji, a status ma język wybrany z repo (SUS-40).
            _splashWindow?.UpdateProgress(0.0, "Inicjalizacja bazy danych...");
            var database = _serviceProvider?.GetService<DatabaseService>();
            var userSettingsRepo = _serviceProvider?.GetService<IUserSettingsRepository>();
            // Jedna instancja z DI dla startu, statusów bazy i widoków (bez tworzenia drugiej).
            var startupLocalization = ResolveLocalizationFromServices();
            StartupLocalization = startupLocalization;
            if (database != null)
            {
                await StartupMigrationCoordinator.RunAsync(
                    database,
                    DatabaseMigrationConsoleOutput.Instance,
                    userSettingsRepo,
                    getLanguage: () => new UserSettingsService(userSettingsRepo).LoadUserSettings().Language,
                    prepareLocalization: language => PrepareStartupLocalizationOnUiThread(startupLocalization!, language),
                    languageForFallback: KnownLanguageHint(startupLocalization),
                    onLocalizationReady: _ => { });

                AppDiagnostics.Write("[App] Baza danych SQLite zainicjalizowana.");

                // Ustaw repozytoria w ConfigManager (migracja z JSON na SQLite)
                var modRepo = _serviceProvider?.GetService<IModRepository>();
                if (modRepo != null)
                {
                    ConfigManager.SetRepository(modRepo);
                    AppDiagnostics.Write("[App] ConfigManager -> SQLite repository set.");
                }

                var touRepo = _serviceProvider?.GetService<TouConfigRepository>();
                if (touRepo != null)
                {
                    ConfigManager.SetTouConfigRepository(touRepo);
                    AppDiagnostics.Write("[App] ConfigManager -> TouConfig repository set.");
                }
            }

            // Utwórz UserSettingsService z repozytorium SQLite (po inicjalizacji bazy)
            StartupSettings = userSettingsRepo != null
                ? new UserSettingsService(userSettingsRepo)
                : new UserSettingsService();

            await AnimateSplashAsync(0.1);

            // KROK 1.5: Sprawdź czy język jest ustawiony, jeśli nie - pokaż dialog wyboru języka
            var userSettingsService = StartupSettings!;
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
                    selectedLanguage = await languageDialog.ShowDialog<string>(_splashWindow!);
                });

                // Jeśli użytkownik zamknął dialog bez wyboru, użyj polskiego jako domyślnego
                if (string.IsNullOrEmpty(selectedLanguage))
                {
                    userSettingsService.UpdateUserSetting(settings => settings.Language = "pl");
                }

                // Dialog języka zapisuje ustawienia przez inny UserSettingsService (inna instancja).
                // Odśwież cache bieżącej instancji, aby odczytać aktualną wartość z pliku.
                userSettingsService.ClearCache();

                // Najpierw zapis wyboru, dopiero potem język interfejsu: nieudany zapis nie może
                // zostawić UI obiecującego język, którego przy kolejnym starcie nie będzie.
                // To TEN SAM serwis co w DI (widoki i bindingi) oraz statusy bazy.
                if (startupLocalization != null)
                    PrepareStartupLocalizationOnUiThread(startupLocalization, userSettingsService.LoadUserSettings().Language);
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
                    await platformDialog.ShowDialog<string>(_splashWindow!);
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
            _splashWindow?.UpdateProgress(0.1, SplashText("Splash.Progress.Logging", "Uruchamianie logowania..."));
            await Dispatcher.UIThread.InvokeAsync(() => ConsoleLogger.Initialize());

            // Telemetria jest teraz inicjalizowana po pokazaniu MainWindow (Point 1 optymalizacji)

            await AnimateSplashAsync(0.2);

            // KROK 3: Tworzenie MainWindow i ViewModel (40%)
            _splashWindow?.UpdateProgress(0.2, SplashText("Splash.Progress.Interface", "Ładowanie interfejsu..."));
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

            await AnimateSplashAsync(0.4);

            if (mainWindow == null || viewModel == null)
            {
                throw new InvalidOperationException("Nie udało się utworzyć MainWindow lub ViewModel");
            }

            // KROK 4: Asynchroniczna inicjalizacja danych w ViewModel (90%)
            _splashWindow?.UpdateProgress(0.4, SplashText("Splash.Progress.Config", "Ładowanie konfiguracji..."));
            await viewModel.InitializeApplicationAsync((progress, status) =>
            {
                // Callback do aktualizacji progressu (0.0 - 1.0 mapowane na 40% - 90%)
                var mappedProgress = 0.4 + (progress * 0.5);
                _splashWindow?.UpdateProgress(mappedProgress, status);
            });
            await AnimateSplashAsync(0.9);

            // KROK 5: Zamiana okien (100%)
            _splashWindow?.UpdateProgress(0.9, SplashText("Splash.Progress.Finalizing", "Finalizacja..."));
            await AnimateSplashAsync(1.0);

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
            AppDiagnostics.Write($"Błąd podczas inicjalizacji aplikacji: {ex.Message}");

            string? logPath = null;
            try
            {
                var directory = SUSModder.Core.Utilities.AppPaths.Roaming();
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, "error.log");
                // Jeden zapis: oryginalna treść bez zmian + opcjonalna linia numeru migracji.
                // null => zapis nieudany, więc UI nie obiecuje pliku, którego nie ma.
                logPath = AppendStartupError(path, ex) ? path : null;
            }
            catch (Exception logError)
            {
                AppDiagnostics.Write($"[Startup] Could not write error log: {logError}");
            }

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                try
                {
                    // Ten sam język co status startu; bez serwisu startowego – z DI (ten sam singleton),
                    // a ostatecznie nowa instancja tylko dla samego komunikatu.
                    ILocalizationService? localization = StartupLocalization;
                    if (localization == null)
                    {
                        try
                        {
                            localization = ResolveLocalizationFromServices();
                        }
                        catch (Exception localizationError)
                        {
                            AppDiagnostics.Write($"[Startup] Could not load saved language: {localizationError}");
                        }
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
                        Console.Error.WriteLine(message); // diag-fallback: komunikat dla użytkownika na stderr, nie log
                }
                catch (Exception displayError)
                {
                    AppDiagnostics.Write($"[Startup] Could not show error: {displayError}");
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

    /// <summary>
    /// Dopisuje wpis diagnostyczny startu do <paramref name="path"/> jednym zapisem: dotychczasowa
    /// linia z wyjątkiem i, tylko gdy wyjątek jest oznaczony, krótka linia numeru nieudanej migracji
    /// albo osobno etykieta nieudanego bootstrapu schematu (bez mylącego numeru).
    /// </summary>
    /// <returns><c>true</c> gdy plik zapisano; <c>false</c> gdy zapis się nie udał.</returns>
    public static bool AppendStartupError(string path, Exception exception)
    {
        try
        {
            var text = $"{DateTimeOffset.Now:O} {exception}{System.Environment.NewLine}";
            try
            {
                if (MigrationFailureInfo.TryGetVersion(exception, out var migrationVersion))
                    text += $"[DatabaseService] Nieudana migracja schematu: v{migrationVersion}{System.Environment.NewLine}";
                else if (MigrationFailureInfo.IsBootstrapFailure(exception))
                    text += $"[DatabaseService] Nieudane przygotowanie bazy danych.{System.Environment.NewLine}";
            }
            catch { /* Opcjonalne metadane nie mogą blokować podstawowego logu. */ }
            File.AppendAllText(path, text);
            return true;
        }
        catch (Exception logError)
        {
            AppDiagnostics.Write($"[Startup] Could not write error log: {logError}");
            return false;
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
            _telemetryService = new TelemetryService(configuration, diagnostics: GetService<IDiagnosticsOutput>());
        }
        catch (Exception ex)
        {
            AppDiagnostics.Write($"Failed to initialize telemetry: {ex.Message}");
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
            AppDiagnostics.Write($"[App] Błąd podczas monitu Among Us: {ex.Message}");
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
            AppDiagnostics.Write($"[App] Błąd podczas sprawdzania środowiska: {ex.Message}");
        }

        // Główna pętla wystartowała — dopiero teraz bezpieczny headless-test logowania Steam
        // po ŚWIEŻO ukończonej pierwszej konfiguracji z wybranym Steam (jednorazowo w procesie).
        // Wymagane świeże odczytanie trybu: użytkownik mógł zmienić platformę w trakcie startu.
        try
        {
            var postStartupMode = userSettingsService.LoadUserSettings().Mode;
            // SUSMODDER_E2E_SKIP_STEAM_LOGIN_CHECK: testy UI (SUS-92) przechodzą pierwszą konfigurację w każdym teście,
            // a ten test uruchamia prawdziwą grę przez steam:// na maszynie testowej.
            if (firstSetupCompletedThisSession
                && Environment.GetEnvironmentVariable("SUSMODDER_E2E_SKIP_STEAM_LOGIN_CHECK") != "1"
                && string.Equals(postStartupMode, "steam", StringComparison.OrdinalIgnoreCase))
            {
                viewModel.ScheduleSteamLoginCheckAfterFirstSetup();
            }
        }
        catch (Exception ex)
        {
            AppDiagnostics.Write($"[App] Błąd planowania testu logowania Steam: {ex.Message}");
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
            AppDiagnostics.Write("[App] Ostrzeżenie antywirusowe już potwierdzone dla bieżącego zestawu AV.");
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
            _splashWindow?.UpdateProgress(0.1, SplashText("Splash.Progress.EpicCheck", "Sprawdzanie logowania Epic Games..."));

            var diagnostics = new StartupDiagnosticsOutput();
            var userInteraction = new StartupEpicUserInteraction(_splashWindow);
            var epicManager = new EpicVersionManager(diagnostics, userInteraction);

            // Pobierz legendary.exe jeśli nie istnieje
            _splashWindow?.UpdateProgress(0.1, SplashText("Splash.Progress.EpicPrepare", "Przygotowywanie Epic Games..."));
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
                        AppDiagnostics.Write($"[App] Nie udało się przygotować Legendary: {repair.ErrorCode}");
                        return;
                    }
                }
            }

            // Sprawdź status logowania
            _splashWindow?.UpdateProgress(0.12, SplashText("Splash.Progress.EpicVerify", "Weryfikacja sesji Epic Games..."));
            bool isLoggedIn = await epicManager.CheckAuthStatusAsync();

            if (isLoggedIn)
            {
                AppDiagnostics.Write("[App] Epic Games: sesja aktywna, kontynuuję start aplikacji.");
                return;
            }

            if (epicManager.RequiresAppRestart)
            {
                // Sprawdzenie sesji przekroczyło limit i legendary jest zablokowany do restartu: logowanie
                // też zostałoby zablokowane, więc dialog logowania wracałby w pętli. Start trwa dalej,
                // a uruchomienie gry Epic pokaże komunikat o wymaganym restarcie. Użytkownik dostaje
                // osobne okno z instrukcją, zamiast cichego pominięcia.
                AppDiagnostics.Write("[App] Epic Games: legendary zablokowany po timeoutcie, pokazuję instrukcję restartu.");
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var localization = StartupLocalization ?? ResolveLocalizationFromServices();
                    var dialog = new MessageDialog(
                        localization?.Get("Dialogs.EpicLoginRequired.RestartTitle") ?? "SUSModder",
                        localization?.Get("Dialogs.EpicLoginRequired.RestartMessage")
                            ?? "Epic Games: restart SUSModder after making sure legendary.exe is not running.");
                    if (_splashWindow != null)
                        await dialog.ShowDialog(_splashWindow);
                });
                return;
            }

            // Sesja nieaktywna – pokaż dialog w pętli
            AppDiagnostics.Write("[App] Epic Games: brak aktywnej sesji, wyświetlam EpicLoginRequiredDialog.");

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
                    _splashWindow?.UpdateProgress(0.12, SplashText("Splash.Progress.EpicLogin", "Logowanie do Epic Games..."));
                    bool loginSuccess = await epicManager.LoginAsync();

                    if (loginSuccess)
                    {
                        AppDiagnostics.Write("[App] Epic Games: logowanie pomyślne.");
                        return;
                    }

                    // Logowanie nie powiodło się - pokaż dialog ponownie (pętla kontynuuje)
                    AppDiagnostics.Write("[App] Epic Games: logowanie nieudane, wyświetlam dialog ponownie.");
                }
                else if (dialogResult == "steam")
                {
                    // Zmień tryb na Steam
                    userSettingsService.UpdateUserSetting(settings => settings.Mode = "steam");
                    AppDiagnostics.Write("[App] Zmieniono tryb na Steam.");
                    return;
                }
                else
                {
                    // "close" lub null (dialog zamknięty) – zamknij aplikację
                    AppDiagnostics.Write("[App] Użytkownik wybrał zamknięcie aplikacji.");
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
            AppDiagnostics.Write($"[App] Błąd podczas weryfikacji Epic auth: {ex.Message}");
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
            AppDiagnostics.Write($"[EpicStartup] {message}");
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
            AppDiagnostics.Write($"[EpicStartup] Error: {message}");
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
