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
    private readonly TempDirectory _temp = new("target-binding");
    private readonly string _previousModsInstallPath;
    private string _root => _temp.Path;

    public EpicInstallTargetBindingTests()
    {
        // Ścieżka Steam czyta ustawienia przez "new UserSettingsService()"; bez repozytorium
        // sięgnęłaby do %APPDATA% użytkownika i mogłaby go nadpisać.
        UserSettingsService.SetDefaultRepository(new InMemorySettingsRepository());

        _previousModsInstallPath = PathSettings.ModsInstallPath;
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

        var log = new RecordingDiagnosticsOutput();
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

        var log = new RecordingDiagnosticsOutput();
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
    public async Task ModifyEpicAsync_WithoutPreparedTarget_EmptyTargetAllowed()
    {
        // Cel jest pusty: to instalacja pierwszy raz w tym folderze, więc fail closed (SUS-27) jej nie blokuje.
        var computed = PrepareEmptyInstance(Path.Combine("legacy", "AmongUs"));
        var log = new RecordingDiagnosticsOutput();
        var manager = CreateEpicManager(log);

        Assert.False(await manager.ModifyEpicAsync(CreateEpicMod(computed))); // błędne archiwum

        Assert.NotEqual(DownloadVerificationCodes.TargetMismatch, manager.LastFailureCode);
        Assert.NotEqual(DownloadVerificationCodes.TargetUndeclared, manager.LastFailureCode);
        Assert.True(Directory.Exists(computed));
    }

    [Fact]
    public async Task ModifyEpicAsync_WithoutPreparedTarget_NonEmptyTargetRefusedBeforeDeleting()
    {
        // SUS-27: bez transakcji nie ma kopii, więc niepusty cel nie może zostać wyczyszczony.
        var computed = PrepareInstance(Path.Combine("undeclared", "AmongUs"));
        var log = new RecordingDiagnosticsOutput();
        var manager = CreateEpicManager(log);

        Assert.False(await manager.ModifyEpicAsync(CreateEpicMod(computed)));

        Assert.Equal(DownloadVerificationCodes.TargetUndeclared, manager.LastFailureCode);
        Assert.Equal("dane użytkownika", File.ReadAllText(Marker(computed)));
        // Odmowa zatrzymała instalację przed jakimkolwiek usunięciem i przed rozpakowaniem.
        Assert.DoesNotContain(log.Messages, line => line.Contains("Usuwam istniejący katalog", StringComparison.Ordinal));
        Assert.DoesNotContain(log.Messages, line => line.Contains("Rozpakowuję archiwum moda", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ModifyEpicAsync_WithoutPreparedTarget_FileInPlaceRefused()
    {
        // Plik w miejscu celu: instalator odmawia z TargetUndeclared zamiast rzucać z CreateDirectory.
        var computed = Path.Combine(_root, "file-target", "AmongUs");
        Directory.CreateDirectory(Path.GetDirectoryName(computed)!);
        File.WriteAllText(computed, "nie katalog");
        var log = new RecordingDiagnosticsOutput();
        var manager = CreateEpicManager(log);

        Assert.False(await manager.ModifyEpicAsync(CreateEpicMod(computed)));

        Assert.Equal(DownloadVerificationCodes.TargetUndeclared, manager.LastFailureCode);
        Assert.Equal("nie katalog", File.ReadAllText(computed));
    }

    [Fact]
    public async Task ModifyEpicAsync_WithoutPreparedTarget_MissingTargetAllowedAndFailedAttemptLeavesNothing()
    {
        // Nieistniejący cel = pierwsza instalacja; fail closed nie może jej zablokować.
        var computed = Path.Combine(_root, "fresh", "AmongUs");
        var log = new RecordingDiagnosticsOutput();
        var manager = CreateEpicManager(log);

        Assert.False(await manager.ModifyEpicAsync(CreateEpicMod(computed))); // błędne archiwum

        Assert.NotEqual(DownloadVerificationCodes.TargetUndeclared, manager.LastFailureCode);
        // Instalacja przeszła próg i doszła do rozpakowania...
        Assert.Contains(log.Messages, line => line.Contains("Rozpakowuję archiwum moda", StringComparison.Ordinal));
        // ...a nieudana próba nie zostawia w celu niczego, co blokowałoby ponowienie (SUS-67).
        Assert.False(Directory.Exists(computed) && Directory.EnumerateFileSystemEntries(computed).Any());
        var parent = Path.GetDirectoryName(computed)!;
        Assert.False(Directory.Exists(parent) && Directory.GetDirectories(parent, "*.staging-*").Length > 0);
    }

    [Fact]
    public async Task ModifyEpicAsync_WithoutPreparedTarget_CopiesThroughStagingAndPublishesComplete()
    {
        // SUS-67: pierwsza instalacja kopiuje do katalogu roboczego i publikuje go dopiero po pełnym kopiowaniu.
        var computed = Path.Combine(_root, "staged", "AmongUs");
        var repository = new Moq.Mock<SUSModder.Core.Data.IModRepository>();
        repository.Setup(r => r.GetAllMods()).Returns(new List<ModConfiguration>());
        ConfigManager.SetRepository(repository.Object);

        var manager = CreateEpicManager(new RecordingDiagnosticsOutput());
        manager.ContentFetcher = _ => Task.FromResult<Stream>(new MemoryStream(ZipWith(
            ("winhttp.dll", "loader"), ("BepInEx/plugins/Mod.dll", "plugin"))));

        Assert.True(await manager.ModifyEpicAsync(CreateEpicMod(computed)));

        Assert.Equal("plugin", File.ReadAllText(Path.Combine(computed, "BepInEx", "plugins", "Mod.dll")));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(computed)!, "*.staging-*"));
    }

    private static byte[] ZipWith(params (string Name, string Content)[] entries)
    {
        using var buffer = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(content);
            }
        }
        return buffer.ToArray();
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

        CreateEpicManager(new RecordingDiagnosticsOutput()).EnsureEpicPayloadInsideGameDirectory(baseDirectory);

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

        var log = new RecordingDiagnosticsOutput();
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
        var log = new RecordingDiagnosticsOutput();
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
    public async Task ModifyAsync_SteamWithoutPreparedTarget_EmptyTargetAllowed()
    {
        // Cel jest pusty: pierwsza instalacja w tym folderze jest nadal dozwolona (SUS-27).
        var computed = PrepareEmptyInstance("SteamMod");
        var log = new RecordingDiagnosticsOutput();
        var result = await InstallSteamAsync(computed, log, preparedTarget: null);

        // Pusta AmongVersion = instalator przerywa po przygotowaniu katalogu, więc test nie dotyka
        // vanilli ani sieci — a to dowodzi, że fail closed przepuścił pusty cel.
        Assert.False(result.Success);
        Assert.NotEqual(DownloadVerificationCodes.TargetUndeclared, result.ErrorCode);
        Assert.Contains(log.Messages, line => line.Contains("[Vanilla] AmongVersion jest puste", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ModifyAsync_SteamWithoutPreparedTarget_NonEmptyTargetRefusedBeforeDeleting()
    {
        // SUS-27: bez transakcji nie ma kopii, więc niepusty cel nie może zostać wyczyszczony.
        var computed = PrepareInstance("SteamMod");
        var log = new RecordingDiagnosticsOutput();
        var result = await InstallSteamAsync(computed, log, preparedTarget: null);

        Assert.False(result.Success);
        Assert.Equal(DownloadVerificationCodes.TargetUndeclared, result.ErrorCode);
        Assert.Equal("dane użytkownika", File.ReadAllText(Marker(computed)));
        // Szczegóły (ścieżka) należą do loga, a nie do komunikatu dla użytkownika.
        Assert.DoesNotContain(computed, result.ErrorMessage);
        Assert.Contains(log.Messages, line =>
            line.Contains(DownloadVerificationCodes.TargetUndeclared, StringComparison.Ordinal)
            && line.Contains(computed, StringComparison.Ordinal));
        Assert.DoesNotContain(log.Messages, line => line.Contains("Usuwam istniejący katalog moda", StringComparison.Ordinal));
        // Odmowa zatrzymała instalację przed dalszymi krokami.
        Assert.DoesNotContain(log.Messages, line => line.Contains("[Vanilla] AmongVersion jest puste", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ModifyAsync_SteamWithoutPreparedTarget_FileInPlaceRefused()
    {
        // Plik w miejscu celu: instalator odmawia z TargetUndeclared, plik zostaje.
        // Instalator Steam liczy cel z ModName, więc plik musi leżeć dokładnie tam, gdzie katalog.
        var computed = Path.Combine(_root, "SteamMod");
        File.WriteAllText(computed, "nie katalog");
        var log = new RecordingDiagnosticsOutput();
        var result = await InstallSteamAsync(computed, log, preparedTarget: null);

        Assert.False(result.Success);
        Assert.Equal(DownloadVerificationCodes.TargetUndeclared, result.ErrorCode);
        Assert.Equal("nie katalog", File.ReadAllText(computed));
    }

    [Fact]
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public async Task ModifyEpicAsync_WithoutPreparedTarget_UnreadableTargetRefused()
    {
        // Nieczytelny katalog: straż łapie błąd wyliczenia i odmawia z TargetUndeclared.
        var computed = PrepareInstance(Path.Combine("unreadable", "AmongUs"));
        if (!TryDenyListDirectory(computed))
        {
            Assert.Skip("System nie pozwala odebrać prawa odczytu katalogu w środowisku testowym.");
            return;
        }

        try
        {
            if (CanEnumerate(computed))
            {
                Assert.Skip("Odmowa ACL nie blokuje wyliczenia w tym środowisku.");
                return;
            }

            var log = new RecordingDiagnosticsOutput();
            var manager = CreateEpicManager(log);

            Assert.False(await manager.ModifyEpicAsync(CreateEpicMod(computed)));

            Assert.Equal(DownloadVerificationCodes.TargetUndeclared, manager.LastFailureCode);
            Assert.True(Directory.Exists(computed));
        }
        finally
        {
            TryAllowListDirectory(computed);
        }
    }

    [Fact]
    public async Task ModifyAsync_SteamWithoutPreparedTarget_MissingTargetIsCreated()
    {
        // Nieistniejący cel = pierwsza instalacja; fail closed nie może jej zablokować.
        var computed = Path.Combine(_root, "fresh-steam", "SteamMod");
        var log = new RecordingDiagnosticsOutput();
        var result = await InstallSteamAsync(computed, log, preparedTarget: null);

        Assert.False(result.Success);
        Assert.NotEqual(DownloadVerificationCodes.TargetUndeclared, result.ErrorCode);
        Assert.Contains(log.Messages, line => line.Contains("[Vanilla] AmongVersion jest puste", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ModifyAsync_SteamWithoutPreparedTarget_FailedInstallPreservesExistingFiles()
    {
        var computed = PrepareInstance("SteamMod");
        var result = await InstallSteamAsync(computed, new RecordingDiagnosticsOutput(), preparedTarget: null);

        Assert.False(result.Success);
        Assert.Equal("dane użytkownika", File.ReadAllText(Marker(computed)));
    }

    private static EpicVersionManager CreateEpicManager(RecordingDiagnosticsOutput log)
    {
        var manager = new EpicVersionManager(log, new NullEpicUserInteraction());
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

    /// <summary>Pusty katalog docelowy = pierwsza instalacja w tym folderze (dozwolona bez transakcji).</summary>
    private string PrepareEmptyInstance(string relativeDirectory)
    {
        var instance = Path.Combine(_root, relativeDirectory);
        Directory.CreateDirectory(instance);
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
        RecordingDiagnosticsOutput log,
        string? preparedTarget)
    {
        using var server = new SingleResponseHttpServer(System.Text.Encoding.UTF8.GetBytes("mod-archive"), "/artifact.dll");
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

    private static bool CanEnumerate(string directory)
    {
        try
        {
            _ = Directory.EnumerateFileSystemEntries(directory).FirstOrDefault();
            return true;
        }
        catch
        {
            return false;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static bool TryDenyListDirectory(string directory)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            var everyone = new System.Security.Principal.SecurityIdentifier(
                System.Security.Principal.WellKnownSidType.WorldSid, null);
            var security = new DirectoryInfo(directory).GetAccessControl();
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                everyone,
                System.Security.AccessControl.FileSystemRights.ListDirectory,
                System.Security.AccessControl.AccessControlType.Deny));
            new DirectoryInfo(directory).SetAccessControl(security);
            return true;
        }
        catch
        {
            return false;
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void TryAllowListDirectory(string directory)
    {
        try
        {
            var everyone = new System.Security.Principal.SecurityIdentifier(
                System.Security.Principal.WellKnownSidType.WorldSid, null);
            var security = new DirectoryInfo(directory).GetAccessControl();
            security.RemoveAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                everyone,
                System.Security.AccessControl.FileSystemRights.ListDirectory,
                System.Security.AccessControl.AccessControlType.Deny));
            new DirectoryInfo(directory).SetAccessControl(security);
        }
        catch
        {
            // Best effort: katalog tymczasowy i tak znika w Dispose.
        }
    }

    public void Dispose()
    {
        PathSettings.SetCustomPath(_previousModsInstallPath);
        UserSettingsService.ResetDefaultRepositoryForTests();
        _temp.Dispose();
    }
}
