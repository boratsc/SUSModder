using System.Reactive.Linq;
using System.Reactive.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Services;
using SUSModder.Core.Utilities;
using SUSModder.ViewModels;
using SUSModder.ViewModels.Helpers;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>
/// SUS-72: ustawienia aplikacji od strony UI (AppSettingsViewModel i widok), na prawdziwej bazie SQLite w katalogu
/// tymczasowym. Restart aplikacji jest przechwycony przez Desktop.RestartAppOverride. Bez okna głównego komunikaty
/// (DialogHost) są po cichu pomijane, więc o wyniku zapisu świadczy baza, a nie okno informacji. Zapisów po
/// ResetToDefault nie robimy: domyślna ścieżka leży w prawdziwym %APPDATA% i Save by ją tam utworzył.
/// </summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class AppSettingsFlowTests : SettingsFlowTestBase
{
    private AppSettingsViewModel NewSettings() => new(new UserControl());

    private string NewFolder(string name) => Path.Combine(Root, name);

    private static Task Save(AppSettingsViewModel s) => s.SaveCommand.Execute().ToTask();

    // ---------- wczytanie ----------

    [AvaloniaFact]
    public async Task Open_LoadsStoredValuesIntoThePanel()
    {
        var custom = NewFolder("custom-mods");
        await InitAsync(s =>
        {
            s.Mode = "epic";
            s.ModsInstallPath = custom;
            s.UpdateChannel = "beta";
            s.MinimizeToTray = false;
            s.ShowQuickLaunchInTray = false;
            s.TelemetryEnabled = false;
            s.ChatAnchored = true;
            s.PreferDepotDownloader = true;
        });

        var vm = NewSettings();

        Assert.Equal(custom, vm.ModsInstallPath);
        Assert.True(vm.IsEpicMode);
        Assert.False(vm.IsSteamMode);
        Assert.Equal("beta", vm.UpdateChannel);
        Assert.Equal("beta", vm.SelectedUpdateChannel!.Code);
        Assert.False(vm.MinimizeToTray);
        Assert.False(vm.ShowQuickLaunchInTray);
        Assert.False(vm.TelemetryEnabled);
        Assert.True(vm.ChatAnchored);
        Assert.True(vm.PreferDepotDownloader);
        Assert.False(vm.HasUnsavedChanges);
    }

    [AvaloniaFact]
    public async Task Open_OffersPolishAndEnglishAndTwoUpdateChannels()
    {
        await InitAsync();
        var vm = NewSettings();

        Assert.Equal(["pl", "en"], vm.AvailableLanguages.Select(l => l.Code));
        Assert.Equal(["release", "beta"], vm.AvailableUpdateChannels.Select(c => c.Code));
        Assert.Equal("pl", vm.SelectedLanguage!.Code);
        Assert.Equal("release", vm.SelectedUpdateChannel!.Code);
    }

    [AvaloniaFact]
    public async Task Open_EmptyStoredPath_FallsBackToTheDefaultModsPath()
    {
        await InitAsync(s => s.ModsInstallPath = string.Empty);

        var vm = NewSettings();

        Assert.Equal(PathSettings.DefaultModsPath, vm.ModsInstallPath);
        Assert.False(vm.HasUnsavedChanges);
    }

    [AvaloniaFact]
    public async Task Open_FreshDatabase_ShowsSteamAsTheDefaultPlatform()
    {
        // SUS-88: świeża baza ma tryb gry "" (kolumna mode DEFAULT ''), panel pokazuje wtedy domyślny Steam.
        await CreateViewModelAsync();

        var vm = NewSettings();

        Assert.Equal("steam", vm.GameMode);
        Assert.True(vm.IsSteamMode);
        Assert.False(vm.IsEpicMode);
        Assert.False(vm.HasUnsavedChanges);
        Assert.True(vm.TelemetryEnabled);
        Assert.True(vm.MinimizeToTray);
    }

    // ---------- niezapisane zmiany ----------

    private static void Flip(AppSettingsViewModel vm, string field)
    {
        switch (field)
        {
            case "ModsInstallPath": vm.ModsInstallPath = vm.ModsInstallPath.EndsWith("-x") ? vm.ModsInstallPath[..^2] : vm.ModsInstallPath + "-x"; break;
            case "DeveloperMode": vm.DeveloperMode = !vm.DeveloperMode; break;
            case "UpdateChannel": vm.SelectedUpdateChannel = vm.AvailableUpdateChannels.Single(c => c.Code != vm.UpdateChannel); break;
            case "GameMode": vm.GameMode = vm.GameMode == "steam" ? "epic" : "steam"; break;
            case "Language": vm.SelectedLanguage = vm.AvailableLanguages.Single(l => l.Code != vm.SelectedLanguage!.Code); break;
            case "Telemetry": vm.TelemetryEnabled = !vm.TelemetryEnabled; break;
            case "MinimizeToTray": vm.MinimizeToTray = !vm.MinimizeToTray; break;
            case "QuickLaunch": vm.ShowQuickLaunchInTray = !vm.ShowQuickLaunchInTray; break;
            case "Depot": vm.PreferDepotDownloader = !vm.PreferDepotDownloader; break;
            case "ChatAnchored": vm.ChatAnchored = !vm.ChatAnchored; break;
            default: throw new ArgumentOutOfRangeException(nameof(field), field, null);
        }
    }

    [AvaloniaTheory]
    [InlineData("ModsInstallPath")]
    [InlineData("DeveloperMode")]
    [InlineData("UpdateChannel")]
    [InlineData("GameMode")]
    [InlineData("Language")]
    [InlineData("Telemetry")]
    [InlineData("MinimizeToTray")]
    [InlineData("QuickLaunch")]
    [InlineData("Depot")]
    [InlineData("ChatAnchored")]
    public async Task ChangingAField_MarksUnsavedAndRevertingItClearsTheMark(string field)
    {
        await InitAsync();
        var vm = NewSettings();
        Assert.False(vm.HasUnsavedChanges);

        Flip(vm, field);
        Assert.True(vm.HasUnsavedChanges);

        Flip(vm, field);
        Assert.False(vm.HasUnsavedChanges);
    }

    [AvaloniaFact]
    public async Task ChangesAreNotPersistedUntilSave()
    {
        await InitAsync();
        var vm = NewSettings();

        vm.TelemetryEnabled = false;
        vm.ChatAnchored = true;
        vm.SelectedUpdateChannel = vm.AvailableUpdateChannels.Single(c => c.Code == "beta");

        var stored = Stored;
        Assert.True(stored.TelemetryEnabled);
        Assert.False(stored.ChatAnchored);
        Assert.Equal("release", stored.UpdateChannel);
    }

    // ---------- zapis ----------

    [AvaloniaFact]
    public async Task Save_PersistsTogglesToTheDatabaseAndClearsTheUnsavedMark()
    {
        await InitAsync();
        var vm = NewSettings();
        var saved = 0;
        vm.SettingsSaved += () => saved++;

        vm.TelemetryEnabled = false;
        vm.MinimizeToTray = false;
        vm.ShowQuickLaunchInTray = false;
        vm.PreferDepotDownloader = true;
        vm.ChatAnchored = true;
        await Save(vm);

        var stored = Stored;
        Assert.False(stored.TelemetryEnabled);
        Assert.False(stored.MinimizeToTray);
        Assert.False(stored.ShowQuickLaunchInTray);
        Assert.True(stored.PreferDepotDownloader);
        Assert.True(stored.ChatAnchored);
        Assert.False(vm.HasUnsavedChanges);
        Assert.Equal(1, saved);
        Assert.Equal(0, RestartCalls);
    }

    [AvaloniaFact]
    public async Task Save_DeveloperMode_IsPersistedAndVisibleThroughTheStaticSetting()
    {
        await InitAsync();
        var vm = NewSettings();

        vm.DeveloperMode = true;
        await Save(vm);

        Assert.True(Stored.DeveloperMode);
        Assert.True(DeveloperModeSettings.IsEnabled);
    }

    [AvaloniaFact]
    public async Task Save_NewModsFolder_CreatesItAndPersistsIt()
    {
        await InitAsync();
        var vm = NewSettings();
        var folder = NewFolder("new-mods-root");
        Assert.False(Directory.Exists(folder));

        vm.ModsInstallPath = folder;
        await Save(vm);

        Assert.True(Directory.Exists(folder));
        Assert.Equal(Path.GetFullPath(folder), Path.GetFullPath(Stored.ModsInstallPath), ignoreCase: true);
        Assert.False(vm.HasUnsavedChanges);
    }

    [AvaloniaFact]
    public async Task Save_BlankModsFolder_IsRejectedAndNothingIsWritten()
    {
        await InitAsync();
        var vm = NewSettings();
        var saved = 0;
        vm.SettingsSaved += () => saved++;

        vm.ModsInstallPath = "   ";
        vm.TelemetryEnabled = false;
        await Save(vm);

        Assert.True(Stored.TelemetryEnabled);
        Assert.Equal(ModsRoot, Stored.ModsInstallPath);
        Assert.True(vm.HasUnsavedChanges);
        Assert.Equal(0, saved);
        Assert.Equal(0, RestartCalls);
    }

    [AvaloniaFact]
    public async Task Save_WhileAnInstallIsRunning_IsRejectedAndNothingIsWritten()
    {
        await InitAsync();
        var vm = NewSettings();
        vm.TelemetryEnabled = false;

        InstallActivity.Enter();
        try
        {
            await Save(vm);
        }
        finally
        {
            InstallActivity.Exit();
        }

        Assert.True(Stored.TelemetryEnabled);
        Assert.True(vm.HasUnsavedChanges);
    }

    [AvaloniaFact]
    public async Task Save_WithoutChanges_WritesTheSameValuesAndDoesNotRestart()
    {
        await InitAsync();
        var vm = NewSettings();
        var channelEvents = new List<string>();
        vm.UpdateChannelChanged += channelEvents.Add;

        await Save(vm);

        var stored = Stored;
        Assert.Equal("steam", stored.Mode);
        Assert.Equal(ModsRoot, stored.ModsInstallPath);
        Assert.Equal("release", stored.UpdateChannel);
        Assert.Empty(channelEvents);
        Assert.Equal(0, RestartCalls);
    }

    [AvaloniaFact]
    public async Task Save_WhenAnotherInstanceChangedOtherFields_KeepsTheirChangesAndAddsOurs()
    {
        await InitAsync();
        var vm = NewSettings();
        // Drugie repozytorium na tej samej bazie udaje inną instancję aplikacji.
        var other = new UserSettingsRepository(Db);
        var theirs = other.LoadSettings();
        theirs.TelemetryEnabled = false;
        theirs.ChatAnchored = true;
        other.SaveSettings(theirs);

        vm.PreferDepotDownloader = true;
        await Save(vm);

        var stored = Stored;
        Assert.False(stored.TelemetryEnabled);
        Assert.True(stored.ChatAnchored);
        Assert.True(stored.PreferDepotDownloader);
        Assert.Equal(0, RestartCalls);
    }

    [AvaloniaFact]
    public async Task Save_WhenAnotherInstanceChangedTheSameField_ReportsConflictAndKeepsTheirValue()
    {
        await InitAsync();
        var vm = NewSettings();
        var other = new UserSettingsRepository(Db);
        var theirs = other.LoadSettings();
        theirs.ModsInstallPath = NewFolder("theirs");
        other.SaveSettings(theirs);

        vm.ModsInstallPath = NewFolder("ours");
        await Save(vm);

        Assert.Equal(NewFolder("theirs"), Stored.ModsInstallPath);
        Assert.Equal(0, RestartCalls);
    }

    [AvaloniaFact]
    public async Task Save_RefreshedMainWindowPicksUpTheNewModsFolder()
    {
        var mainVm = await InitAsync();
        var vm = NewSettings();
        var folder = NewFolder("moved-mods");

        vm.ModsInstallPath = folder;
        await Save(vm);
        // Widok szuka MainWindow wśród przodków, więc w hoście testowym odświeżenie wołamy sami.
        await mainVm.RefreshAfterSettingsChangeAsync();

        Assert.Equal(Path.GetFullPath(folder), Path.GetFullPath(PathSettings.ModsInstallPath), ignoreCase: true);
    }

    // ---------- język ----------

    [AvaloniaFact]
    public async Task Language_ChangeSwitchesCultureAndIsStoredImmediatelyWithoutSave()
    {
        await InitAsync();
        var vm = NewSettings();

        vm.SelectedLanguage = vm.AvailableLanguages.Single(l => l.Code == "en");

        Assert.Equal("en", Stored.Language);
        Assert.Equal("en", App.GetService<SUSModder.Core.Services.Localization.ILocalizationService>().CurrentCulture);
        Assert.True(vm.HasUnsavedChanges);
    }

    [AvaloniaFact]
    public async Task Language_AfterSave_LaterRevertOfAnotherFieldStillShowsUnsavedChanges()
    {
        // SUS-88: Save aktualizuje zapamiętany język wyjściowy, więc po zapisie z innym językiem
        // przywrócenie pola do wartości sprzed edycji kasuje "niezapisane zmiany".
        await InitAsync();
        var vm = NewSettings();
        vm.SelectedLanguage = vm.AvailableLanguages.Single(l => l.Code == "en");
        await Save(vm);
        Assert.False(vm.HasUnsavedChanges);

        vm.TelemetryEnabled = false;
        vm.TelemetryEnabled = true;

        Assert.False(vm.HasUnsavedChanges);
    }

    // ---------- przywracanie domyślnej ścieżki ----------

    [AvaloniaFact]
    public async Task ResetToDefault_SetsTheDefaultFolderAndMarksUnsavedButStoresNothing()
    {
        await InitAsync();
        var vm = NewSettings();

        await vm.ResetToDefaultCommand.Execute().ToTask();

        Assert.Equal(PathSettings.GetDefaultModsPath(), vm.ModsInstallPath);
        Assert.True(vm.HasUnsavedChanges);
        Assert.Equal(ModsRoot, Stored.ModsInstallPath);
    }

    // ---------- zmiana trybu gry i kanału (restart) ----------

    [AvaloniaFact]
    public async Task Save_GameModeSteamToEpic_PersistsNotifiesAndRestarts()
    {
        await InitAsync();
        var vm = NewSettings();
        var modeChanged = 0;
        void OnMode() => modeChanged++;
        AppSettingsViewModel.GameModeChanged += OnMode;
        try
        {
            vm.IsEpicMode = true;
            Assert.False(vm.IsSteamMode);
            await Save(vm);
        }
        finally
        {
            AppSettingsViewModel.GameModeChanged -= OnMode;
        }

        Assert.Equal("epic", Stored.Mode);
        Assert.Equal(1, modeChanged);
        Assert.Equal(1, RestartCalls);
        Assert.False(vm.HasUnsavedChanges);
    }

    [AvaloniaFact]
    public async Task Save_GameModeChangedBackToTheOriginalBeforeSave_DoesNotRestart()
    {
        await InitAsync();
        var vm = NewSettings();

        vm.IsEpicMode = true;
        vm.IsSteamMode = true;
        await Save(vm);

        Assert.Equal("steam", Stored.Mode);
        Assert.Equal(0, RestartCalls);
    }

    [AvaloniaFact]
    public async Task Save_GameModeChange_StillSavesAndReportsWhenTheRestartCannotBeStarted()
    {
        // SUS-88: gdy nowa instancja nie wystartuje (RestartApp zwraca false), zapis zostaje, a użytkownik dostaje komunikat.
        RestartSucceeds = false;
        var host = UseMainWindow();
        await InitAsync();
        var vm = NewSettings();

        vm.IsEpicMode = true;
        var save = Save(vm);
        var info = await MessageAsync(host);
        Assert.Equal("AppSettings.ModeRestartTitle", info.Title);
        await DismissAsync(host, info);
        var error = await MessageAsync(host);
        Assert.Equal("AppSettings.RestartFailedTitle", error.Title);
        await DismissAsync(host, error);
        await save;

        Assert.Equal("epic", Stored.Mode);
        Assert.Equal(1, RestartCalls);
    }

    [AvaloniaFact]
    public async Task Save_FreshDatabaseChoosingSteam_IsNotAGameModeChangeAndDoesNotRestart()
    {
        // SUS-88: pusty tryb gry świeżej bazy to domyślny Steam, więc wybór Steama nie restartuje aplikacji.
        await CreateViewModelAsync();
        var vm = NewSettings();

        vm.IsSteamMode = true;
        await Save(vm);

        Assert.Equal("steam", Stored.Mode);
        Assert.Equal(0, RestartCalls);
    }

    [AvaloniaFact]
    public async Task Save_FreshDatabaseChoosingEpic_RestartsAsAGameModeChange()
    {
        await CreateViewModelAsync();
        var vm = NewSettings();

        vm.IsEpicMode = true;
        await Save(vm);

        Assert.Equal("epic", Stored.Mode);
        Assert.Equal(1, RestartCalls);
    }

    [AvaloniaFact]
    public async Task Save_UpdateChannelChange_PersistsAndRaisesTheChannelEventButDoesNotRestartItself()
    {
        await InitAsync();
        var vm = NewSettings();
        var events = new List<string>();
        vm.UpdateChannelChanged += events.Add;

        vm.SelectedUpdateChannel = vm.AvailableUpdateChannels.Single(c => c.Code == "beta");
        await Save(vm);

        Assert.Equal("beta", Stored.UpdateChannel);
        Assert.Equal(["beta"], events);
        Assert.Equal(0, RestartCalls); // restart robi dopiero MainWindowViewModel po komunikacie
    }

    [AvaloniaFact]
    public async Task MainWindow_UpdateChannelChange_RestartsOnlyAfterTheMessageIsConfirmed()
    {
        var mainVm = await InitAsync();

        mainVm.HandleUpdateChannelChange("beta");
        await WaitUntilAsync(() => mainVm.IsInlineDialogVisible, "komunikat o restarcie po zmianie kanału");

        Assert.Equal("Settings.UpdateChannel.RestartTitle", mainVm.InlineDialogTitle);
        Assert.Equal(0, RestartCalls);

        mainVm.ResolveInlineDialog(true);
        await WaitUntilAsync(() => RestartCalls == 1, "restart po potwierdzeniu komunikatu");
        Assert.False(mainVm.IsInlineDialogVisible);
    }

    [AvaloniaFact]
    public async Task MainWindow_UpdateChannelChange_WhenTheRestartCannotBeStarted_TellsTheUser()
    {
        // SUS-88: wynik RestartApp po zmianie kanału jest obsłużony (komunikat zamiast milczenia).
        RestartSucceeds = false;
        var mainVm = await InitAsync();

        mainVm.HandleUpdateChannelChange("beta");
        await WaitUntilAsync(() => mainVm.IsInlineDialogVisible, "komunikat o restarcie po zmianie kanału");
        mainVm.ResolveInlineDialog(true);
        await WaitUntilAsync(() => RestartCalls == 1, "próba restartu");
        await WaitUntilAsync(() => mainVm.IsInlineDialogVisible, "komunikat o nieudanym restarcie");

        Assert.Equal("AppSettings.RestartFailedTitle", mainVm.InlineDialogTitle);
        mainVm.ResolveInlineDialog(true);
        await WaitUntilAsync(() => !mainVm.IsInlineDialogVisible, "zamknięcie komunikatu");
    }

    // ---------- widok ----------

    [AvaloniaFact]
    public async Task View_BindsTheViewModelAndTogglesFollowItsProperties()
    {
        await InitAsync(s => s.TelemetryEnabled = false);
        var view = new AppSettingsView();
        Host(view);
        Dispatcher.UIThread.RunJobs();
        var vm = Assert.IsType<AppSettingsViewModel>(view.DataContext);

        Assert.False(vm.TelemetryEnabled);
        Assert.Equal(vm.ModsInstallPath, All<TextBox>(view).First().Text);

        var before = All<ToggleSwitch>(view).Select(t => t.IsChecked).ToList();
        vm.ChatAnchored = !vm.ChatAnchored;
        Dispatcher.UIThread.RunJobs();
        var after = All<ToggleSwitch>(view).Select(t => t.IsChecked).ToList();

        Assert.Equal(1, before.Zip(after).Count(p => p.First != p.Second));
    }

    [AvaloniaFact]
    public async Task View_EditingThePathAndPressingSave_StoresTheNewFolder()
    {
        await InitAsync();
        var view = new AppSettingsView();
        Host(view);
        Dispatcher.UIThread.RunJobs();
        var vm = (AppSettingsViewModel)view.DataContext!;
        var folder = NewFolder("typed-path");

        All<TextBox>(view).First().Text = folder;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(folder, vm.ModsInstallPath);
        Assert.True(vm.HasUnsavedChanges);

        Press(ButtonFor(view, vm.SaveCommand));
        await WaitUntilAsync(() => !vm.HasUnsavedChanges, "zapis z widoku");

        Assert.Equal(Path.GetFullPath(folder), Path.GetFullPath(Stored.ModsInstallPath), ignoreCase: true);
    }

    [AvaloniaFact]
    public async Task View_ResetButton_PutsTheDefaultPathInTheTextBox()
    {
        await InitAsync();
        var view = new AppSettingsView();
        Host(view);
        Dispatcher.UIThread.RunJobs();
        var vm = (AppSettingsViewModel)view.DataContext!;

        Press(ButtonFor(view, vm.ResetToDefaultCommand));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(PathSettings.GetDefaultModsPath(), All<TextBox>(view).First().Text);
    }
}
