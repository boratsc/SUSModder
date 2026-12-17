using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.GameIntegration;
using SUSModder.Tests.Headless;
using SUSModder.ViewModels;
using SUSModder.Views;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// SUS-70 partia 7: przepływ odinstalowania moda (MainWindowViewModel.UninstallAsync) na prawdziwym VM. Dialog potwierdzenia
/// (UninstallConfirmDialog) pokazuje się w nakładce testowego okna głównego (Application.ApplicationLifetime), a komunikaty i
/// pytania o podniesienie uprawnień to dialogi inline (ResolveInlineDialog). Prawdziwego UAC nigdy nie uruchamiamy: na
/// pytanie o uprawnienia zawsze odpowiadamy "nie". Wszystko na katalogach w katalogu tymczasowym testu.
/// </summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class UninstallFlowTests : MainWindowHeadlessTestBase
{
    private const string ModName = "TestMod";
    private const int ModId = 1;

    // Setter Application.ApplicationLifetime rzuca po starcie aplikacji, więc podmieniamy pole (tylko w testach).
    private static readonly System.Reflection.FieldInfo LifetimeField = typeof(Application)
        .GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
        .Single(f => f.FieldType == typeof(IApplicationLifetime));

    private IApplicationLifetime? _previousLifetime;
    private bool _lifetimeReplaced;
    private Window? _mainWindow;
    private RecordingModRepository _repo = null!;

    public override void Dispose()
    {
        if (_lifetimeReplaced)
            LifetimeField.SetValue(Application.Current, _previousLifetime);
        _mainWindow?.Close();
        base.Dispose();
    }

    /// <summary>Okno główne z nakładką modalną: bez niego Desktop.GetMainWindow() daje null i dialog potwierdzenia się anuluje.</summary>
    private ModalOverlayHost UseMainWindow()
    {
        var host = new ModalOverlayHost();
        _mainWindow = new Window { Width = 1000, Height = 800, Content = new Grid { Children = { host } } };
        _mainWindow.Show();
        _previousLifetime = Application.Current!.ApplicationLifetime;
        _lifetimeReplaced = true;
        LifetimeField.SetValue(Application.Current, new ClassicDesktopStyleApplicationLifetime { MainWindow = _mainWindow });
        return host;
    }

    private string CreateModDir(string name = ModName)
    {
        var dir = Path.Combine(ModsRoot, name);
        Directory.CreateDirectory(Path.Combine(dir, "BepInEx", "plugins"));
        File.WriteAllText(Path.Combine(dir, "mod.dll"), "x");
        File.WriteAllText(Path.Combine(dir, "BepInEx", "plugins", "plugin.dll"), "y");
        return dir;
    }

    /// <summary>VM z jednym modem; repozytorium konfiguracji zastąpione takim, które zapisuje (baza w pamięci rzuca przy zapisie).</summary>
    private async Task<MainWindowViewModel> OpenAsync(string? installPath)
    {
        var config = new ModConfiguration { Id = ModId, ModName = ModName, ModType = "full", InstallPath = installPath };
        var vm = await CreateViewModelAsync(config);
        _repo = new RecordingModRepository(new List<ModConfiguration> { config });
        ConfigManager.SetRepository(_repo);
        vm.SelectedMod = vm.Mods.Single();
        return vm;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what, int attempts = 1500)
    {
        for (var i = 0; i < attempts && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(condition(), $"Warunek nie został spełniony w limicie czasu: {what}.");
    }

    private static async Task<UninstallConfirmDialog> ConfirmDialogAsync(ModalOverlayHost host)
    {
        await WaitUntilAsync(() => host.TopDialog is UninstallConfirmDialog, "dialog potwierdzenia odinstalowania");
        return (UninstallConfirmDialog)host.TopDialog!;
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static Task StartUninstall(MainWindowViewModel vm) => vm.UninstallCommand.Execute().ToTask();

    private bool ConfigSavedAsUninstalled() => _repo.Saved.Any(s => s.Any(x => x.Id == ModId && x.InstallPath == string.Empty));

    private static void AssertToastCount(MainWindowViewModel vm, int expected) =>
        Assert.Equal(expected, vm.ToastService.ActiveToasts.Count(t => t.Title.StartsWith("Toast.ModDeleted", StringComparison.Ordinal)));

    // ---------- (a) odmowa i anulowanie ----------

    [AvaloniaFact]
    public async Task ConfirmDialog_ShowsModNameWithConfirmAndCancelAndLocksTheCardWhileOpen()
    {
        var host = UseMainWindow();
        var dir = CreateModDir();
        var vm = await OpenAsync(dir);

        var run = StartUninstall(vm);
        var dialog = await ConfirmDialogAsync(host);

        Assert.Equal($"Dialogs.Uninstall.MessageWithName|{ModName}", dialog.FindControl<TextBlock>("TitleText")!.Text);
        Assert.NotNull(dialog.GetButton("ConfirmButton"));
        Assert.NotNull(dialog.GetButton("CancelButton"));
        Assert.True(vm.SelectedMod!.IsInstalling);
        Assert.False(run.IsCompleted);
        Assert.True(Directory.Exists(dir));

        Click(dialog.GetButton("CancelButton"));
        await WaitUntilAsync(() => run.IsCompleted, "koniec odinstalowania");
        Assert.False(vm.SelectedMod.IsInstalling);
    }

    [AvaloniaFact]
    public async Task Cancel_ChangesNothing()
    {
        var host = UseMainWindow();
        var dir = CreateModDir();
        var vm = await OpenAsync(dir);

        var run = StartUninstall(vm);
        Click((await ConfirmDialogAsync(host)).GetButton("CancelButton"));
        await WaitUntilAsync(() => run.IsCompleted, "koniec odinstalowania");

        Assert.True(File.Exists(Path.Combine(dir, "mod.dll")));
        Assert.True(File.Exists(Path.Combine(dir, "BepInEx", "plugins", "plugin.dll")));
        Assert.Equal(dir, vm.SelectedMod!.InstallPath);
        Assert.False(ConfigSavedAsUninstalled());
        Assert.Equal(dir, _repo.GetAllMods().Single().InstallPath);
        AssertToastCount(vm, 0);
        Assert.False(vm.IsInlineDialogVisible);
        Assert.False(host.HasDialogs);
    }

    [AvaloniaFact]
    public async Task Escape_CancelsLikeTheCancelButton()
    {
        var host = UseMainWindow();
        var dir = CreateModDir();
        var vm = await OpenAsync(dir);

        var run = StartUninstall(vm);
        await ConfirmDialogAsync(host);
        _mainWindow!.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();
        await WaitUntilAsync(() => run.IsCompleted, "koniec odinstalowania");

        Assert.True(Directory.Exists(dir));
        Assert.Equal(dir, vm.SelectedMod!.InstallPath);
        AssertToastCount(vm, 0);
    }

    [AvaloniaFact]
    public async Task WithoutMainWindow_ConfirmDialogCannotOpenAndUninstallIsTreatedAsCancelled()
    {
        // Charakteryzacja: brak okna głównego (Desktop.GetMainWindow() == null) oznacza po cichu "anuluj", bez żadnego komunikatu.
        var dir = CreateModDir();
        var vm = await OpenAsync(dir);

        var run = vm.UninstallCommand.Execute().ToTask();
        await WaitUntilAsync(() => run.IsCompleted, "koniec odinstalowania");

        Assert.True(Directory.Exists(dir));
        Assert.Equal(dir, vm.SelectedMod!.InstallPath);
        Assert.False(vm.IsInlineDialogVisible);
        Assert.False(vm.SelectedMod.IsInstalling);
        AssertToastCount(vm, 0);
    }

    [AvaloniaFact]
    public async Task ModNotInstalled_DoesNothingAndShowsNoDialog()
    {
        var host = UseMainWindow();
        var vm = await OpenAsync(null);

        var run = vm.UninstallCommand.Execute().ToTask();
        await WaitUntilAsync(() => run.IsCompleted, "koniec odinstalowania");

        Assert.False(host.HasDialogs);
        Assert.False(vm.IsInlineDialogVisible);
        Assert.True(string.IsNullOrEmpty(vm.SelectedMod!.InstallPath));
        Assert.False(vm.SelectedMod.IsInstalling);
        AssertToastCount(vm, 0);
    }

    // ---------- (b) potwierdzenie ----------

    private async Task<(MainWindowViewModel Vm, string Dir)> ConfirmUninstallAsync(Action<string>? prepare = null, Action<string>? afterOpen = null)
    {
        var host = UseMainWindow();
        var dir = CreateModDir();
        prepare?.Invoke(dir);
        var vm = await OpenAsync(dir);
        afterOpen?.Invoke(dir);

        var run = StartUninstall(vm);
        Click((await ConfirmDialogAsync(host)).GetButton("ConfirmButton"));
        await WaitUntilAsync(() => run.IsCompleted, "koniec odinstalowania");
        return (vm, dir);
    }

    [AvaloniaFact]
    public async Task Confirm_DeletesModDirectoryWithItsContents()
    {
        var (_, dir) = await ConfirmUninstallAsync();

        Assert.False(Directory.Exists(dir));
        Assert.True(Directory.Exists(ModsRoot)); // katalog modów zostaje, znika tylko katalog moda
    }

    [AvaloniaFact]
    public async Task Confirm_ClearsInstallPathInConfigurationAndInTheCard()
    {
        var (vm, _) = await ConfirmUninstallAsync();

        Assert.True(ConfigSavedAsUninstalled());
        Assert.Equal(string.Empty, _repo.GetAllMods().Single().InstallPath);
        Assert.Equal(string.Empty, vm.SelectedMod!.InstallPath);
        Assert.False(vm.SelectedMod.IsInstalling);
    }

    [AvaloniaFact]
    public async Task Confirm_ShowsInfoToastAndNoDialog()
    {
        var (vm, _) = await ConfirmUninstallAsync();

        var toast = vm.ToastService.ActiveToasts.Single(t => t.Title.StartsWith("Toast.ModDeleted", StringComparison.Ordinal));
        Assert.Equal($"Toast.ModDeleted|{ModName}", toast.Title);
        Assert.Equal(ToastType.Info, toast.Type);
        Assert.False(vm.IsInlineDialogVisible);
        Assert.False(vm.SelectedMod!.IsInstalling);
    }

    [AvaloniaFact]
    public async Task Confirm_ReadOnlyFileInsideMod_IsStillRemoved()
    {
        var (vm, dir) = await ConfirmUninstallAsync(prepare: d =>
            File.SetAttributes(Path.Combine(d, "mod.dll"), FileAttributes.ReadOnly));

        Assert.False(Directory.Exists(dir));
        Assert.Equal(string.Empty, vm.SelectedMod!.InstallPath);
        Assert.True(ConfigSavedAsUninstalled());
    }

    [AvaloniaFact]
    public async Task Confirm_DirectoryAlreadyMissingOnDisk_StillClearsConfiguration()
    {
        // Katalog znika po wczytaniu listy (np. skasowany ręcznie), więc karta nadal ma InstallPath, a dialog się pokazuje.
        var (vm, _) = await ConfirmUninstallAsync(afterOpen: d => Directory.Delete(d, recursive: true));

        Assert.True(ConfigSavedAsUninstalled());
        Assert.Equal(string.Empty, vm.SelectedMod!.InstallPath);
        AssertToastCount(vm, 1);
    }

    [AvaloniaFact]
    public async Task Confirm_ModInstanceWithOwnGameExeInsideModsRoot_IsNotBlockedByTheGuard()
    {
        // Mod w ModsRoot ma własne Among Us.exe: straż go przepuszcza (blokuje tylko instalację gry poza katalogiem modów).
        var (vm, dir) = await ConfirmUninstallAsync(prepare: d => File.WriteAllText(Path.Combine(d, AmongUsPathDiscovery.GameExeName), "exe"));

        Assert.False(Directory.Exists(dir));
        Assert.Equal(string.Empty, vm.SelectedMod!.InstallPath);
    }

    // ---------- (c) straż ścieżki ----------

    /// <summary>
    /// Straż odrzuca ścieżkę przed dialogiem potwierdzenia: komunikat inline z kluczem i nazwą, a nic nie jest usuwane.
    /// Okna głównego celowo nie ma, więc nawet regres straży skończyłby się anulowaniem, nie skasowaniem katalogu.
    /// </summary>
    private async Task AssertGuardRejectsAsync(string installPath)
    {
        var vm = await OpenAsync(installPath);

        var run = vm.UninstallCommand.Execute().ToTask();
        await WaitUntilAsync(() => vm.IsInlineDialogVisible, "komunikat straży");

        Assert.Equal($"ModOperations.UnsafeUninstallPath|{ModName},{installPath}", vm.InlineDialogMessage);
        Assert.False(vm.IsInlineDialogConfirm);
        vm.ResolveInlineDialog(true);
        await WaitUntilAsync(() => run.IsCompleted, "koniec odinstalowania");

        Assert.False(ConfigSavedAsUninstalled());
        Assert.Equal(installPath, vm.SelectedMod!.InstallPath);
        Assert.False(vm.SelectedMod.IsInstalling);
        AssertToastCount(vm, 0);
    }

    [AvaloniaFact]
    public async Task Guard_ModsRootItself_ShowsUnsafePathMessageAndKeepsFiles()
    {
        var host = UseMainWindow();
        CreateModDir();

        await AssertGuardRejectsAsync(ModsRoot);

        Assert.False(host.HasDialogs); // dialogu potwierdzenia w ogóle nie było
        Assert.True(Directory.Exists(Path.Combine(ModsRoot, ModName)));
    }

    [AvaloniaFact]
    public async Task Guard_ParentOfModsRoot_ShowsUnsafePathMessage()
    {
        var parent = Directory.GetParent(ModsRoot)!.FullName;

        await AssertGuardRejectsAsync(parent);

        Assert.True(Directory.Exists(ModsRoot));
    }

    [AvaloniaFact]
    public async Task Guard_UserProfile_ShowsUnsafePathMessage()
    {
        await AssertGuardRejectsAsync(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    [AvaloniaFact]
    public async Task Guard_WindowsDirectory_ShowsUnsafePathMessage()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (string.IsNullOrEmpty(windows))
            return; // poza Windows nie ma katalogu systemowego Windows

        // Ścieżka musi istnieć, inaczej mod jest traktowany jak niezainstalowany i straż nie dochodzi do głosu.
        await AssertGuardRejectsAsync(windows);
    }

    [AvaloniaFact]
    public async Task Guard_DriveRoot_ShowsUnsafePathMessage()
    {
        await AssertGuardRejectsAsync(Path.GetPathRoot(ModsRoot)!);
    }

    [AvaloniaFact]
    public async Task Guard_DirectoryBelowGameInstallOutsideModsRoot_ShowsUnsafePathMessageAndKeepsFiles()
    {
        var game = Path.Combine(Root, "outside", "game");
        var nested = Path.Combine(game, "mods", "Nested");
        Directory.CreateDirectory(nested);
        var marker = Path.Combine(game, AmongUsPathDiscovery.GameExeName);
        File.WriteAllText(marker, "x");

        await AssertGuardRejectsAsync(nested);

        Assert.True(File.Exists(marker));
        Assert.True(Directory.Exists(nested));
    }

    [AvaloniaFact]
    public async Task Guard_SteamGameFolder_ShowsUnsafePathMessage()
    {
        var steam = Path.Combine(Root, "steamapps", "common", "Among Us");
        Directory.CreateDirectory(steam);

        await AssertGuardRejectsAsync(steam);
    }

    // ---------- (d) zablokowany plik (tylko Windows) ----------

    [AvaloniaFact]
    public async Task LockedFile_AsksForElevationInline_DecliningKeepsInstallPathAndShowsIncompleteUninstall()
    {
        if (!OperatingSystem.IsWindows())
            return; // Linux nie blokuje usuwania otwartych plików

        var host = UseMainWindow();
        var dir = CreateModDir();
        var locked = Path.Combine(dir, "mod.dll");
        var vm = await OpenAsync(dir);
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None);

        var run = StartUninstall(vm);
        Click((await ConfirmDialogAsync(host)).GetButton("ConfirmButton"));

        // Standardowe i wymuszone usunięcie trwają kilka sekund, potem pytanie o uprawnienia (dialog inline, nie okno UAC).
        await WaitUntilAsync(() => vm.IsInlineDialogVisible, "pytanie o podniesienie uprawnień", attempts: 3000);
        Assert.True(vm.IsInlineDialogConfirm);
        Assert.Contains(dir, vm.InlineDialogMessage);
        Assert.Contains(ModName, vm.InlineDialogMessage);

        vm.ResolveInlineDialog(false);
        await WaitUntilAsync(() => vm.IsInlineDialogVisible && !vm.IsInlineDialogConfirm, "komunikat o niepełnym odinstalowaniu");
        Assert.Equal($"ModOperations.IncompleteUninstall|{ModName},{dir}", vm.InlineDialogMessage);
        Assert.Equal("ModOperations.IncompleteUninstallTitle", vm.InlineDialogTitle);

        vm.ResolveInlineDialog(true);
        await WaitUntilAsync(() => run.IsCompleted, "koniec odinstalowania");

        Assert.True(File.Exists(locked));
        Assert.Equal(dir, vm.SelectedMod!.InstallPath);
        Assert.False(ConfigSavedAsUninstalled());
        Assert.Equal(dir, _repo.GetAllMods().Single().InstallPath);
        AssertToastCount(vm, 0);
        Assert.False(vm.SelectedMod.IsInstalling);
    }

    [AvaloniaFact]
    public async Task LockedFile_AfterReleasingTheLock_UninstallCanBeRetried()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var host = UseMainWindow();
        var dir = CreateModDir();
        var vm = await OpenAsync(dir);
        var hold = new FileStream(Path.Combine(dir, "mod.dll"), FileMode.Open, FileAccess.Read, FileShare.None);
        try
        {
            var first = StartUninstall(vm);
            Click((await ConfirmDialogAsync(host)).GetButton("ConfirmButton"));
            await WaitUntilAsync(() => vm.IsInlineDialogVisible, "pytanie o podniesienie uprawnień", attempts: 3000);
            vm.ResolveInlineDialog(false);
            await WaitUntilAsync(() => vm.IsInlineDialogVisible && !vm.IsInlineDialogConfirm, "komunikat o niepełnym odinstalowaniu");
            vm.ResolveInlineDialog(true);
            await WaitUntilAsync(() => first.IsCompleted, "koniec pierwszej próby");
        }
        finally
        {
            hold.Dispose();
        }
        Assert.Equal(dir, vm.SelectedMod!.InstallPath);

        var second = StartUninstall(vm);
        Click((await ConfirmDialogAsync(host)).GetButton("ConfirmButton"));
        await WaitUntilAsync(() => second.IsCompleted, "koniec drugiej próby");

        Assert.False(Directory.Exists(dir));
        Assert.Equal(string.Empty, vm.SelectedMod.InstallPath);
        Assert.True(ConfigSavedAsUninstalled());
    }

    [AvaloniaFact]
    public async Task AllRequests_StayOnFakeHost()
    {
        var (_, _) = await ConfirmUninstallAsync();
        await Task.Delay(300); // zadania z konstruktora VM mogą jeszcze wysyłać żądania

        Assert.All(Http.Requests, uri => Assert.Equal(FakeHost, uri.Host));
    }

    /// <summary>Repozytorium konfiguracji, które pamięta migawki zapisów (InstallPath każdego moda w chwili SaveAllMods).</summary>
    private sealed class RecordingModRepository(List<ModConfiguration> mods) : IModRepository
    {
        public List<(int Id, string? InstallPath)[]> Saved { get; } = new();

        public List<ModConfiguration> GetAllMods() => mods;
        public void SaveAllMods(List<ModConfiguration> m) => Saved.Add(m.Select(x => (x.Id, x.InstallPath)).ToArray());
        public void UpdateMod(ModConfiguration mod) => Saved.Add(new[] { (mod.Id, mod.InstallPath) });
        public void DeleteMod(int id) { }
        public void ClearCache() { }
        public Task<bool> RefreshFromApiAsync() => Task.FromResult(false);
        public Task<bool> ApplyRemoteCatalogAsync(List<ModConfiguration> apiMods) => Task.FromResult(false);
        public bool UpdatePopularity(IReadOnlyDictionary<int, int> popularityById) => false;
        public void SaveModVirusTotalData(int modId, string? scanStatus, string? permalink, string? lastCheckedAt,
            string? stats, string? aiReviewStatus, string? aiReviewSummary) { }
    }
}
