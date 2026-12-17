using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SUSModder.Core.Configuration;
using SUSModder.Core.Services;
using SUSModder.Core.Utilities;
using SUSModder.Tests.Headless;
using SUSModder.ViewModels;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// SUS-72: reset fabryczny od strony UI (AppSettingsViewModel.FactoryResetCommand): dialog potwierdzenia w nakładce okna
/// głównego, potem usunięcie katalogów modów, flaga resetu danych aplikacji na następny start i restart (przechwycony).
/// Katalog danych aplikacji i ścieżka modów są przekierowane na katalog testu. Mody w domyślnym katalogu
/// (%APPDATA%\Among Us - Mody) serwis kasuje, więc testy akceptacji nie ruszają maszyny, na której ten katalog istnieje.
/// </summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class FactoryResetFlowTests : SettingsFlowTestBase
{
    private string Outside => Path.Combine(Root, "custom-location");

    private string Dir(string path, string file = "mod.dll")
    {
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, file), "x");
        return path;
    }

    private ModConfiguration[] _catalog = [];

    // Katalog ustawiamy po utworzeniu VM: CreateViewModelAsync podmienia repozytorium na puste.
    private void SetCatalog(params ModConfiguration[] mods) => _catalog = mods;

    private static ModConfiguration Mod(int id, string name, string installPath, string type = "full") =>
        new() { Id = id, ModName = name, ModType = type, InstallPath = installPath };

    private async Task<AppSettingsViewModel> OpenAsync()
    {
        await InitAsync();
        ConfigManager.SetRepository(new InMemoryModRepository(_catalog.ToList()));
        ConfigManager.InvalidateConfigCache();
        return new AppSettingsViewModel(new UserControl());
    }

    // Serwis resetu kasuje też domyślny katalog modów z prawdziwego %APPDATA%. Pusty katalog po teście odtwarzamy,
    // a gdy ma zawartość, testy akceptacji nic nie robią (nie ruszamy danych maszyny).
    private readonly bool _defaultFolderExistedEmpty =
        Directory.Exists(PathSettings.DefaultModsPath) && !Directory.EnumerateFileSystemEntries(PathSettings.DefaultModsPath).Any();

    public override void Dispose()
    {
        if (_defaultFolderExistedEmpty)
            Directory.CreateDirectory(PathSettings.DefaultModsPath);
        base.Dispose();
    }

    private static bool RealDefaultModsFolderExists() =>
        Directory.Exists(PathSettings.DefaultModsPath) && Directory.EnumerateFileSystemEntries(PathSettings.DefaultModsPath).Any();

    private static async Task<FactoryResetConfirmDialog> DialogAsync(ModalOverlayHost host)
    {
        await WaitUntilAsync(() => host.TopDialog is FactoryResetConfirmDialog, "dialog resetu fabrycznego");
        return (FactoryResetConfirmDialog)host.TopDialog!;
    }

    private async Task AcceptAsync(AppSettingsViewModel vm, ModalOverlayHost host)
    {
        var run = vm.FactoryResetCommand.Execute().ToTask();
        Click((await DialogAsync(host)).GetButton("ResetButton"));
        await WaitUntilAsync(() => run.IsCompleted, "koniec resetu fabrycznego");
        await run;
    }

    private string SeedAppData()
    {
        Dir(Path.Combine(AppData, "logs"), "old.log");
        File.WriteAllText(Path.Combine(AppData, "notes.txt"), "x");
        File.WriteAllText(Path.Combine(AppData, PackOwnerTokenStore.FileName), "secret");
        return AppData;
    }

    private static string PendingFlag => ApplicationFactoryResetService.PendingResetFlagPath;
    private static string OnboardingFlag => ApplicationFactoryResetService.ForceOnboardingFlagPath;

    // ---------- odmowa ----------

    [AvaloniaFact]
    public async Task Dialog_ShowsLocalizedTitleWithResetAndCancelButtons()
    {
        var host = UseMainWindow();
        var vm = await OpenAsync();

        var run = vm.FactoryResetCommand.Execute().ToTask();
        var dialog = await DialogAsync(host);

        Assert.Equal("Tools.FactoryReset.Title", dialog.FindControl<TextBlock>("TitleText")!.Text);
        Assert.NotNull(dialog.GetButton("ResetButton"));
        Assert.NotNull(dialog.GetButton("CancelButton"));
        Assert.False(run.IsCompleted);

        Click(dialog.GetButton("CancelButton"));
        await WaitUntilAsync(() => run.IsCompleted, "koniec po anulowaniu");
    }

    [AvaloniaFact]
    public async Task Cancel_ChangesNothingAndDoesNotRestart()
    {
        var host = UseMainWindow();
        var inRoot = Dir(Path.Combine(ModsRoot, "InRoot"));
        var custom = Dir(Path.Combine(Outside, "Custom"));
        SetCatalog(Mod(1, "Custom", custom), Mod(2, "InRoot", inRoot));
        SeedAppData();
        var vm = await OpenAsync();

        var run = vm.FactoryResetCommand.Execute().ToTask();
        Click((await DialogAsync(host)).GetButton("CancelButton"));
        await WaitUntilAsync(() => run.IsCompleted, "koniec po anulowaniu");

        Assert.True(File.Exists(Path.Combine(inRoot, "mod.dll")));
        Assert.True(File.Exists(Path.Combine(custom, "mod.dll")));
        Assert.True(File.Exists(Path.Combine(AppData, "notes.txt")));
        Assert.False(File.Exists(PendingFlag));
        Assert.Equal(0, RestartCalls);
        Assert.False(host.HasDialogs);
    }

    [AvaloniaFact]
    public async Task WithoutMainWindow_NothingHappensAndNoRestart()
    {
        // Charakteryzacja: bez okna głównego (Desktop.GetMainWindow() == null) reset jest po cichu anulowany.
        var inRoot = Dir(Path.Combine(ModsRoot, "InRoot"));
        SetCatalog(Mod(2, "InRoot", inRoot));
        var vm = await OpenAsync();

        var run = vm.FactoryResetCommand.Execute().ToTask();
        await WaitUntilAsync(() => run.IsCompleted, "koniec resetu bez okna");

        Assert.True(Directory.Exists(inRoot));
        Assert.False(File.Exists(PendingFlag));
        Assert.Equal(0, RestartCalls);
    }

    // ---------- przyjęcie ----------

    [AvaloniaFact]
    public async Task Accept_DeletesModsRootAndCustomInstallsButNotUnrelatedFolders()
    {
        if (RealDefaultModsFolderExists()) return;
        var host = UseMainWindow();
        var inRoot = Dir(Path.Combine(ModsRoot, "InRoot"));
        var custom = Dir(Path.Combine(Outside, "Custom"));
        var unrelated = Dir(Path.Combine(Root, "unrelated"), "keep.txt");
        SetCatalog(Mod(1, "Custom", custom), Mod(2, "InRoot", inRoot));
        var vm = await OpenAsync();

        await AcceptAsync(vm, host);

        Assert.False(Directory.Exists(ModsRoot));
        Assert.False(Directory.Exists(custom));
        Assert.True(Directory.Exists(Outside)); // znika tylko katalog moda, nie jego rodzic
        Assert.True(File.Exists(Path.Combine(unrelated, "keep.txt")));
        Assert.Equal(1, RestartCalls);
    }

    [AvaloniaFact]
    public async Task Accept_KeepsVanillaAndSteamGameFolders()
    {
        if (RealDefaultModsFolderExists()) return;
        var host = UseMainWindow();
        var vanilla = Dir(Path.Combine(Outside, "vanilla-copy"));
        var steamGame = Dir(Path.Combine(Outside, "steamapps", "common", "Among Us"), "notes.txt");
        var custom = Dir(Path.Combine(Outside, "Custom"));
        SetCatalog(Mod(5, "Vanilla copy", vanilla, type: "Vanilla"), Mod(8, "SteamPack", steamGame), Mod(1, "Custom", custom));
        var vm = await OpenAsync();

        await AcceptAsync(vm, host);

        Assert.True(File.Exists(Path.Combine(vanilla, "mod.dll")));
        Assert.True(File.Exists(Path.Combine(steamGame, "notes.txt")));
        Assert.False(Directory.Exists(custom));
    }

    [AvaloniaFact]
    public async Task Accept_OnlySchedulesTheAppDataResetAndLeavesAppDataUntouchedUntilNextStart()
    {
        if (RealDefaultModsFolderExists()) return;
        var host = UseMainWindow();
        SeedAppData();
        var vm = await OpenAsync();

        await AcceptAsync(vm, host);

        Assert.True(File.Exists(PendingFlag));
        Assert.True(DateTime.TryParse(File.ReadAllText(PendingFlag), out _));
        Assert.True(File.Exists(Path.Combine(AppData, "notes.txt")));
        Assert.True(File.Exists(Path.Combine(AppData, "logs", "old.log")));
        Assert.False(File.Exists(OnboardingFlag));
        Assert.Equal(1, RestartCalls);
    }

    [AvaloniaFact]
    public async Task Accept_ThenNextStart_ClearsAppDataKeepsOwnerTokensAndForcesOnboarding()
    {
        if (RealDefaultModsFolderExists()) return;
        var host = UseMainWindow();
        SeedAppData();
        var vm = await OpenAsync();
        await AcceptAsync(vm, host);

        var completed = ApplicationFactoryResetService.CompletePendingApplicationDataResetIfNeeded();

        Assert.True(completed);
        Assert.False(File.Exists(Path.Combine(AppData, "notes.txt")));
        Assert.False(Directory.Exists(Path.Combine(AppData, "logs")));
        Assert.Equal("secret", File.ReadAllText(Path.Combine(AppData, PackOwnerTokenStore.FileName)));
        Assert.False(File.Exists(PendingFlag));
        Assert.Equal("factory-reset", File.ReadAllText(OnboardingFlag));
    }

    [AvaloniaFact]
    public async Task Accept_WhenModsFolderIsAlreadyGone_StillSchedulesTheResetAndRestarts()
    {
        if (RealDefaultModsFolderExists()) return;
        var host = UseMainWindow();
        Directory.Delete(ModsRoot, recursive: true);
        SetCatalog();
        var vm = await OpenAsync();

        await AcceptAsync(vm, host);

        Assert.True(File.Exists(PendingFlag));
        Assert.Equal(1, RestartCalls);
    }

    [AvaloniaFact]
    public async Task Accept_WhenTheRestartCannotBeStarted_KeepsTheAppOpenAndTellsTheUser()
    {
        // SUS-88: wynik RestartApp jest obsłużony: mody są już skasowane i flaga resetu czeka na następny start,
        // a aplikacja zostaje otwarta z komunikatem zamiast zamykać się lub milczeć.
        if (RealDefaultModsFolderExists()) return;
        RestartSucceeds = false;
        var host = UseMainWindow();
        var inRoot = Dir(Path.Combine(ModsRoot, "InRoot"));
        SetCatalog(Mod(2, "InRoot", inRoot));
        var vm = await OpenAsync();

        var run = vm.FactoryResetCommand.Execute().ToTask();
        Click((await DialogAsync(host)).GetButton("ResetButton"));
        var error = await MessageAsync(host);
        Assert.Equal("Tools.FactoryReset.RestartFailedTitle", error.Title);
        await DismissAsync(host, error);
        await WaitUntilAsync(() => run.IsCompleted, "koniec resetu fabrycznego");

        Assert.False(Directory.Exists(inRoot));
        Assert.True(File.Exists(PendingFlag));
        Assert.Equal(1, RestartCalls);
        Assert.False(host.HasDialogs);
    }

    // ---------- przycisk w widoku ----------

    [AvaloniaFact]
    public async Task View_FactoryResetButton_OpensTheSameConfirmDialog()
    {
        var host = UseMainWindow();
        await InitAsync();
        var view = new AppSettingsView();
        Host(view);
        Dispatcher.UIThread.RunJobs();
        var vm = (AppSettingsViewModel)view.DataContext!;

        Press(ButtonFor(view, vm.FactoryResetCommand));
        var dialog = await DialogAsync(host);
        Click(dialog.GetButton("CancelButton"));
        await WaitUntilAsync(() => !host.HasDialogs, "zamknięcie dialogu");

        Assert.Equal(0, RestartCalls);
        Assert.False(File.Exists(PendingFlag));
    }
}
