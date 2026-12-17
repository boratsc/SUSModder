using System.Reflection;
using Avalonia.Threading;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SUSModder.Core.Api;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Services;
using SUSModder.Core.Storage;
using SUSModder.Core.Utilities;
using SUSModder.Services;
using SUSModder.Tests.Support;
using SUSModder.ViewModels;

namespace SUSModder.Tests.Headless;

/// <summary>
/// Baza testów z prawdziwym <see cref="MainWindowViewModel"/> (SUS-70): kontener z atrapami, baza SQLite w katalogu
/// tymczasowym i klient API bez sieci. Wszystkie statyki, które konstruktor i start biblioteki dotykają, są
/// przekierowane na katalog testu i przywracane w <see cref="Dispose"/>.
/// </summary>
public abstract class MainWindowHeadlessTestBase : HeadlessViewTestBase
{
    private static readonly FieldInfo ConfigManagerRepo = typeof(ConfigManager).GetField(
        "_modRepository", BindingFlags.Static | BindingFlags.NonPublic)!;

    private readonly Env _env;
    private readonly List<MainWindowViewModel> _created = new();

    // Host fałszywego API: testy sprawdzają, że żądania nie wychodzą nigdzie indziej.
    internal const string FakeHost = "offline.test";

    internal string Root => _env.Root;
    internal string ModsRoot => _env.ModsRoot;
    internal string AppData => _env.AppData;
    internal DatabaseService Db => _env.Db;
    internal OfflineHttpHandler Http => _env.Http;

    /// <summary>Atrapa IModPackService wstrzyknięta do kontenera (SUS-70: GetPackAsync, ValidatePack).</summary>
    internal ModPackServiceStub PackService => _env.PackService;

    protected MainWindowHeadlessTestBase() : this(new Env()) { }

    // Env budujemy przed bazą, bo kontener powstaje w konstruktorze bazowym.
    private MainWindowHeadlessTestBase(Env env) : base(env.Register)
    {
        _env = env;
    }

    /// <summary>Tworzy VM, ładuje bibliotekę z podanego katalogu i odblokowuje interakcję (bez GameLocator itd.).</summary>
    internal async Task<MainWindowViewModel> CreateViewModelAsync(params ModConfiguration[] catalog)
    {
        await _env.Db.InitializeAsync();
        var list = catalog.ToList();
        ConfigManager.SetRepository(new InMemoryModRepository(list));

        var vm = new MainWindowViewModel();
        _created.Add(vm);
        await vm.LoadLibraryAsync(list);
        // Sondy map instalacji i ról biegną w tle i ustawiają stan modów przez dispatcher; bez czekania
        // nadpisywałyby to, co test ustawi zaraz po utworzeniu VM.
        while (!vm.ModProbesTask.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5);
        }
        Dispatcher.UIThread.RunJobs();
        return vm;
    }

    public override void Dispose()
    {
        foreach (var vm in _created)
            vm.Dispose();
        Dispatcher.UIThread.RunJobs();

        _env.Restore();
        base.Dispose();
        _env.Cleanup();
    }

    private sealed class Env
    {
        private readonly string _previousAppData = UserSettingsService.AppDataFolder;
        private readonly string _previousModsPath = PathSettings.ModsInstallPath;
        private readonly object? _previousConfigRepo = ConfigManagerRepo.GetValue(null);
        private readonly ISUSModderApiClient? _previousApi = SUSModderApiClientProvider.TryGetDefault();

        public string Root { get; } = Path.Combine(Path.GetTempPath(), "susmodder-mainwindow-" + Guid.NewGuid().ToString("N"));
        public string ModsRoot => Path.Combine(Root, "mods");
        public string AppData => Path.Combine(Root, "appdata");
        public OfflineHttpHandler Http { get; } = new();
        public DatabaseService Db { get; }
        public ModPackServiceStub PackService { get; } = (ModPackServiceStub)(object)DispatchProxy.Create<IModPackService, ModPackServiceStub>();

        private readonly SUSModderApiClient _api;
        private readonly IConfiguration _configuration;

        public Env()
        {
            Directory.CreateDirectory(ModsRoot);
            Directory.CreateDirectory(AppData);

            _configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Configuration:ApiV2BaseUrl"] = $"https://{FakeHost}/api/v2",
                ["Configuration:BaseUrl"] = $"https://{FakeHost}/",
            }).Build();
            _api = new SUSModderApiClient(_configuration, new NullDiagnostics(), new HttpClient(Http));
            Db = new DatabaseService(Path.Combine(Root, "db", "susmodder.db"));

            UserSettingsService.AppDataFolder = AppData;
            UserSettingsService.SetDefaultRepository(new UserSettingsRepository(Db));
            PathSettings.SetCustomPath(ModsRoot);
            SUSModderApiClientProvider.SetDefault(_api);
            RolesService.ClearCache();
        }

        public void Register(IServiceCollection s)
        {
            var modRepo = new ModRepository(Db, _api, new NullDiagnostics());
            s.AddSingleton<IConfiguration>(_configuration);
            s.AddSingleton<ISUSModderApiClient>(_api);
            s.AddSingleton<IDiagnosticsOutput>(new NullDiagnostics());
            s.AddSingleton(new ModSecurityScanService(_api, new NullDiagnostics(), modRepo));
            s.AddSingleton<ToastService>(new ToastService());
            s.AddSingleton<ICommunityChatService>(new FakeCommunityChatService());
            s.AddSingleton<IChatReadStateStore>(new UserSettingsChatReadStateStore(new UserSettingsService(new UserSettingsRepository(Db))));
            s.AddSingleton((IModPackService)(object)PackService);
            s.AddSingleton<IModInstanceRepository>(new ModInstanceRepository(Db));
            s.AddSingleton(new FavoriteModsRepository(Db, new NullDiagnostics()));
            s.AddSingleton(new StorageSizeMeasurementService());
        }

        public void Restore()
        {
            UserSettingsService.AppDataFolder = _previousAppData;
            UserSettingsService.ResetDefaultRepositoryForTests();
            PathSettings.SetCustomPath(_previousModsPath);
            if (_previousConfigRepo is not null)
                ConfigManager.SetRepository((IModRepository)_previousConfigRepo);
            else
                ConfigManagerRepo.SetValue(null, null);
            if (_previousApi is not null)
                SUSModderApiClientProvider.SetDefault(_previousApi);
            else
                SUSModderApiClientProvider.ResetForTests();
            RolesService.ClearCache();
        }

        public void Cleanup()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException) { /* zadanie w tle jeszcze trzyma plik; katalog w %TEMP% */ }
            catch (UnauthorizedAccessException) { }
        }
    }

    private sealed class NullDiagnostics : IDiagnosticsOutput
    {
        public void Write(string line) { }
    }
}
