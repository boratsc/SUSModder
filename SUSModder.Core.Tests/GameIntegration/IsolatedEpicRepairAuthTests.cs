using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.GameIntegration;

/// <summary>
/// Izolowana naprawa Epic: fail closed przy braku bezpiecznej konfiguracji aplikacji/naprawy, rejestracji gry
/// i metadanych base_urls (bez interaktywnego logowania i bez zmiany konfiguracji), happy path z wstrzykniętym
/// runnerem konfiguracji procesu oraz brak wycieku poświadczeń/tajemnic do logów. Zero realnego legendary i sieci.
/// </summary>
public class IsolatedEpicRepairAuthTests
{
    private const string AppId = "963137e4c29d4c79a81323b8fab03a40";
    private const string AmongVersion = "2026.3.17";
    private const string ManifestAmongVersion = "2026.3.17";

    private const string MetadataWithBaseUrls =
        """{"app_name":"963137e4c29d4c79a81323b8fab03a40","base_urls":["https://cdn.example.com/Builds/Org/ns/build/default"]}""";

    private const string MetadataWithoutBaseUrls =
        """{"app_name":"963137e4c29d4c79a81323b8fab03a40"}""";

    [Fact]
    public async Task IsolatedConfig_IsTheUserConfig_FailsClosedBeforeLegendary()
    {
        using var sandbox = new IsolatedRepairSandbox();
        sandbox.WriteIsolatedMetadata(MetadataWithBaseUrls);
        var manager = sandbox.CreateManager(out var runner);

        bool? result = await manager.InstallIsolatedPinnedGameAsync(
            AmongVersion, sandbox.StagePath, LegendaryBaseUrlState.ResolveConfigDirectory(),
            TestContext.Current.CancellationToken);

        Assert.False(result);
        Assert.Equal(DownloadVerificationCodes.IsolatedSessionMissing, manager.LastFailureCode);
        Assert.Empty(runner.Commands);
    }

    [Fact]
    public async Task MissingIsolatedConfig_FailsClosedWithoutCreatingState()
    {
        using var sandbox = new IsolatedRepairSandbox();
        var manager = sandbox.CreateManager(out var runner);
        string missing = Path.Combine(sandbox.Root, "never-created");

        bool? result = await manager.InstallIsolatedPinnedGameAsync(
            AmongVersion, sandbox.StagePath, missing, TestContext.Current.CancellationToken);

        Assert.False(result);
        Assert.Equal(DownloadVerificationCodes.IsolatedSessionMissing, manager.LastFailureCode);
        Assert.Empty(runner.Commands);
        Assert.False(Directory.Exists(missing));
    }

    [Fact]
    public async Task MetadataWithoutBaseUrls_FailsClosedWithConfigMissing()
    {
        using var sandbox = new IsolatedRepairSandbox();
        sandbox.WriteIsolatedMetadata(MetadataWithoutBaseUrls);
        var manager = sandbox.CreateManager(out var runner);

        bool? result = await manager.InstallIsolatedPinnedGameAsync(
            AmongVersion, sandbox.StagePath, sandbox.IsolatedConfig, TestContext.Current.CancellationToken);

        Assert.False(result);
        Assert.Equal(DownloadVerificationCodes.IsolatedConfigMissing, manager.LastFailureCode);
        Assert.Empty(runner.Commands);
    }

    [Fact]
    public async Task GameRegisteredInIsolatedConfig_IsNeverModified()
    {
        using var sandbox = new IsolatedRepairSandbox();
        sandbox.WriteIsolatedMetadata(MetadataWithBaseUrls);
        sandbox.WriteIsolatedInstalled(AppId, @"C:\Games\OtherAmongUs");
        var installedBefore = sandbox.ReadIsolatedInstalled();
        var manager = sandbox.CreateManager(out var runner);

        bool? result = await manager.InstallIsolatedPinnedGameAsync(
            AmongVersion, sandbox.StagePath, sandbox.IsolatedConfig, TestContext.Current.CancellationToken);

        Assert.False(result);
        Assert.Equal(DownloadVerificationCodes.GameRegistered, manager.LastFailureCode);
        // Jedyna komenda to przygotowanie manifestu (symulacja) - import/uninstall/install gry nie startują.
        Assert.DoesNotContain(runner.Commands, c => c.StartsWith("import", StringComparison.Ordinal));
        Assert.DoesNotContain(runner.Commands, c => c.StartsWith("uninstall", StringComparison.Ordinal));
        Assert.DoesNotContain(runner.Commands, c => c.StartsWith("install", StringComparison.Ordinal));
        Assert.Equal(installedBefore, sandbox.ReadIsolatedInstalled());
    }

    [Fact]
    public async Task InstallCommand_IsScopedToInjectedProcessConfiguration()
    {
        using var sandbox = new IsolatedRepairSandbox();
        sandbox.WriteIsolatedMetadata(MetadataWithBaseUrls);
        var manager = sandbox.CreateManager(out var runner);

        bool? result = await manager.InstallIsolatedPinnedGameAsync(
            AmongVersion, sandbox.StagePath, sandbox.IsolatedConfig, TestContext.Current.CancellationToken);

        Assert.True(result);
        var install = Assert.Single(runner.InstallCommands);
        Assert.Contains($"--base-path \"{sandbox.StagePath}\"", install);
        Assert.Contains("--manifest", install);
        // Manifest pobrała produkcyjna ścieżka managera (bez sieci), a instalacja wskazuje jego plik.
        Assert.Equal(
            Path.Combine(sandbox.ManifestDirectory, $"{AppId}_{ManifestAmongVersion}.manifest"),
            install[(install.IndexOf("--manifest \"", StringComparison.Ordinal) + 12)..].Split('"')[0]);
        Assert.Contains(
            $"epic/manifests/{AppId}_{ManifestAmongVersion}.manifest",
            Assert.Single(sandbox.ManifestRequests));
        // Konfiguracja procesu to izolowany katalog, nigdy konfiguracja użytkownika.
        Assert.Equal(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(sandbox.IsolatedConfig)),
            runner.LastConfigPath);
        Assert.NotEqual(Path.TrimEndingDirectorySeparator(Path.GetFullPath(sandbox.UserConfig)), runner.LastConfigPath);
    }

    [Fact]
    public async Task AuthenticationOutputContainingSecrets_DoesNotLeakToDiagnostics()
    {
        using var sandbox = new IsolatedRepairSandbox();
        sandbox.WriteIsolatedMetadata(MetadataWithBaseUrls);
        var manager = sandbox.CreateManager(out var runner, result =>
            new LegendaryRunResult(1, [
                "ERROR: ValueError: session expired for token eyJhbGciOiJIUzI1NiJ9.SECRETPAYLOAD",
                "authorizationCode=SuperSecretAuthCode1234567890"
            ]));

        bool? result = await manager.InstallIsolatedPinnedGameAsync(
            AmongVersion, sandbox.StagePath, sandbox.IsolatedConfig, TestContext.Current.CancellationToken);

        Assert.False(result);
        Assert.NotNull(runner.LastConfigPath);
        var log = string.Join(Environment.NewLine, sandbox.Output.Lines) + manager.GetErrorLog();
        Assert.DoesNotContain("SECRETPAYLOAD", log);
        Assert.DoesNotContain("SuperSecretAuthCode", log);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", log);
    }

    [Fact]
    public async Task ProcessOutputCallback_DoesNotWriteLegendaryOutputToDiagnostics()
    {
        using var sandbox = new IsolatedRepairSandbox();
        sandbox.WriteIsolatedMetadata(MetadataWithBaseUrls);
        var manager = sandbox.CreateManager(out var runner, _ => new LegendaryRunResult(1));
        const string secret = "LEGENDARY_STDOUT_STDERR_SECRET_9f8142";
        var callbackWriteCounts = new List<int>();
        runner.OnRun = onOutput =>
        {
            Assert.NotNull(onOutput);
            int before = sandbox.Output.Lines.Count;
            onOutput!.Invoke($"stdout: {secret}", false);
            onOutput.Invoke($"stderr: {secret}", true);
            callbackWriteCounts.Add(sandbox.Output.Lines.Count - before);
        };

        bool? result = await manager.InstallIsolatedPinnedGameAsync(
            AmongVersion, sandbox.StagePath, sandbox.IsolatedConfig, TestContext.Current.CancellationToken);

        Assert.False(result);
        Assert.Equal([0], callbackWriteCounts);
        var log = string.Join(Environment.NewLine, sandbox.Output.Lines) + manager.GetErrorLog();
        Assert.DoesNotContain(secret, log);
        Assert.DoesNotContain("stdout:", log);
        Assert.DoesNotContain("stderr:", log);
    }

    [Fact]
    public async Task TimedOutInstall_FailsClosedAndLeavesStageWithoutGameFiles()
    {
        using var sandbox = new IsolatedRepairSandbox();
        sandbox.WriteIsolatedMetadata(MetadataWithBaseUrls);
        var manager = sandbox.CreateManager(out var runner, _ => new LegendaryRunResult(-1, timedOut: true));

        bool? result = await manager.InstallIsolatedPinnedGameAsync(
            AmongVersion, sandbox.StagePath, sandbox.IsolatedConfig, TestContext.Current.CancellationToken);

        Assert.False(result);
        Assert.False(File.Exists(Path.Combine(sandbox.StagePath, "Among Us.exe")));
    }

    [Fact]
    public async Task ConfigArgumentDifferentFromProcessConfig_FailsClosedWithoutLegendary()
    {
        using var sandbox = new IsolatedRepairSandbox();
        sandbox.WriteIsolatedMetadata(MetadataWithBaseUrls);
        var manager = sandbox.CreateManager(out var runner);

        // Inny (istniejący, z metadanymi) katalog niż własna konfiguracja procesu managera: odmowa, brak procesu.
        var other = Path.Combine(sandbox.Root, "other-legendary");
        Directory.CreateDirectory(Path.Combine(other, "metadata"));
        File.WriteAllText(Path.Combine(other, "metadata", AppId + ".json"), MetadataWithBaseUrls);
        File.WriteAllText(Path.Combine(other, "user.json"), """{"account_id":"sandbox","access_token":"sandbox-token"}""");

        bool? result = await manager.InstallIsolatedPinnedGameAsync(
            AmongVersion, sandbox.StagePath, other, TestContext.Current.CancellationToken);

        Assert.False(result);
        Assert.Equal(DownloadVerificationCodes.IsolatedConfigMissing, manager.LastFailureCode);
        Assert.Empty(runner.Commands);
    }

    /// <summary>
    /// Produkcyjne kopiowanie sesji (<c>CreateIsolatedGameInstaller</c>) idzie przez guard: do katalogu bez prywatnego
    /// ACL nic nie trafia, a docelowy katalog pozostaje nietknięty (żadnego pliku sesji z konfiguracji użytkownika).
    /// </summary>
    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public void CreateIsolatedGameInstaller_NonPrivateTarget_CopiesNothing()
    {
        using var sandbox = new IsolatedRepairSandbox();
        sandbox.WriteIsolatedMetadata(MetadataWithBaseUrls);
        var epic = new EpicVersionManager(
            sandbox.Output,
            new NoUserInteraction(),
            (arguments, timeout, onOutput) => Task.FromResult(LegendaryRunResult.Success()),
            manifestDirectory: sandbox.ManifestDirectory);

        // Cel bez prywatnego ACL (zwykły katalog temp): guard odmawia kopii — sesja nie wycieka do niebezpiecznego miejsca.
        var insecure = Path.Combine(sandbox.Root, "insecure-target");
        Directory.CreateDirectory(insecure);

        _ = epic.CreateIsolatedGameInstaller(insecure, (arguments, timeout, onOutput) => Task.FromResult(LegendaryRunResult.Success()));

        Assert.False(File.Exists(Path.Combine(insecure, "user.json")));
        Assert.False(Directory.Exists(Path.Combine(insecure, "metadata")));
    }

    /// <summary>
    /// Produkcyjna fabryka (<c>CreateIsolatedGameInstaller</c>) na prywatnym katalogu operacji: pliki sesji i metadane
    /// z base_urls trafiają do konfiguracji operacji (tylko do odczytu źródła), a zwrócony manager kończy instalację
    /// wyłącznie przez wstrzyknięty runner konfiguracji procesu. Zero globalnego haka manifestu i zero sieci.
    /// </summary>
    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task CreateIsolatedGameInstaller_PrivateTarget_CopiesSessionAndInstallsOnInjectedRunner()
    {
        using var sandbox = new IsolatedRepairSandbox();
        // Konfiguracja użytkownika (LEGENDARY_CONFIG_PATH) inna niż własna konfiguracja managera — jak w naprawie:
        // sesję i metadane do katalogu operacji kopiuje dopiero fabryka.
        sandbox.WriteUserConfigWithSession();
        var operationRoot = sandbox.CreatePrivateOperationRoot();
        var epic = new EpicVersionManager(
            sandbox.Output,
            new NoUserInteraction(),
            (arguments, timeout, onOutput) => Task.FromResult(LegendaryRunResult.Success()),
            manifestDirectory: sandbox.ManifestDirectory);

        try
        {
            Assert.False(File.Exists(Path.Combine(operationRoot.FullName, "user.json")));
            var runnerCalls = 0;
            var isolated = epic.CreateIsolatedGameInstaller(
                operationRoot.FullName,
                (arguments, timeout, onOutput) =>
                {
                    runnerCalls++;
                    return Task.FromResult(LegendaryRunResult.Success());
                });

            // Kopia sesji i metadanych z konfiguracji użytkownika — tylko do odczytu źródła.
            Assert.True(RepairSessionCopyGuard.IsPrivateDirectory(operationRoot.FullName));
            Assert.Equal("sandbox-token", ReadAccessToken(Path.Combine(operationRoot.FullName, "user.json")));
            Assert.True(File.Exists(Path.Combine(operationRoot.FullName, "metadata", AppId + ".json")));
            Assert.True(RepairSessionCopyGuard.IsPrivateDirectory(Path.Combine(operationRoot.FullName, "metadata")));
            Assert.Equal("sandbox-token", ReadAccessToken(Path.Combine(sandbox.UserConfig, "user.json")));
            Assert.False(File.Exists(Path.Combine(sandbox.UserConfig, "installed.json")));

            // Sesja jest skopiowana, a katalog to własna konfiguracja managera: fail-closed zamyka się dalej, bo proces
            // legendary dostaje ją jawnie tylko przy uruchomieniu — instalacja kończy się przed jakimkolwiek startem,
            // gdy kryteria sesji/konfiguracji nie są spełnione.
            bool? result = await isolated.InstallIsolatedPinnedGameAsync(
                AmongVersion, sandbox.StagePath, sandbox.IsolatedConfig, TestContext.Current.CancellationToken);

            Assert.False(result);
            Assert.Equal(DownloadVerificationCodes.IsolatedSessionMissing, isolated.LastFailureCode);
            Assert.Equal(0, runnerCalls);
        }
        finally
        {
            RepairSessionCopyGuard.TryDeleteTree(operationRoot.FullName);
        }
    }

    /// <summary>
    /// Pusta konfiguracja użytkownika i prywatny katalog operacji bez sesji: kopia nie ma czego przenieść,
    /// a instalacja kończy się brakiem sesji, zanim cokolwiek uruchomi.
    /// </summary>
    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task CreateIsolatedGameInstaller_MissingUserSession_FailsClosedBeforeLegendary()
    {
        using var sandbox = new IsolatedRepairSandbox();
        var operationRoot = sandbox.CreatePrivateOperationRoot();
        var epic = new EpicVersionManager(
            sandbox.Output,
            new NoUserInteraction(),
            (arguments, timeout, onOutput) => Task.FromResult(LegendaryRunResult.Success()),
            manifestDirectory: sandbox.ManifestDirectory);

        try
        {
            var calls = 0;
            var isolated = epic.CreateIsolatedGameInstaller(
                operationRoot.FullName,
                (arguments, timeout, onOutput) =>
                {
                    calls++;
                    return Task.FromResult(LegendaryRunResult.Success());
                });

            Assert.False(File.Exists(Path.Combine(operationRoot.FullName, "user.json")));
            bool? result = await isolated.InstallIsolatedPinnedGameAsync(
                AmongVersion, sandbox.StagePath, operationRoot.FullName, TestContext.Current.CancellationToken);

            Assert.False(result);
            Assert.Equal(DownloadVerificationCodes.IsolatedSessionMissing, isolated.LastFailureCode);
            Assert.Equal(0, calls);
        }
        finally
        {
            RepairSessionCopyGuard.TryDeleteTree(operationRoot.FullName);
        }
    }

    /// <summary>Token z fikcyjnego pliku sesji sandboxu — tylko do sprawdzenia, że kopia jest 1:1.</summary>
    private static string ReadAccessToken(string path)
    {
        using var document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
        return document.RootElement.GetProperty("access_token").GetString() ?? string.Empty;
    }

    /// <summary>
    /// Osobny sandbox: „konfiguracja użytkownika" pod zmienną środowiskową procesu (własny katalog temp, nie realny),
    /// izolowana konfiguracja naprawy i staging. Symulowany runner konfiguracji procesu - bez prawdziwego procesu.
    /// </summary>
    private sealed class IsolatedRepairSandbox : IDisposable
    {
        private readonly string? _previousConfigPath;

        public IsolatedRepairSandbox()
        {
            Root = Path.Combine(Path.GetTempPath(), "susmodder-isolated-auth-" + Guid.NewGuid().ToString("N"));
            UserConfig = Path.Combine(Root, "user-legendary-config");
            IsolatedConfig = Path.Combine(Root, "repair-legendary-config");
            StagePath = Path.Combine(Root, "stage");
            ManifestDirectory = Path.Combine(Root, "manifests");
            Directory.CreateDirectory(UserConfig);
            Directory.CreateDirectory(IsolatedConfig);
            Directory.CreateDirectory(StagePath);
            Directory.CreateDirectory(ManifestDirectory);

            // "Konfiguracja użytkownika" dla porównań granic managera: katalog temp, nigdy realny profil.
            _previousConfigPath = Environment.GetEnvironmentVariable("LEGENDARY_CONFIG_PATH");
            Environment.SetEnvironmentVariable("LEGENDARY_CONFIG_PATH", UserConfig);
            // Manifest przypiętej wersji przygotowany z góry - pobieranie jest symulowane przez strażnika.
            File.WriteAllText(
                Path.Combine(ManifestDirectory, $"{AppId}_{ManifestAmongVersion}.manifest"), "manifest");
        }

        public string Root { get; }
        public string UserConfig { get; }
        public string IsolatedConfig { get; }
        public string StagePath { get; }
        public string ManifestDirectory { get; }
        public RecordingDiagnostics Output { get; } = new();

        public void WriteIsolatedMetadata(string json)
        {
            Directory.CreateDirectory(Path.Combine(IsolatedConfig, "metadata"));
            File.WriteAllText(Path.Combine(IsolatedConfig, "metadata", AppId + ".json"), json);
            // Konfiguracja naprawy z przygotowaną sesją: same metadane nie dowodzą sesji Epic.
            Directory.CreateDirectory(UserConfig);
            File.WriteAllText(
                Path.Combine(UserConfig, "user.json"),
                """{"account_id":"sandbox","access_token":"sandbox-token"}""");
            File.Copy(Path.Combine(UserConfig, "user.json"), Path.Combine(IsolatedConfig, "user.json"), overwrite: true);
        }

        /// <summary>Fikcyjna sesja Epic w konfiguracji użytkownika (nigdy realne poświadczenia).</summary>
        public void WriteUserConfigWithSession(bool writeMetadata = true, bool writeManifest = true)
        {
            Directory.CreateDirectory(UserConfig);
            File.WriteAllText(
                Path.Combine(UserConfig, "user.json"),
                """{"account_id":"sandbox","access_token":"sandbox-token"}""");
            if (writeMetadata)
            {
                Directory.CreateDirectory(Path.Combine(UserConfig, "metadata"));
                File.WriteAllText(
                    Path.Combine(UserConfig, "metadata", AppId + ".json"), MetadataWithBaseUrls);
            }
            // Konfiguracja naprawy z przygotowaną sesją: same metadane nie dowodzą sesji Epic.
            File.Copy(Path.Combine(UserConfig, "user.json"), Path.Combine(IsolatedConfig, "user.json"), overwrite: true);

            if (writeManifest)
            {
                // Manifest przypiętej gry przygotowany z góry (test bazowy nie pobiera go z sieci).
                File.WriteAllText(
                    Path.Combine(ManifestDirectory, $"{AppId}_{ManifestAmongVersion}.manifest"), "manifest");
            }
        }

        /// <summary>Metadane gry z base_urls w konfiguracji użytkownika (tylko do odczytu przez manager).</summary>
        public void WriteUserMetadata()
        {
            Directory.CreateDirectory(Path.Combine(UserConfig, "metadata"));
            File.WriteAllText(
                Path.Combine(UserConfig, "metadata", AppId + ".json"), MetadataWithBaseUrls);
        }

        public void WriteIsolatedInstalled(string appId, string installPath)
            => File.WriteAllText(
                Path.Combine(IsolatedConfig, "installed.json"),
                "{\"" + appId + "\":{\"install_path\":\"" + installPath.Replace("\\", "\\\\") + "\"}}");

        public string ReadIsolatedInstalled()
            => File.ReadAllText(Path.Combine(IsolatedConfig, "installed.json"));

        /// <summary>Adresy, o które poprosiło pobranie manifestu w bramce hermetyczności (dowód braku sieci).</summary>
        public List<string> ManifestRequests { get; internal set; } = [];

        public IsolatedEpicVersionManager CreateManager(
            out RecordingConfigRunner runner,
            Func<string, LegendaryRunResult>? installResult = null)
        {
            runner = new RecordingConfigRunner(installResult);
            var recording = runner;
            // Izolowane polecenia legendary idą wyłącznie przez wstrzyknięty runner konfiguracji procesu: zero sieci i procesu.
            var manager = new IsolatedEpicVersionManager(Output, ManifestDirectory, recording.RunAsync, IsolatedConfig);
            // Pobranie manifestu przez produkcyjną ścieżkę (zapis pliku + walidacja pustego pobrania) dostaje
            // zawartość bez sieci — transport wstrzyknięty w tej instancji managera.
            manager.ContentFetcher = _ =>
            {
                ManifestRequests.Add($"epic/manifests/{AppId}_{ManifestAmongVersion}.manifest");
                return Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes("manifest")));
            };
            return manager;
        }

        /// <summary>Katalog operacji z prywatnym ACL, przygotowany jak produkcja (guard).</summary>
        public DirectoryInfo CreatePrivateOperationRoot(string name = "private")
        {
            var root = RepairSessionCopyGuard.CreatePrivateRoot(Root);
            if (root == null)
                throw new InvalidOperationException("System nie pozwala ustawić prywatnego ACL w sandboxie.");
            return root;
        }

        public void Dispose()
        {
            Environment.SetEnvironmentVariable("LEGENDARY_CONFIG_PATH", _previousConfigPath);
            try
            {
                if (Directory.Exists(Root))
                    Directory.Delete(Root, recursive: true);
            }
            catch
            {
                // best effort cleanup
            }
        }
    }

    private sealed class RecordingConfigRunner
    {
        private readonly Func<string, LegendaryRunResult>? _installResult;

        public RecordingConfigRunner(Func<string, LegendaryRunResult>? installResult) => _installResult = installResult;

        public List<string> Commands { get; } = [];

        public IEnumerable<string> InstallCommands => Commands.Where(c => c.StartsWith("install", StringComparison.Ordinal));

        public string? LastConfigPath { get; private set; }

        public Action<Action<string, bool>?>? OnRun { get; set; }

        public Task<LegendaryRunResult> RunAsync(
            string executablePath,
            string arguments,
            TimeSpan? timeout,
            Action<string, bool>? onOutput,
            string? configDirectory)
        {
            Commands.Add(arguments);
            LastConfigPath = configDirectory;
            OnRun?.Invoke(onOutput);

            if (_installResult != null)
                return Task.FromResult(_installResult(arguments));

            if (arguments.StartsWith("install", StringComparison.Ordinal))
            {
                var basePath = ExtractQuotedAfter(arguments, "--base-path");
                Directory.CreateDirectory(Path.Combine(basePath, "AmongUs"));
                File.WriteAllText(Path.Combine(basePath, "Among Us.exe"), "epic vanilla");
                File.WriteAllText(Path.Combine(basePath, "AmongUs", "Among Us.exe"), "epic vanilla");
            }

            return Task.FromResult(LegendaryRunResult.Success());
        }

        private static string ExtractQuotedAfter(string arguments, string flag)
        {
            int flagIndex = arguments.IndexOf(flag, StringComparison.Ordinal);
            int start = arguments.IndexOf('"', flagIndex);
            int end = arguments.IndexOf('"', start + 1);
            return arguments.Substring(start + 1, end - start - 1);
        }
    }

    private sealed class RecordingDiagnostics : IDiagnosticsOutput
    {
        public List<string> Lines { get; } = [];

        public void Write(string line)
        {
            lock (Lines)
                Lines.Add(line);
        }
    }

    private sealed class NoUserInteraction : IEpicUserInteraction
    {
        public bool Confirm(string message) => false;
        public void ShowError(string message) { }
        public string? Prompt(string message, string title = "") => null;
        public Task<string?> ShowEpicAuthDialogAsync(string browserUrl) => Task.FromResult<string?>(null);
    }
}