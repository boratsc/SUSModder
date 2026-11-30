using System.Net;
using System.Reflection;
using System.Text;
using Microsoft.Extensions.Configuration;
using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Storage;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// Naprawa Epic na produkcyjnej fabryce instalatora i menedżera. Runner legendary oraz transport HTTP są fake'ami
/// wstrzykniętymi instancyjnie; fikcyjna sesja i metadane kopiuje produkcyjny guard do prywatnego katalogu sandboxu.
/// </summary>
/// <remarks>
/// Klasa podmienia <c>LEGENDARY_CONFIG_PATH</c> procesu (sandbox jako „konfiguracja użytkownika"), więc uruchamiaj ją
/// osobno (<c>dotnet test --filter FullyQualifiedName~ModPackInstallerProseRepairTests</c>) — w jednym przebiegu z
/// klasą naprawy widziałaby cudzy sandbox jako konfigurację użytkownika.
/// </remarks>
[Collection("Mod pack installation")]
public sealed class ModPackInstallerProseRepairTests : IDisposable
{
    private const string AppId = "963137e4c29d4c79a81323b8fab03a40";
    private const string AmongVersion = "2026.8.18";

    // Rzeczywista konfiguracja użytkownika odczytana RAZ w procesie testów (przed podmianą zmiennej przez inne klasy);
    // ten test porównuje z nią granice i sam nigdy do niej nie pisze.
    private static string RealConfigDirectory => ModPackInstallationCollection.CapturedUserConfigDirectory.Value;

    private static readonly FieldInfo ModRepositoryField = typeof(ConfigManager).GetField(
        "_modRepository", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

    private readonly string _tempRoot;
    private readonly string _previousModsInstallPath;
    private readonly IModRepository? _previousModRepository;
    private readonly string? _previousLegendaryConfigPath;
    private readonly string? _previousXdgConfigHome;
    private readonly string? _previousUserProfile;

    public ModPackInstallerProseRepairTests()
    {
        // Globalny config ToU leży pod profilem użytkownika: profil wskazuje sandbox, więc testy nie dotykają
        // realnego `AppData\LocalLow` i nie zostawiają tam śmieci.
        _previousUserProfile = Environment.GetEnvironmentVariable("USERPROFILE");
        _previousModRepository = (IModRepository?)ModRepositoryField.GetValue(null);
        _previousModsInstallPath = PathSettings.ModsInstallPath;
        _tempRoot = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", "prose-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        Environment.SetEnvironmentVariable("USERPROFILE", _tempRoot);
        PathSettings.SetCustomPath(_tempRoot);

        _previousLegendaryConfigPath = Environment.GetEnvironmentVariable("LEGENDARY_CONFIG_PATH");
        _previousXdgConfigHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.Equals(Path.GetFullPath(_tempRoot), RealConfigDirectory, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Sandbox pokrywa się z konfiguracją legendary użytkownika.");
        var xdgConfigHome = Path.Combine(_tempRoot, "xdg-config");
        Directory.CreateDirectory(xdgConfigHome);
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", xdgConfigHome);
        Environment.SetEnvironmentVariable("LEGENDARY_CONFIG_PATH", Path.Combine(_tempRoot, "user-legendary"));
    }

    [Fact]
    public async Task Repair_ProductionFactory_FailureAfterRemoval_RetryRestoresGameModAndDll()
    {
        await using var sandbox = await ProseSandbox.CreateAsync(_tempRoot);
        var installer = CreateProductionInstaller(sandbox);
        sandbox.FullInstaller.FailuresRemaining = 1;

        var check = await installer.CheckRepairAsync(
            sandbox.InstanceId, sandbox.Pack, TestContext.Current.CancellationToken);
        Assert.True(check.CanRepair, check.ErrorCode);

        var failed = await installer.RepairAsync(
            sandbox.InstanceId, sandbox.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(failed.Success, failed.ErrorMessage + " | " + string.Join(" || ", sandbox.Log.Messages));
        // Produkcyjna fabryka menedżera odtworzyła grę przez fake runner (kopia sesji jest w konfiguracji operacji)…
        Assert.True(sandbox.Legendary.SessionCopiedBeforeInstall == true,
            string.Join(" || ", sandbox.Log.Messages) + " | work=" + string.Join(",", Directory.GetDirectories(sandbox.RepairWork)));
        Assert.True(sandbox.Legendary.MetadataCopiedBeforeInstall == true);
        Assert.Single(sandbox.Legendary.InstallCommands);
        // …a stary wpis czeka wstrzymany naprawą, więc ten sam przycisk ma co ponowić.
        Assert.Equal(ModInstanceOrigins.RepairInProgress, sandbox.Instances.GetInstance(sandbox.InstanceId)!.Origin);

        // Ponowienie: wstrzymany wpis nie dziedziczy gry z folderu, więc gra musi powstać ponownie.
        var resume = await installer.CheckRepairAsync(
            sandbox.InstanceId, sandbox.Pack, TestContext.Current.CancellationToken);
        Assert.True(resume.CanRepair, resume.ErrorCode);
        var retried = await installer.RepairAsync(
            sandbox.InstanceId, sandbox.Pack, resume.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.True(retried.Success, retried.ErrorMessage + " | " + string.Join(" || ", sandbox.Log.Messages));
        Assert.Equal(2, sandbox.Legendary.InstallCommands.Count());
        Assert.Equal(2, sandbox.HttpHandler.Requests.Count(request =>
            request.Uri.AbsoluteUri.Contains("/epic/manifests/", StringComparison.Ordinal)));

        var instance = sandbox.Instances.GetInstance(retried.InstanceId!)!;
        var gameRoot = Path.Combine(instance.InstallPath, "AmongUs");
        Assert.Equal(sandbox.InstallPath, instance.InstallPath);
        Assert.Equal(ModInstanceOrigins.SharedPack, instance.Origin);
        Assert.True(File.Exists(Path.Combine(gameRoot, "Among Us.exe")));
        Assert.True(File.Exists(Path.Combine(gameRoot, "BepInEx", "plugins", "EpicAlpha.dll")));
        Assert.Equal("epic overlay", File.ReadAllText(Path.Combine(gameRoot, "winhttp.dll")));
        Assert.Single(sandbox.Instances.GetAllInstancesIncludingRepairing());

        // Legendary pracował wyłącznie na konfiguracji operacji; źródłowa konfiguracja użytkownika została tylko odczytana.
        Assert.All(sandbox.Legendary.ConfigDirectories, dir =>
        {
            Assert.False(string.IsNullOrWhiteSpace(dir));
            Assert.NotEqual(RealConfigDirectory, Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir!)));
            Assert.StartsWith(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(sandbox.RepairWork)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir!)),
                StringComparison.OrdinalIgnoreCase);
        });
        // Konfiguracja operacji z kopią sesji nie przeżyła naprawy, a konfiguracja użytkownika jest nietknięta.
        Assert.Empty(Directory.GetDirectories(sandbox.RepairWork));
        Assert.Equal(ProseSandbox.FictionalUserSession, File.ReadAllText(sandbox.UserSessionPath));
    }

    [Fact]
    public async Task Repair_EpicVanillaFailsBeforeRemoval_KeepsOriginalInstallation()
    {
        await using var sandbox = await ProseSandbox.CreateAsync(_tempRoot);
        var installer = CreateProductionInstaller(sandbox);
        sandbox.Legendary.FailInstall = true;

        var check = await installer.CheckRepairAsync(
            sandbox.InstanceId, sandbox.Pack, TestContext.Current.CancellationToken);
        Assert.True(check.CanRepair, check.ErrorCode);
        var result = await installer.RepairAsync(
            sandbox.InstanceId, sandbox.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_repair_vanilla_missing", result.ErrorMessage);
        Assert.True(File.Exists(Path.Combine(sandbox.InstallPath, "old-only.txt")));
        Assert.Equal(ModInstanceOrigins.SharedPack, sandbox.Instances.GetInstance(sandbox.InstanceId)!.Origin);
        Assert.Equal(0, sandbox.FullInstaller.InstallCallCount);
    }

    /// <summary>Po nieudanej instalacji prywatna kopia sesji nie zostaje na dysku (finally kasuje katalog).</summary>
    [Fact]
    public async Task Repair_EpicInstallFailure_RemovesPrivateSessionCopy()
    {
        await using var sandbox = await ProseSandbox.CreateAsync(_tempRoot);
        var installer = CreateProductionInstaller(sandbox);
        sandbox.Legendary.FailInstall = true;

        var check = await installer.CheckRepairAsync(
            sandbox.InstanceId, sandbox.Pack, TestContext.Current.CancellationToken);
        Assert.True(check.CanRepair, check.ErrorCode);
        await installer.RepairAsync(
            sandbox.InstanceId, sandbox.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        // Fake procesu otrzymał konfigurację z fikcyjną kopią sesji przed install…
        Assert.True(sandbox.Legendary.SessionCopiedBeforeInstall);
        // …a po nieudanej instalacji prywatna kopia nie zostaje na dysku (finally kasuje katalog).
        Assert.Empty(Directory.GetDirectories(sandbox.RepairWork));
        Assert.Empty(Directory.GetFiles(sandbox.RepairWork, "user.json", SearchOption.AllDirectories));
        Assert.Equal(ProseSandbox.FictionalUserSession, File.ReadAllText(sandbox.UserSessionPath));
    }

    [Fact]
    public async Task Repair_EpicInstallTimesOut_KeepsOriginalAndCleansTemporaryDirectories()
    {
        await using var sandbox = await ProseSandbox.CreateAsync(_tempRoot);
        var installer = CreateProductionInstaller(sandbox);
        sandbox.Legendary.TimeOutInstall = true;

        var check = await installer.CheckRepairAsync(
            sandbox.InstanceId, sandbox.Pack, TestContext.Current.CancellationToken);
        Assert.True(check.CanRepair, check.ErrorCode);
        var result = await installer.RepairAsync(
            sandbox.InstanceId, sandbox.Pack, check.CheckToken!, userConsented: true,
            ct: TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("mod_pack_repair_vanilla_missing", result.ErrorMessage);
        Assert.Contains("vanilla", result.FailedMods);
        Assert.True(File.Exists(Path.Combine(sandbox.InstallPath, "old-only.txt")));
        Assert.Equal(ModInstanceOrigins.SharedPack, sandbox.Instances.GetInstance(sandbox.InstanceId)!.Origin);
        Assert.Equal(0, sandbox.FullInstaller.InstallCallCount);
        Assert.True(sandbox.Legendary.SessionCopiedBeforeInstall);
        Assert.True(sandbox.Legendary.MetadataCopiedBeforeInstall);
        // Timeout kończy całą naprawę: żadne kolejne polecenie ani pliki tymczasowe nie zostają.
        Assert.Single(sandbox.Legendary.Commands);
        Assert.Single(sandbox.Legendary.InstallCommands);
        Assert.Empty(Directory.GetFileSystemEntries(sandbox.RepairWork));
        Assert.Equal(ProseSandbox.FictionalUserSession, File.ReadAllText(sandbox.UserSessionPath));
    }

    /// <summary>Pozostałość z linkiem w środku NIE jest kasowana; jej żywa blokada (innej naprawy) też zostaje.</summary>
    [Fact]
    public async Task Repair_EpicLinkedLeftoverWithLock_IsSkippedActiveRepairSurvives()
    {
        await using var sandbox = await ProseSandbox.CreateAsync(_tempRoot);
        var external = Path.Combine(_tempRoot, "active-external");
        Directory.CreateDirectory(external);
        await File.WriteAllTextAsync(
            Path.Combine(external, "keep.txt"), "keep", TestContext.Current.CancellationToken);

        var (active, activeLock) = RepairSessionCopyGuard.CreateLockedPrivateRoot(sandbox.RepairWork);
        if (active == null || activeLock == null)
        {
            Assert.Skip("System nie pozwala ustawić prywatnego ACL w środowisku testowym.");
            return;
        }

        var nested = Path.Combine(active.FullName, "linked");
        if (!StorageSizeMeasurementServiceTests.TryCreateJunction(external, nested))
        {
            activeLock.Dispose();
            RepairSessionCopyGuard.TryDeleteTree(active.FullName);
            Assert.Skip("System nie pozwala utworzyć junctiona w środowisku testowym.");
            return;
        }

        // Scenariusz testu wymaga rozpoznawalnej aktywnej naprawy; gdy środowisko jej nie widzi, test nic nie sprawdza.
        if (!RepairSessionCopyGuard.IsActiveRepair(active.FullName))
        {
            StorageSizeMeasurementServiceTests.TryDeleteJunction(nested);
            activeLock.Dispose();
            RepairSessionCopyGuard.TryDeleteTree(active.FullName);
            Assert.Skip("Środowisko nie udostępnia otwartego pliku blokady jako dowodu aktywnej naprawy.");
            return;
        }

        try
        {
            var installer = CreateProductionInstaller(sandbox);
            var check = await installer.CheckRepairAsync(
                sandbox.InstanceId, sandbox.Pack, TestContext.Current.CancellationToken);
            Assert.True(check.CanRepair, check.ErrorCode);

            var result = await installer.RepairAsync(
                sandbox.InstanceId, sandbox.Pack, check.CheckToken!, userConsented: true,
                ct: TestContext.Current.CancellationToken);

            Assert.True(result.Success, result.ErrorMessage + " | " + string.Join(" || ", sandbox.Log.Messages));
            // Aktywna naprawa (żywa blokada) i cudze drzewo za linkiem nietknięte.
            Assert.True(Directory.Exists(active.FullName));
            Assert.True(File.Exists(Path.Combine(external, "keep.txt")));
        }
        finally
        {
            StorageSizeMeasurementServiceTests.TryDeleteJunction(nested);
            activeLock.Dispose();
            RepairSessionCopyGuard.TryDeleteTree(active.FullName);
            RepairSessionCopyGuard.TryDeleteTree(external);
        }
    }

    /// <summary>
    /// Sweep jest fail-safe: cudza pozostałość o naszym prefiksie, prowadząca w obce drzewo przez junction, jest
    /// POMIJANA (nie usuwamy obcych danych), a naprawa dalej się udaje we własnym prywatnym katalogu.
    /// </summary>

    /// <summary>
    /// Sweep jest fail-safe: cudza pozostałość o naszym prefiksie, prowadząca w obce drzewo przez junction, jest
    /// POMIJANA (nie usuwamy obcych danych), a naprawa dalej się udaje we własnym prywatnym katalogu.
    /// </summary>
    [Fact]
    public async Task Repair_EpicForeignLinkedLeftover_IsSkippedAndRepairSucceeds()
    {
        await using var sandbox = await ProseSandbox.CreateAsync(_tempRoot);
        var external = Path.Combine(_tempRoot, "external-tree");
        Directory.CreateDirectory(external);
        var sentinel = Path.Combine(external, "keep.txt");
        await File.WriteAllTextAsync(sentinel, "keep", TestContext.Current.CancellationToken);

        // Pozostałość o naszym prefiksie, ale prowadząca w cudze drzewo (junction).
        var planted = Path.Combine(sandbox.RepairWork, RepairSessionCopyGuard.RootPrefix + Guid.NewGuid().ToString("N"));
        if (!StorageSizeMeasurementServiceTests.TryCreateJunction(external, planted))
        {
            Assert.Skip("System nie pozwala utworzyć junctiona w środowisku testowym.");
            return;
        }

        try
        {
            var installer = CreateProductionInstaller(sandbox);
            var check = await installer.CheckRepairAsync(
                sandbox.InstanceId, sandbox.Pack, TestContext.Current.CancellationToken);
            Assert.True(check.CanRepair, check.ErrorCode);

            var result = await installer.RepairAsync(
                sandbox.InstanceId, sandbox.Pack, check.CheckToken!, userConsented: true,
                ct: TestContext.Current.CancellationToken);

            Assert.True(result.Success, result.ErrorMessage);
            // Cudze drzewo za linkiem nietknięte; nasz prywatny katalog operacji posprzątany.
            Assert.True(File.Exists(sentinel));
            Assert.True(Directory.Exists(planted));
            Assert.DoesNotContain(Directory.GetDirectories(sandbox.RepairWork), d =>
                d != planted &&
                Path.GetFileName(d).StartsWith(RepairSessionCopyGuard.RootPrefix, StringComparison.Ordinal));
        }
        finally
        {
            StorageSizeMeasurementServiceTests.TryDeleteJunction(planted);
        }
    }

    private ModPackInstaller CreateProductionInstaller(ProseSandbox sandbox)
    {
        var manager = new EpicVersionManager(
            sandbox.Log,
            new NoUserInteraction(),
            sandbox.Legendary.RunAsync,
            manifestDirectory: sandbox.ManifestDirectory);
        // Produkcyjna fabryka tworzy IsolatedEpicVersionManager, ale proces i HTTP zastępują wyłącznie fake'i
        // wstrzyknięte w tę instancję instalatora. Każdy inny adres HTTP jest błędem testu, nie ruchem sieciowym.
        Func<string, Task<Stream>> fetchContent = async url =>
            new MemoryStream(await sandbox.HttpClient.GetByteArrayAsync(url));
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Configuration:ApiV2BaseUrl"] = "https://api.example.test/v2"
            })
            .Build();
        var installer = new ModPackInstaller(
            configuration,
            new ConfigService(),
            new DllModificationService(new ConfigService(), sandbox.Log, sandbox.HttpClient),
            sandbox.Log,
            sandbox.InstanceInstaller,
            sandbox.Instances,
            manager,
            sandbox.HttpClient,
            sandbox.Legendary.RunConfigAsync,
            fetchContent);
        ModPackInstaller.RepairTestHooks.SetRepairTempDirectory(installer, sandbox.RepairWork);
        sandbox.Legendary.OperationConfigDirectory = sandbox.RepairWork;
        Directory.CreateDirectory(sandbox.ManifestDirectory);
        return installer;
    }

    public void Dispose()
    {
        ModRepositoryField.SetValue(null, _previousModRepository);
        PathSettings.SetCustomPath(_previousModsInstallPath);
        Environment.SetEnvironmentVariable("LEGENDARY_CONFIG_PATH", _previousLegendaryConfigPath);
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", _previousXdgConfigHome);
        Environment.SetEnvironmentVariable("USERPROFILE", _previousUserProfile);
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch
        {
            // best effort
        }
    }

    /// <summary>Sandbox: fikcyjna konfiguracja użytkownika, biblioteka modów, wpis Epic i fakei instalacji.</summary>
    private sealed class ProseSandbox : IAsyncDisposable
    {
        public const string FictionalUserSession =
            """{"account_id":"fiction","access_token":"fiction-token-not-real"}""";

        private readonly DatabaseService _database;

        private ProseSandbox(string tempRoot, DatabaseService database)
        {
            _database = database;
            HttpClient = new HttpClient(HttpHandler);
            UserConfig = Path.Combine(tempRoot, "user-legendary");
            UserSessionPath = Path.Combine(UserConfig, "user.json");
            Directory.CreateDirectory(Path.Combine(UserConfig, "metadata"));
            File.WriteAllText(
                Path.Combine(UserConfig, "metadata", AppId + ".json"),
                """{"app_name":"963137e4c29d4c79a81323b8fab03a40","base_urls":["https://cdn.example.test/build"]}""");
            File.WriteAllText(UserSessionPath, FictionalUserSession);

            RepairWork = Path.Combine(tempRoot, "repair-work");
            Directory.CreateDirectory(RepairWork);
            Library = Path.Combine(tempRoot, "library");
            Directory.CreateDirectory(Library);
            PathSettings.SetCustomPath(Library);
            InstallPath = Path.Combine(Library, "Mira");
        }

        public string UserConfig { get; }
        public string UserSessionPath { get; }
        public string RepairWork { get; }
        public string ManifestDirectory => Path.Combine(Library, "manifests");
        public string Library { get; }
        public string InstallPath { get; }
        public string InstanceId { get; private set; } = string.Empty;
        public TestDiagnosticsOutput Log { get; } = new();
        public ProseFakeFullModInstaller FullInstaller { get; } = new();
        public ProseFakeLegendary Legendary { get; } = new();
        public FakeHttpMessageHandler HttpHandler { get; } = new(request =>
            request.Uri.AbsoluteUri.StartsWith(
                "https://github.com/whichtwix/Data/raw/master/epic/manifests/", StringComparison.Ordinal)
                ? new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(Encoding.UTF8.GetBytes("manifest"))
                }
                : throw new InvalidOperationException("Nieoczekiwane żądanie HTTP w teście naprawy."));
        public HttpClient HttpClient { get; }
        public TrackingRepository Instances { get; private set; } = null!;
        public ModInstanceInstaller InstanceInstaller { get; private set; } = null!;
        public ModPack Pack { get; } = new()
        {
            PackCode = "TEST-PROSE-REPAIR",
            ModName = "Mira repair pack",
            FullMod = new ModPackFullMod { Id = 13, Version = "1.7.3" },
            DllMods = [new ModPackDllMod { DllModId = 20, DllModVersion = "1.2.3" }]
        };

        public static async Task<ProseSandbox> CreateAsync(string tempRoot)
        {
            var library = Path.Combine(tempRoot, "library");
            var database = new DatabaseService(Path.Combine(library, "db", Guid.NewGuid().ToString("N"), "susmodder.db"));
            await database.InitializeAsync();
            var sandbox = new ProseSandbox(tempRoot, database);
            await sandbox.SetupAsync();
            return sandbox;
        }

        private async Task SetupAsync()
        {
            var api = new Mock<ISUSModderApiClient>();
            api.Setup(x => x.GetCatalogVersionsAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SusModderApiResult<CatalogVersionsDto>
                {
                    StatusCode = 200,
                    Data = new CatalogVersionsDto { Versions = [] }
                });
            var modRepository = new ModRepository(_database, api.Object);
            ConfigManager.SetRepository(modRepository);
            modRepository.SaveAllMods(
            [
                new ModConfiguration
                {
                    Id = 13,
                    ModName = "Town of Us Mira",
                    ModType = "full",
                    ModVersion = "1.7.9-beta2",
                    AmongVersion = "2026-9-29",
                    AvailableReleases = [new ModRelease { Version = "1.7.3", AmongVersion = AmongVersion }]
                },
                new ModConfiguration
                {
                    Id = 20,
                    ModName = "Alpha",
                    ModType = "dll",
                    ModVersion = "9.0.0",
                    DllInstallPath = Path.Combine("BepInEx", "plugins"),
                    GitHubRepoOrLink = "https://example.test/Alpha.dll",
                    EpicGitHubRepoOrLink = "https://example.test/EpicAlpha.dll"
                }
            ]);

            Instances = new TrackingRepository(new ModInstanceRepository(_database));
            var instance = new ModInstance
            {
                InstanceId = Guid.NewGuid().ToString("D"),
                DisplayName = "Mira",
                BaseModId = 13,
                BaseModName = "Town of Us Mira",
                FullModVersion = "1.7.3",
                AmongVersion = "2026-9-29",
                Platform = "epic",
                InstallPath = InstallPath,
                Origin = ModInstanceOrigins.SharedPack,
                SourcePackCode = Pack.PackCode,
                PinnedVersion = "1.7.3",
                AutoUpdateEnabled = true
            };
            InstanceId = instance.InstanceId;
            Instances.AddInstance(instance);
            Instances.AddDll(new ModInstanceDll
            {
                InstanceId = instance.InstanceId,
                DllModId = 20,
                DllName = "Alpha",
                DllVersion = "1.2.3",
                Source = "catalog",
                InstalledPath = Path.Combine("BepInEx", "plugins", "Alpha.dll")
            });

            Directory.CreateDirectory(Path.Combine(InstallPath, "AmongUs"));
            await File.WriteAllTextAsync(Path.Combine(InstallPath, "old-only.txt"), "old");
            await InstallationMapManager.SaveInstallationMapAsync(InstallPath, new InstallationMap
            {
                Version = "2.0",
                InstanceId = instance.InstanceId,
                DisplayName = instance.DisplayName,
                Origin = instance.Origin,
                SourcePackCode = instance.SourcePackCode,
                Platform = instance.Platform,
                FullMod = new FullModInstallation
                {
                    ModId = 13,
                    ModName = instance.BaseModName,
                    ModVersion = instance.FullModVersion,
                    AmongVersion = instance.AmongVersion,
                    InstallPath = InstallPath
                }
            });

            InstanceInstaller = new ModInstanceInstaller(Instances, new ProseFullModAdapter(FullInstaller), new ProseFakeDllInstaller());
        }

        public async ValueTask DisposeAsync()
        {
            HttpClient.Dispose();
            await _database.DisposeAsync();
        }
    }

    /// <summary>
    /// Fake legendary: gra pisana do <c>--base-path</c> (jak install z przypiętym manifestem), nigdy w konfiguracji
    /// użytkownika. Jest wołany przez wstrzyknięty runner procesu menedżera aplikacji.
    /// </summary>
    private sealed class ProseFakeLegendary
    {
        public List<string> Commands { get; } = [];
        public List<string?> ConfigDirectories { get; } = [];
        public IEnumerable<string> InstallCommands => Commands.Where(c => c.StartsWith("install", StringComparison.Ordinal));
        public bool FailInstall { get; set; }
        public bool TimeOutInstall { get; set; }

        /// <summary>Czy w prywatnej konfiguracji operacji były sesja i metadane w chwili startu install.</summary>
        public bool? SessionCopiedBeforeInstall { get; private set; }
        public bool? MetadataCopiedBeforeInstall { get; private set; }

        public Task<LegendaryRunResult> RunAsync(string arguments, TimeSpan? timeout, Action<string, bool>? onOutput)
            => Task.FromResult(new LegendaryRunResult(-1, ["uruchomienie poza konfiguracją procesu"]));

        /// <summary>Symulacja procesu z jawną konfiguracją; żadne wywołanie nie startuje prawdziwego legendary.</summary>
        public Task<LegendaryRunResult> RunConfigAsync(
            string executablePath, string arguments, TimeSpan? timeout, Action<string, bool>? onOutput, string? legendaryConfigPath)
            => RunConfigAsync(arguments, timeout, onOutput, legendaryConfigPath ?? OperationConfigDirectory);

        /// <summary>Katalog operacji naprawy wskazany przez fabrykę testu (uzupełniany przed każdym wywołaniem).</summary>
        public string? OperationConfigDirectory { get; set; }

        public Task<LegendaryRunResult> RunConfigAsync(
            string arguments, TimeSpan? timeout, Action<string, bool>? onOutput, string? configDirectory)
        {
            var userConfig = Path.TrimEndingDirectorySeparator(Path.GetFullPath(LegendaryBaseUrlState.ResolveConfigDirectory()));
            if (string.IsNullOrWhiteSpace(configDirectory) ||
                string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(configDirectory)), userConfig, StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(new LegendaryRunResult(-1, ["symulacja odmawia pracy z konfiguracją użytkownika"]));

            Commands.Add(arguments);
            ConfigDirectories.Add(configDirectory);
            var isInstall = arguments.Contains(" --manifest ", StringComparison.Ordinal);
            if (!isInstall)
                return Task.FromResult(LegendaryRunResult.Success());
            SessionCopiedBeforeInstall = File.Exists(Path.Combine(configDirectory, "user.json"));
            MetadataCopiedBeforeInstall = File.Exists(Path.Combine(configDirectory, "metadata", AppId + ".json"));
            if (TimeOutInstall)
                return Task.FromResult(new LegendaryRunResult(-1, timedOut: true));
            if (FailInstall)
                return Task.FromResult(new LegendaryRunResult(1, ["ERROR: install failed"]));

            var basePath = ExtractQuotedAfter(arguments, "--base-path");
            var gameRoot = Path.Combine(basePath, "AmongUs");
            Directory.CreateDirectory(gameRoot);
            File.WriteAllText(Path.Combine(gameRoot, "Among Us.exe"), "fiction vanilla " + AmongVersion);
            File.WriteAllText(Path.Combine(gameRoot, "winhttp.dll"), "fiction vanilla winhttp");
            var dataPath = Path.Combine(gameRoot, "Among Us_Data");
            Directory.CreateDirectory(dataPath);
            File.WriteAllBytes(
                Path.Combine(dataPath, "globalgamemanagers"),
                Encoding.ASCII.GetBytes("\0" + AmongVersion + "\0"));
            return Task.FromResult(LegendaryRunResult.Success());
        }

        private static string ExtractQuotedAfter(string arguments, string flag)
        {
            var flagIndex = arguments.IndexOf(flag, StringComparison.Ordinal);
            var start = arguments.IndexOf('"', flagIndex);
            var end = arguments.IndexOf('"', start + 1);
            return arguments[(start + 1)..end];
        }
    }

    /// <summary>
    /// Produkcyjny adapter instalatora pełnego moda: instalacja Epic przechodzi przez managera aplikacji
    /// (fake runner legendary), a overlay zestawu instaluje fake pełnego moda.
    /// </summary>
    private sealed class ProseFullModAdapter(ProseFakeFullModInstaller inner) : IFullModInstanceInstaller
    {
        public Task<ModInstallResult> InstallAsync(
            ModConfiguration modConfig,
            string targetInstallPath,
            string platform,
            IProgressReporter progress,
            IDiagnosticsOutput log,
            ModManagerUserCallbacks userCallbacks,
            Action<string>? onSpeedUpdate = null)
            => inner.InstallAsync(modConfig, targetInstallPath, platform, progress, log, userCallbacks, onSpeedUpdate);
    }

    private sealed class ProseFakeFullModInstaller : IFullModInstanceInstaller
    {
        public int InstallCallCount { get; private set; }
        public int FailuresRemaining { get; set; }

        public Task<ModInstallResult> InstallAsync(
            ModConfiguration modConfig,
            string targetInstallPath,
            string platform,
            IProgressReporter progress,
            IDiagnosticsOutput log,
            ModManagerUserCallbacks userCallbacks,
            Action<string>? onSpeedUpdate = null)
        {
            InstallCallCount++;
            if (FailuresRemaining > 0)
            {
                FailuresRemaining--;
                throw new InvalidOperationException("mod_instance_install_failed");
            }

            Directory.CreateDirectory(targetInstallPath);
            if (string.Equals(platform, "epic", StringComparison.OrdinalIgnoreCase))
            {
                var overlay = Path.Combine(targetInstallPath, "AmongUs");
                Directory.CreateDirectory(overlay);
                File.WriteAllText(Path.Combine(overlay, "winhttp.dll"), "epic overlay");
            }
            else
            {
                File.WriteAllText(Path.Combine(targetInstallPath, "Among Us.exe"), "fresh vanilla");
            }
            return Task.FromResult(ModInstallResult.Succeeded());
        }
    }

    private sealed class ProseFakeDllInstaller : IDllModInstanceInstaller
    {
        public Task<string?> InstallAsync(ModConfiguration dllMod, ModConfiguration targetMod, string platform)
        {
            var fileName = ModDownloadUrlBuilder.GetDllFileName(dllMod, platform);
            var root = string.Equals(platform, "epic", StringComparison.OrdinalIgnoreCase)
                ? Path.Combine(targetMod.InstallPath!, "AmongUs")
                : targetMod.InstallPath!;
            var directory = Path.Combine(root, dllMod.DllInstallPath ?? string.Empty);
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, fileName);
            File.WriteAllText(path, $"fiction:{dllMod.ModName}:{dllMod.ModVersion}");
            return Task.FromResult<string?>(path);
        }
    }

    private sealed class TrackingRepository(IModInstanceRepository inner) : IModInstanceRepository
    {
        public ModInstance? GetInstance(string instanceId) => inner.GetInstance(instanceId);
        public List<ModInstance> GetAllInstances() => inner.GetAllInstances();
        public List<ModInstance> GetAllInstancesIncludingRepairing() => inner.GetAllInstancesIncludingRepairing();
        public List<ModInstance> GetPackInstances() => inner.GetPackInstances();
        public List<ModInstance> GetInstancesForBaseMod(int baseModId) => inner.GetInstancesForBaseMod(baseModId);
        public void AddInstance(ModInstance instance) => inner.AddInstance(instance);
        public void UpdateInstance(ModInstance instance) => inner.UpdateInstance(instance);
        public void DeleteInstance(string instanceId) => inner.DeleteInstance(instanceId);
        public void RenameInstance(string instanceId, string displayName) => inner.RenameInstance(instanceId, displayName);
        public void UpdateLastLaunched(string instanceId) => inner.UpdateLastLaunched(instanceId);
        public List<ModInstanceDll> GetDlls(string instanceId) => inner.GetDlls(instanceId);
        public long AddDll(ModInstanceDll dll) => inner.AddDll(dll);
        public void RemoveDll(long rowId) => inner.RemoveDll(rowId);
        public List<ModInstanceConfig> GetConfigs(string instanceId) => inner.GetConfigs(instanceId);
        public long AddConfig(ModInstanceConfig config) => inner.AddConfig(config);
        public void UpdateConfig(ModInstanceConfig config) => inner.UpdateConfig(config);
        public void DeleteConfig(long configId) => inner.DeleteConfig(configId);
        public bool RunInTransaction(Func<bool> action) => inner.RunInTransaction(action);
    }

    /// <summary>Brak interakcji: naprawa nie woła logowania Epic (manager Core nie ma też żadnego callbacku UI).</summary>
    private sealed class NoUserInteraction : IEpicUserInteraction
    {
        public bool Confirm(string message) => false;
        public void ShowError(string message) { }
        public string? Prompt(string message, string title = "") => null;
        public Task<string?> ShowEpicAuthDialogAsync(string browserUrl) => Task.FromResult<string?>(null);
    }
}
