using Microsoft.Extensions.Configuration;
using SUSModder.Core.Configuration;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Services;
using SUSModder.Core.Tests.Support;
using SUSModder.Core.Utilities;
using Xunit;

namespace SUSModder.Core.Tests.GameIntegration;

/// <summary>
/// Instalator (Epic i Steam) nie wolno skasować katalogu, którego <see cref="ModInstallTransaction"/>
/// nie zwalidowała i nie zbackupowała. Wiązanie <see cref="InstallTargetBinding"/> musi odmówić ZANIM
/// cokolwiek usunie; puste wiązanie = dzisiejsze zachowanie.
/// </summary>
public sealed class EpicInstallTargetBindingTests : IDisposable
{
    private readonly string _root;
    private readonly string _previousModsInstallPath;

    public EpicInstallTargetBindingTests()
    {
        // Ścieżka Steam czyta ustawienia przez "new UserSettingsService()"; bez repozytorium
        // sięgnęłaby do %APPDATA% użytkownika i mogłaby go nadpisać.
        UserSettingsService.SetDefaultRepository(new InMemorySettingsRepository());

        _previousModsInstallPath = PathSettings.ModsInstallPath;
        _root = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        PathSettings.SetCustomPath(_root);
    }

    // --- reguła decyzyjna (bez instalacji i bez sieci) ---

    [Fact]
    public void Decide_NoPreparedTarget_IsUnbound()
    {
        Assert.Equal(InstallTargetBinding.TargetAction.Unbound, InstallTargetBinding.Decide(null, _root));
        Assert.Equal(InstallTargetBinding.TargetAction.Unbound, InstallTargetBinding.Decide("   ", _root));
    }

    [Fact]
    public void Decide_DifferentDirectory_Refuses()
    {
        var prepared = Path.Combine(_root, "prepared");
        Assert.Equal(InstallTargetBinding.TargetAction.Refuse, InstallTargetBinding.Decide(prepared, Path.Combine(_root, "liczone")));
    }

    [Fact]
    public void Decide_SameDirectory_DifferentSeparatorOrCase_UsesPrepared()
    {
        var computed = Path.Combine(_root, "Bound");
        Assert.Equal(InstallTargetBinding.TargetAction.UsePrepared,
            InstallTargetBinding.Decide(computed + Path.DirectorySeparatorChar, computed));
        Assert.Equal(InstallTargetBinding.TargetAction.UsePrepared,
            InstallTargetBinding.Decide(Path.Combine(_root, "bOUND"), computed));
    }

    [Fact]
    public void Decide_PathThatCannotBeNormalised_Refuses()
    {
        var broken = _root + "\u0000";
        Assert.False(InstallTargetBinding.Matches(broken, _root));
        Assert.Equal(InstallTargetBinding.TargetAction.Refuse, InstallTargetBinding.Decide(_root, broken));
    }

    // --- Epic: prawdziwa ścieżka ModifyEpicAsync, transport podstawiony zamiast sieci ---

    [Fact]
    public async Task ModifyEpicAsync_PreparedTargetDiffers_RefusesBeforeDeleting()
    {
        var prepared = Path.Combine(_root, "prepared");
        Directory.CreateDirectory(prepared);
        // Instalator Epic czyści podkatalog "AmongUs" katalogu instancji.
        var computed = PrepareInstance(Path.Combine("drifted", "AmongUs"));

        var log = new TestDiagnosticsOutput();
        var manager = CreateEpicManager(log);
        manager.PreparedInstallTarget = prepared;

        Assert.False(await manager.ModifyEpicAsync(CreateEpicMod(computed)));

        Assert.Equal(DownloadVerificationCodes.TargetMismatch, manager.LastFailureCode);
        Assert.True(File.Exists(Marker(computed)), "Katalog liczony przez instalator nie wolno skasować.");
        Assert.Empty(Directory.EnumerateFileSystemEntries(prepared));
        Assert.Contains(log.Messages, line =>
            line.Contains(DownloadVerificationCodes.TargetMismatch, StringComparison.Ordinal)
            && line.Contains(computed, StringComparison.Ordinal)
            && line.Contains(prepared, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ModifyEpicAsync_PreparedTargetMatches_ComputedPathSkipsDelete()
    {
        // Inny separator końcowy i inna wielkość liter = ten sam katalog, więc instalacja idzie dalej
        // i nie kasuje przygotowanego celu powtórnie.
        var computed = PrepareInstance(Path.Combine("bound", "AmongUs"));
        var prepared = Path.Combine(Path.Combine(_root, "BOUND"), "AmongUs") + Path.DirectorySeparatorChar;

        var log = new TestDiagnosticsOutput();
        var manager = CreateEpicManager(log);
        manager.PreparedInstallTarget = prepared;

        Assert.False(await manager.ModifyEpicAsync(CreateEpicMod(computed)));

        Assert.NotEqual(DownloadVerificationCodes.TargetMismatch, manager.LastFailureCode);
        Assert.True(File.Exists(Marker(computed)), "Cel przygotowany przez transakcję nie wolno kasować ponownie.");
        Assert.DoesNotContain(log.Messages, line => line.Contains("Usuwam istniejący katalog", StringComparison.Ordinal));
        // Instalacja poszła dalej (poza próg), więc test nie jest pustym przejściem.
        Assert.Contains(log.Messages, line => line.Contains("Rozpakowuję archiwum moda", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ModifyEpicAsync_WithoutPreparedTarget_StillClearsComputedPath()
    {
        var computed = PrepareInstance(Path.Combine("legacy", "AmongUs"));
        var log = new TestDiagnosticsOutput();
        var manager = CreateEpicManager(log);

        Assert.False(await manager.ModifyEpicAsync(CreateEpicMod(computed)));

        Assert.NotEqual(DownloadVerificationCodes.TargetMismatch, manager.LastFailureCode);
        Assert.False(File.Exists(Marker(computed)), "Bez wiązania instalator czyści cel dokładnie jak wcześniej.");
        Assert.True(Directory.Exists(computed));
    }

    [Fact]
    public void EnsureEpicPayload_LeavesTransactionBackupAlone()
    {
        // Kopia transakcji jest rodzeństwem <mod>\AmongUs, więc leży w katalogu bazowym, który
        // EnsureEpicPayloadInsideGameDirectory zamiata do środka gry. Wchłonięta kopia zostałaby
        // usunięta razem z katalogiem gry przy następnej instalacji — znika ostatni ślad poprzedniej
        // wersji, choć UI obiecało „zachowaj ten folder" (SUS-58).
        var baseDirectory = Path.Combine(_root, "payload-mod");
        var gameDirectory = Path.Combine(baseDirectory, "AmongUs");
        Directory.CreateDirectory(gameDirectory);

        var backup = Path.Combine(baseDirectory, "AmongUs.backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(backup);
        File.WriteAllText(Path.Combine(backup, "old.txt"), "poprzednia wersja");

        var stray = Path.Combine(baseDirectory, "payload");
        Directory.CreateDirectory(stray);
        File.WriteAllText(Path.Combine(stray, "winhttp.dll"), "payload");

        CreateEpicManager(new TestDiagnosticsOutput()).EnsureEpicPayloadInsideGameDirectory(baseDirectory);

        // Zwykły payload nadal jest przenoszony do katalogu gry...
        Assert.Equal("payload", File.ReadAllText(Path.Combine(gameDirectory, "payload", "winhttp.dll")));
        Assert.False(File.Exists(Path.Combine(stray, "winhttp.dll")));
        // ...ale kopia transakcji zostaje nietknięta tam, gdzie ją zostawiono.
        Assert.Equal("poprzednia wersja", File.ReadAllText(Path.Combine(backup, "old.txt")));
        Assert.False(Directory.Exists(Path.Combine(gameDirectory, Path.GetFileName(backup))));
    }

    // --- Steam: InstallSteamAsync z archiwum z lokalnego serwera (bez sieci) ---

    [Fact]
    public async Task ModifyAsync_SteamPreparedTargetDiffers_RefusesBeforeDeleting()
    {
        var prepared = Path.Combine(_root, "steam-prepared");
        Directory.CreateDirectory(prepared);
        var computed = PrepareInstance("SteamMod");

        var log = new TestDiagnosticsOutput();
        var result = await InstallSteamAsync(computed, log, preparedTarget: prepared);

        Assert.False(result.Success);
        Assert.Equal(DownloadVerificationCodes.TargetMismatch, result.ErrorCode);
        Assert.True(File.Exists(Marker(computed)), "Katalog liczony przez instalator nie wolno skasować.");
        // Ścieżki to szczegół techniczny: należą do loga, a nie do komunikatu dla użytkownika
        // (komunikat PL/EN mapuje UI z ErrorCode).
        Assert.DoesNotContain(computed, result.ErrorMessage);
        Assert.Contains(log.Messages, line =>
            line.Contains(DownloadVerificationCodes.TargetMismatch, StringComparison.Ordinal)
            && line.Contains(computed, StringComparison.Ordinal)
            && line.Contains(prepared, StringComparison.Ordinal));
        // Odmowa zatrzymała instalację przed dalszymi krokami.
        Assert.DoesNotContain(log.Messages, line => line.Contains("[Vanilla] AmongVersion jest puste", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ModifyAsync_SteamPreparedTargetMatches_ComputedPathSkipsDelete()
    {
        var computed = PrepareInstance("SteamMod");
        var log = new TestDiagnosticsOutput();
        var result = await InstallSteamAsync(computed, log, preparedTarget: computed + Path.DirectorySeparatorChar);

        // Pusta AmongVersion = instalator i tak przerywa po przygotowaniu katalogu, więc test
        // nie dotyka vanilli ani sieci.
        Assert.False(result.Success);
        Assert.True(File.Exists(Marker(computed)), "Cel przygotowany przez transakcję nie wolno kasować ponownie.");
        Assert.DoesNotContain(log.Messages, line => line.Contains("Usuwam istniejący katalog moda", StringComparison.Ordinal));
        // Instalacja poszła dalej (poza próg), więc test nie jest pustym przejściem.
        Assert.Contains(log.Messages, line => line.Contains("[Vanilla] AmongVersion jest puste", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ModifyAsync_SteamWithoutPreparedTarget_StillClearsComputedPath()
    {
        var computed = PrepareInstance("SteamMod");
        var log = new TestDiagnosticsOutput();
        var result = await InstallSteamAsync(computed, log, preparedTarget: null);

        Assert.False(result.Success);
        Assert.False(File.Exists(Marker(computed)), "Bez wiązania instalator czyści cel dokładnie jak wcześniej.");
        Assert.Contains(log.Messages, line => line.Contains("Usuwam istniejący katalog moda", StringComparison.Ordinal));
    }

    private static EpicVersionManager CreateEpicManager(TestDiagnosticsOutput log)
    {
        var manager = new EpicVersionManager(log, new NoEpicInteraction());
        // Transport podstawiony zamiast sieci; archiwum jest celowo bezwartościowe, bo test kończy
        // się na weryfikacji celu instalacji.
        manager.ContentFetcher = _ => Task.FromResult<Stream>(new MemoryStream(new byte[] { 1, 2, 3 }));
        return manager;
    }

    /// <summary>
    /// Katalog, który faktycznie czyści instalator (dla Epic to podkatalog "AmongUs" instancji),
    /// razem z plikiem-markerem do sprawdzania, czy coś zostało skasowane.
    /// </summary>
    private string PrepareInstance(string relativeDirectory)
    {
        var instance = Path.Combine(_root, relativeDirectory);
        Directory.CreateDirectory(instance);
        File.WriteAllText(Marker(instance), "dane użytkownika");
        return instance;
    }

    private static string Marker(string instanceDirectory) => Path.Combine(instanceDirectory, "marker.txt");

    private static ModConfiguration CreateEpicMod(string gameDirectory) => new()
    {
        Id = 0,
        ModName = "Drifted",
        ModType = "full",
        // Instalator liczy katalog czyzczony przed instalacją z InstallPath (kończy się na "AmongUs")
        // i PathSettings.ModsInstallPath.
        InstallPath = gameDirectory,
        GitHubRepoOrLink = "https://example.invalid/mod.zip"
    };

    private async Task<ModInstallResult> InstallSteamAsync(
        string computedDirectory,
        TestDiagnosticsOutput log,
        string? preparedTarget)
    {
        using var server = new SingleResponseHttpServer(System.Text.Encoding.UTF8.GetBytes("mod-archive"));
        var mod = new ModConfiguration
        {
            Id = 0,
            // ModName musi być nazwą katalogu, który instalator policzy przez ResolveDefaultInstallDirectory.
            ModName = Path.GetFileName(computedDirectory),
            ModType = "full",
            ModVersion = "1.0.0",
            // Pusta wersja gry = instalacja przerywa tuż za testowanym progiem, bez vanilli i bez sieci.
            AmongVersion = "",
            GitHubRepoOrLink = server.Url
        };

        var manager = new ModManager(new ConfigurationBuilder().Build()) { PreparedInstallTarget = preparedTarget };
        var result = await manager.ModifyAsync(
            mod,
            new List<ModConfiguration> { mod },
            new PrivateSimpleProgressReporter(_ => { }),
            log,
            new ModManagerUserCallbacks(),
            "steam");

        return result;
    }

    private sealed class NoEpicInteraction : IEpicUserInteraction
    {
        public bool Confirm(string message) => false;
        public void ShowError(string message) { }
        public string? Prompt(string message, string title = "") => null;
        public Task<string?> ShowEpicAuthDialogAsync(string browserUrl) => Task.FromResult<string?>(null);
    }

    public void Dispose()
    {
        PathSettings.SetCustomPath(_previousModsInstallPath);
        UserSettingsService.ResetDefaultRepositoryForTests();

        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // pozostałość w katalogu tymczasowym testów
        }
    }
}
