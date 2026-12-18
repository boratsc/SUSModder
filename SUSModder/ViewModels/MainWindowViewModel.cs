using ReactiveUI;
using System.Collections.ObjectModel;
using System.Reactive;
using System.Reactive.Disposables;
using System.Reactive.Linq;
using System.Linq;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Markup.Xaml;
using System;
using System.ComponentModel;
using SUSModder.Core.Services;
using SUSModder.Core.Services.Localization;
using SUSModder.Core.Configuration;
using Avalonia.Controls;
using SUSModder.Core.Repositories;
using SUSModder.Views;
using Avalonia.Controls.ApplicationLifetimes;
using System.Threading.Tasks;
using System.IO;
using SUSModder.Core.GameIntegration;
using System.Collections.Generic;
using SUSModder.Services;
using System.Windows.Input;
using SUSModder.ViewModels.Helpers;
using Microsoft.Extensions.Configuration;
using FluentIcons.Common;
using SUSModder.Core.Diagnostics;

namespace SUSModder.ViewModels
{
    /// <summary>
    /// Main ViewModel dla głównego okna aplikacji SUSModder.
    /// Zarządza listą modów, instalacją, aktualizacją i uruchamianiem gry Among Us.
    ///
    /// Podzielony na partial classes dla lepszej organizacji:
    /// - MainWindowViewModel.Main.cs - Properties, Fields, Constructor
    /// - MainWindowViewModel.Helpers.cs - Platform detection, Refresh logic
    /// - MainWindowViewModel.ModOperations.cs - Install, Update, Uninstall
    /// - MainWindowViewModel.GameLaunch.cs - Launch logic (Steam/Epic)
    /// - MainWindowViewModel.Updates.cs - Update checking and processing
    /// - MainWindowViewModel.DllManagement.cs - DLL mod management
    /// - MainWindowViewModel.Dialogs.cs - Dialog methods
    /// - MainWindowViewModel.Initialization.cs - App initialization
    /// - MainWindowViewModel.AppSettings.cs - application settings
    /// - MainWindowViewModel.AppSettings.cs - Settings management
    /// - MainWindowViewModel.ExternalActions.cs - External actions (Discord, donations, etc.)
    /// </summary>
    public partial class MainWindowViewModel : ViewModelBase, IDisposable
    {
        #region Private Fields

        private bool _isPaneOpen;
        private bool _isFabModPackActionsExpanded;
        private ModItem? _selectedMod;

        private bool _isInfoPanelVisible = false;
        private string _appVersion = string.Empty;
        private string _windowTitle = "SUSModder";
        private bool _isAdditionalActionsVisible = false;
        private List<ModConfiguration> _loadedConfigs = new();
        private UserInteractionService _userInteractionService;
        private readonly DllModificationService _dllModificationService;
        private readonly SUSModder.Core.Services.Localization.ILocalizationService _localizationService;
        private Microsoft.Extensions.Configuration.IConfiguration? _configuration;
        private SUSModder.Core.Diagnostics.IDiagnosticsOutput? _diagnosticsOutput;
        private readonly UserSettingsService _userSettingsService;
        private SUSModder.Core.Services.ModSecurityScanService? _securityScanService;
        private bool _isDllModificationsVisible = false;
        private ObservableCollection<ModItem> _dllMods = new();
        private ModItem? _selectedDllMod;
        private ObservableCollection<ModItem> _availableFullMods = new();
        private bool _isDllInstallDialogVisible = false;
        private ObservableCollection<ModItem> _modsWithDllInstalled = new();
        private ObservableCollection<ModItem> _modsWithoutDllInstalled = new();
        private bool _isModContentVisible = false;
        private bool _isSUStatsConfigVisible = false;
        private bool _isAppSettingsVisible = false;
        private bool _isRepairOptionsVisible = false;
        private bool _isRepairSteamPlatform = true;
        private bool _isDllSelectionModalVisible = false;
        private DllModSelectionViewModel? _dllSelectionModalViewModel;
        private bool _isVersionSelectionModalVisible = false;
        private VersionSelectionViewModel? _versionSelectionModalViewModel;
        private bool _isPostInstallSuccessVisible = false;
        private PostInstallSuccessViewModel? _postInstallSuccessViewModel;
        private bool _isPostInstallFailureVisible = false;
        private PostInstallFailureViewModel? _postInstallFailureViewModel;
        private bool _isAmongUsNotFoundVisible = false;
        private AmongUsNotFoundViewModel? _amongUsNotFoundViewModel;
        private TaskCompletionSource<AmongUsNotFoundResult>? _amongUsNotFoundCompletionSource;

        // Flaga blokująca interakcję podczas inicjalizacji aplikacji
        private bool _isInitializing = true;

        /// <summary>
        /// Podczas odświeżania listy modów ignoruj chwilowe null z ListBox.SelectedItem
        /// oraz nie zamykaj paneli narzędziowych / modala.
        /// </summary>
        private bool _suppressSelectedModPanelReset;

        private bool _pendingModsListRefresh;
        private bool _pendingModsListRefreshCheckUpdates = true;

        // Zarządzanie wielokrotnymi instalacjami i dialogami DLL
        private int _activeInstallationsCount = 0;
        private readonly object _installationLock = new object();
        private readonly List<(ModItem mod, string platform)> _pendingDllDialogs = new List<(ModItem, string)>();

        /// <summary>
        /// Synchronizuje IsAnyModInstalling z _activeInstallationsCount.
        /// Wywoływana po każdej zmianie licznika instalacji.
        /// </summary>
        private void SyncIsAnyModInstalling()
        {
            // Licznik czytany i flaga ustawiana razem na wątku UI: spóźniony zapis z wątku puli (kolejka, aktualizacja
            // w tle) nie nadpisze nowszej wartości, bo każde Post czyta licznik dopiero w chwili wykonania.
            void Apply() => IsAnyModInstalling = System.Threading.Volatile.Read(ref _activeInstallationsCount) > 0;
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
                Apply();
            else
                Avalonia.Threading.Dispatcher.UIThread.Post(Apply);
        }

        /// <summary>
        /// Rejestruje instalację w liczniku widoku i w <see cref="InstallActivity"/> (blokada zapisu ustawień).
        /// Wołać w tej samej operacji, która rezerwuje kartę; każde wejście zwalnia <see cref="ExitInstallation"/> w finally.
        /// </summary>
        private void EnterInstallation()
        {
            System.Threading.Interlocked.Increment(ref _activeInstallationsCount);
            InstallActivity.Enter();
            SyncIsAnyModInstalling();
        }

        private void ExitInstallation()
        {
            InstallActivity.Exit();
            System.Threading.Interlocked.Decrement(ref _activeInstallationsCount);
            SyncIsAnyModInstalling();
        }

        // SUS-66: jedna operacja na mod naraz. IsInstalling tego nie zapewnia: aktualizacja moda wchodzi
        // tylko po rezerwacji (OperationOptions.IgnoreTargetBusy). Rezerwuje wyłącznie OperationRunner.
        private readonly SUSModder.Core.Utilities.ModOperationReservations _modReservations = new();

        // SUS-49: wspólna obwiednia operacji (rezerwacja + blokada karty + licznik + sprzątanie + siatka na wyjątki).
        private SUSModder.Core.Utilities.OperationRunner? _operationRunner;
        private SUSModder.Core.Utilities.OperationRunner Operations => _operationRunner ??= new(
            action => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(action).GetTask(),
            _modReservations,
            EnterInstallation,
            ExitInstallation,
            AppDiagnostics.Write);

        /// <summary>Opcje operacji na zestawie: odmowa = toast, wyjątek = dialog z przyczyną z kodu Core (C9).</summary>
        private SUSModder.Core.Utilities.OperationOptions PackOperation(
            string errorTitle, Func<SUSModder.Core.Utilities.OperationOutcome, Task>? after = null) => new()
        {
            OnBusy = () =>
            {
                ToastService.ShowWarning(_localizationService.Get("ModPacks.PackOperationBusy"));
                return Task.CompletedTask;
            },
            OnError = ex => ShowErrorDialogAsync(FormatPackInstanceError(ex), errorTitle),
            After = after
        };

        // Velopack update service - musi być jako pole aby móc reinicjalizować po zmianie kanału
        private VelopackUpdateService? _velopackUpdateService;

        #endregion

        #region Public Properties

        public bool IsModPanelVisible =>
            IsModSelected && !IsPackInstanceSelected && !IsDllPanelVisible && !IsAnyToolModalOpen;

        public bool IsBrowserDetailPanelVisible =>
            (IsModPanelVisible || IsPackInstancePanelVisible || IsDllPanelVisible || IsRolePanelVisible) && !IsAppSettingsVisible;
        public bool IsDeveloperMode => DeveloperModeSettings.IsEnabled;

        /// <summary>
        /// Stały panel globalnego komunikatora ("Czat ogólny") należący do głównego okna.
        /// Żyje niezależnie od zaznaczenia moda — historia, szkic i polling przetrwają
        /// wybór/odznaczenie oraz przełączanie katalog ↔ zainstalowane.
        /// </summary>
        public CommunityChatPanelViewModel CommunityChat { get; }

        /// <summary>
        /// Serwis powiadomień toast (singleton).
        /// </summary>
        public ToastService ToastService { get; }

        public bool IsAdditionalActionsVisible
        {
            get => _isAdditionalActionsVisible;
            set
            {
                this.RaiseAndSetIfChanged(ref _isAdditionalActionsVisible, value);
                NotifyToolModalStateChanged();
            }
        }

        public bool IsInfoPanelVisible
        {
            get => _isInfoPanelVisible;
            set
            {
                this.RaiseAndSetIfChanged(ref _isInfoPanelVisible, value);
                NotifyToolModalStateChanged();
            }
        }

        public string AppVersion
        {
            get => _appVersion;
            set
            {
                this.RaiseAndSetIfChanged(ref _appVersion, value);
                this.RaisePropertyChanged(nameof(InfoPanelVersionText));
            }
        }

        public string InfoPanelVersionText =>
            string.IsNullOrWhiteSpace(_appVersion)
                ? string.Empty
                : _localizationService.GetFormatted("About.VersionShort", _appVersion);

        public string WindowTitle
        {
            get => _windowTitle;
            set => this.RaiseAndSetIfChanged(ref _windowTitle, value);
        }

        public bool IsModContentVisible
        {
            get => _isModContentVisible;
            set => this.RaiseAndSetIfChanged(ref _isModContentVisible, value);
        }

        public bool IsDllModificationsVisible
        {
            get => _isDllModificationsVisible;
            set
            {
                this.RaiseAndSetIfChanged(ref _isDllModificationsVisible, value);
                NotifyToolModalStateChanged();
            }
        }

        public bool IsSUStatsConfigVisible
        {
            get => _isSUStatsConfigVisible;
            set
            {
                this.RaiseAndSetIfChanged(ref _isSUStatsConfigVisible, value);
                NotifyToolModalStateChanged();
            }
        }

        public bool IsAppSettingsVisible
        {
            get => _isAppSettingsVisible;
            set
            {
                this.RaiseAndSetIfChanged(ref _isAppSettingsVisible, value);
                NotifyToolModalStateChanged();
                // Ustawienia zajmują treść okna: breadcrumb i podświetlenie sidebara jak dla paneli treści.
                this.RaisePropertyChanged(nameof(ActiveViewTitle));
                this.RaisePropertyChanged(nameof(BreadcrumbSelection));
                NotifySidebarTabActive();
            }
        }

        public bool IsRepairOptionsVisible
        {
            get => _isRepairOptionsVisible;
            set
            {
                this.RaiseAndSetIfChanged(ref _isRepairOptionsVisible, value);
                NotifyToolModalStateChanged();
            }
        }

        public bool IsRepairSteamPlatform
        {
            get => _isRepairSteamPlatform;
            set
            {
                this.RaiseAndSetIfChanged(ref _isRepairSteamPlatform, value);
                this.RaisePropertyChanged(nameof(IsRepairEpicPlatform));
            }
        }

        public bool IsRepairEpicPlatform => !IsRepairSteamPlatform;

        public bool IsDllSelectionModalVisible
        {
            get => _isDllSelectionModalVisible;
            set
            {
                this.RaiseAndSetIfChanged(ref _isDllSelectionModalVisible, value);
                NotifyToolModalStateChanged();
            }
        }

        public DllModSelectionViewModel? DllSelectionModalViewModel
        {
            get => _dllSelectionModalViewModel;
            set => this.RaiseAndSetIfChanged(ref _dllSelectionModalViewModel, value);
        }

        public bool IsVersionSelectionModalVisible
        {
            get => _isVersionSelectionModalVisible;
            set
            {
                this.RaiseAndSetIfChanged(ref _isVersionSelectionModalVisible, value);
                NotifyToolModalStateChanged();
            }
        }

        public VersionSelectionViewModel? VersionSelectionModalViewModel
        {
            get => _versionSelectionModalViewModel;
            set => this.RaiseAndSetIfChanged(ref _versionSelectionModalViewModel, value);
        }

        public bool IsPostInstallSuccessVisible
        {
            get => _isPostInstallSuccessVisible;
            set
            {
                this.RaiseAndSetIfChanged(ref _isPostInstallSuccessVisible, value);
                NotifyToolModalStateChanged();
            }
        }

        public PostInstallSuccessViewModel? PostInstallSuccessViewModel
        {
            get => _postInstallSuccessViewModel;
            set => this.RaiseAndSetIfChanged(ref _postInstallSuccessViewModel, value);
        }

        public bool IsPostInstallFailureVisible
        {
            get => _isPostInstallFailureVisible;
            set
            {
                this.RaiseAndSetIfChanged(ref _isPostInstallFailureVisible, value);
                NotifyToolModalStateChanged();
            }
        }

        public PostInstallFailureViewModel? PostInstallFailureViewModel
        {
            get => _postInstallFailureViewModel;
            set => this.RaiseAndSetIfChanged(ref _postInstallFailureViewModel, value);
        }

        public bool IsAmongUsNotFoundVisible
        {
            get => _isAmongUsNotFoundVisible;
            set
            {
                this.RaiseAndSetIfChanged(ref _isAmongUsNotFoundVisible, value);
                NotifyToolModalStateChanged();
            }
        }

        public AmongUsNotFoundViewModel? AmongUsNotFoundViewModel
        {
            get => _amongUsNotFoundViewModel;
            set => this.RaiseAndSetIfChanged(ref _amongUsNotFoundViewModel, value);
        }

        public ObservableCollection<ModItem> DllMods
        {
            get => _dllMods;
            set => this.RaiseAndSetIfChanged(ref _dllMods, value);
        }

        public SharedModPacksViewModel SharedPacks { get; private set; } = null!;

        public ModItem? SelectedDllMod
        {
            get => _selectedDllMod;
            set
            {
                if (ReferenceEquals(_selectedDllMod, value))
                    return;

                if (value != null)
                {
                    _selectedMod = null;
                    _selectedPackInstance = null;
                    this.RaisePropertyChanged(nameof(SelectedMod));
                    this.RaisePropertyChanged(nameof(IsModSelected));
                    this.RaisePropertyChanged(nameof(IsPackInstanceSelected));
                    this.RaisePropertyChanged(nameof(IsPackInstancePanelVisible));
                }

                this.RaiseAndSetIfChanged(ref _selectedDllMod, value);
                this.RaisePropertyChanged(nameof(SelectedDllModIconSourceKey));
                this.RaisePropertyChanged(nameof(BreadcrumbSelection));
                if (value != null)
                    LoadDllInstallTargets();
                else
                    DllInstallTargets.Clear();

                NotifyDllInspectorProperties();
            }
        }

        public string SelectedDllModName => SelectedDllMod?.Name ?? string.Empty;

        public ObservableCollection<ModItem> AvailableFullMods
        {
            get => _availableFullMods;
            set => this.RaiseAndSetIfChanged(ref _availableFullMods, value);
        }

        public bool IsDllInstallDialogVisible
        {
            get => _isDllInstallDialogVisible;
            set
            {
                this.RaiseAndSetIfChanged(ref _isDllInstallDialogVisible, value);
                NotifyToolModalStateChanged();
            }
        }

        public ObservableCollection<ModItem> ModsWithDllInstalled
        {
            get => _modsWithDllInstalled;
            set => this.RaiseAndSetIfChanged(ref _modsWithDllInstalled, value);
        }

        public ObservableCollection<ModItem> ModsWithoutDllInstalled
        {
            get => _modsWithoutDllInstalled;
            set => this.RaiseAndSetIfChanged(ref _modsWithoutDllInstalled, value);
        }

        public ObservableCollection<ModItem> Mods { get; } = new();

        private bool _isModsLoading;
        public bool IsModsLoading
        {
            get => _isModsLoading;
            set
            {
                this.RaiseAndSetIfChanged(ref _isModsLoading, value);
                this.RaisePropertyChanged(nameof(ShowCatalogOfflineState));
            }
        }

        public bool IsPaneOpen
        {
            get => _isPaneOpen;
            set => this.RaiseAndSetIfChanged(ref _isPaneOpen, value);
        }

        public bool IsFabModPackActionsExpanded
        {
            get => _isFabModPackActionsExpanded;
            private set => this.RaiseAndSetIfChanged(ref _isFabModPackActionsExpanded, value);
        }
        // FAB – badge and contextual icon
        private bool _isAnyModInstalling;

        public bool IsAnyModInstalling
        {
            get => _isAnyModInstalling;
            set
            {
                this.RaiseAndSetIfChanged(ref _isAnyModInstalling, value);
                this.RaisePropertyChanged(nameof(FabIconSymbol));
            }
        }

        public int FabBadgeCount => AvailableUpdatesCount;
        public bool FabHasBadge => AvailableUpdatesCount > 0;

        public string? FabBadgeTooltip => AvailableUpdatesCount > 0
            ? _localizationService.GetFormatted("UI.Fab.UpdatesBadgeTooltip", AvailableUpdatesCount)
            : null;

        public Symbol FabIconSymbol
        {
            get
            {
                if (IsAnyModInstalling)
                    return Symbol.ArrowSync;
                if (AvailableUpdatesCount > 0)
                    return Symbol.ArrowDownload;
                return Symbol.Navigation;
            }
        }



        public ModItem? SelectedMod
        {
            get => _selectedMod;
            set
            {
                if (_suppressSelectedModPanelReset)
                {
                    if (value == null)
                        return;

                    this.RaiseAndSetIfChanged(ref _selectedMod, value);
                    this.RaisePropertyChanged(nameof(IsModSelected));
                    this.RaisePropertyChanged(nameof(IsModPanelVisible));
                    this.RaisePropertyChanged(nameof(IsBrowserDetailPanelVisible));
                    this.RaisePropertyChanged(nameof(BreadcrumbSelection));
                    OnCatalogModInspectorChanged();

                    // Odświeżenie listy nie resetuje animacji — treść musi zostać widoczna.
                    if (!IsModContentVisible)
                        IsModContentVisible = true;

                    return;
                }

                var previousMod = _selectedMod;
                
                // Przełączenie moda A → B: animacja treści, bez zamykania tool modali.
                // Wybór aktualizujemy natychmiast — opóźnienie dotyczy tylko fade-in panelu.
                // Inaczej Install/Launch tuż po SelectedMod = mod trafia na poprzedni mod.
                if (value != null && previousMod != null && previousMod.Id != value.Id)
                {
                    IsModContentVisible = false;

                    if (_selectedPackInstance != null)
                    {
                        _selectedPackInstance = null;
                        this.RaisePropertyChanged(nameof(SelectedPackInstance));
                        this.RaisePropertyChanged(nameof(IsPackInstanceSelected));
                        this.RaisePropertyChanged(nameof(IsPackInstancePanelVisible));
                    }

                    if (_selectedDllMod != null)
                    {
                        _selectedDllMod = null;
                        DllInstallTargets.Clear();
                        this.RaisePropertyChanged(nameof(SelectedDllMod));
                        NotifyDllInspectorProperties();
                    }

                    this.RaiseAndSetIfChanged(ref _selectedMod, value);
                    this.RaisePropertyChanged(nameof(IsModSelected));
                    this.RaisePropertyChanged(nameof(IsModPanelVisible));
                    this.RaisePropertyChanged(nameof(IsBrowserDetailPanelVisible));
                    this.RaisePropertyChanged(nameof(BreadcrumbSelection));
                    OnCatalogModInspectorChanged();

                    Task.Delay(225).ContinueWith(_ =>
                    {
                        Avalonia.Threading.Dispatcher.UIThread.Post(() => IsModContentVisible = true);
                    });

                    return;
                }
                
                // Dla pierwszego wyboru lub tego samego moda - bez animacji fade out
                if (value != null && _selectedPackInstance != null)
                {
                    _selectedPackInstance = null;
                    this.RaisePropertyChanged(nameof(SelectedPackInstance));
                    this.RaisePropertyChanged(nameof(IsPackInstanceSelected));
                    this.RaisePropertyChanged(nameof(IsPackInstancePanelVisible));
                }

                if (value != null && _selectedDllMod != null)
                {
                    _selectedDllMod = null;
                    DllInstallTargets.Clear();
                    this.RaisePropertyChanged(nameof(SelectedDllMod));
                    NotifyDllInspectorProperties();
                }

                this.RaiseAndSetIfChanged(ref _selectedMod, value);
                this.RaisePropertyChanged(nameof(IsModSelected));
                this.RaisePropertyChanged(nameof(IsModPanelVisible));
                this.RaisePropertyChanged(nameof(IsBrowserDetailPanelVisible));
                this.RaisePropertyChanged(nameof(BreadcrumbSelection));

                if (value != null && previousMod == null)
                {
                    // Pierwszy wybór - krótkie opóźnienie
                    IsInfoPanelVisible = false;
                    IsAdditionalActionsVisible = false;
                    IsDllModificationsVisible = false;
                    IsSUStatsConfigVisible = false;
                    IsAppSettingsVisible = false;
                    IsRepairOptionsVisible = false;
                    IsDllInstallDialogVisible = false;
                    IsVersionSelectionModalVisible = false;
                    VersionSelectionModalViewModel = null;
                    CloseDllSelectionModal();
                    
                    Task.Delay(50).ContinueWith(_ =>
                    {
                        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                        {
                            IsModContentVisible = true;
                        });
                    });
                }
                else if (value != null)
                {
                    // Ten sam mod - pokaż natychmiast
                    IsModContentVisible = true;
                }
                else
                {
                    // Deselect — czat ogólny pozostaje (historia i szkic bez zmian).
                    IsModContentVisible = false;
                    ResetInspectorSections();
                    ClearCatalogCompatibleDlls();
                }

                OnCatalogModInspectorChanged();
            }
        }

        public bool IsModSelected => SelectedMod != null;

        #endregion

        #region Commands

        public ReactiveCommand<Unit, Unit> TogglePaneCommand { get; }
        public ReactiveCommand<Unit, Unit> InstallCommand { get; }
        public ReactiveCommand<Unit, Unit> RetryCatalogConnectionCommand { get; }
        public ReactiveCommand<Unit, Unit> InstallWithVersionSelectionCommand { get; }
        public ReactiveCommand<Unit, Unit> UninstallCommand { get; }
        public ReactiveCommand<Unit, Unit> ShowInfoCommand { get; }
        public ReactiveCommand<Unit, Unit> ShowAppSettingsCommand { get; }
        public ReactiveCommand<Unit, Unit> ShowSUStatsConfigCommand { get; }
        public ReactiveCommand<Unit, Unit> ShowAdditionalActionsCommand { get; }
        public ReactiveCommand<Unit, Unit> FixBlackScreenCommand { get; }
        public ReactiveCommand<Unit, Unit> LaunchCommand { get; }
        public ReactiveCommand<Unit, Unit> UpdateCommand { get; }
        public ReactiveCommand<Unit, Unit> CheckDllUpdatesCommand { get; }
        public ICommand OpenFolderCommand { get; }
        public ICommand CreateShortcutCommand { get; }
    public ReactiveCommand<ModItem, Unit> SelectDllModCommand { get; }
    public ReactiveCommand<ModItem, Unit> InstallDllToModCommand { get; }
    public ReactiveCommand<ModItem, Unit> UninstallDllFromModCommand { get; }
    public ReactiveCommand<Unit, Unit> CloseDllDialogCommand { get; }
        // E9a: jedyna żywa komenda po usunięciu rotacji promo (AdditionalActionsPanel).
        public ReactiveCommand<Unit, Unit> OpenOfficialDiscordHubCommand { get; } =
            ReactiveCommand.Create(OfficialDiscordHub.Open);
        public ReactiveCommand<Unit, Unit> ShareExistingPackCommand { get; }
        public ReactiveCommand<Unit, Unit> CreateAndSharePackCommand { get; }
public ReactiveCommand<Unit, Unit> CreateLocalPackCommand { get; } = null!;
        public ReactiveCommand<Unit, Unit> EnterModPackCodeCommand { get; }
        public ReactiveCommand<Unit, Unit> ShowModPackManagerCommand { get; }
        public ReactiveCommand<Unit, Unit> ToggleFabModPackActionsCommand { get; }
        public ReactiveCommand<Unit, Unit> ShowDllSelectionCommand { get; }
    public ReactiveCommand<Unit, Unit> CheckForAppUpdatesCommand { get; }
        public ReactiveCommand<Unit, Unit> CheckForModUpdatesFromMenuCommand { get; private set; }
    public ReactiveCommand<string, Unit> ExecuteRepairOptionCommand { get; }
    public ReactiveCommand<ModItem, Unit> ModDoubleClickCommand { get; }
    public ReactiveCommand<Unit, Unit> OpenModChangelogCommand { get; }
    public ReactiveCommand<Unit, Unit> OpenVirusTotalReportCommand { get; }

        #endregion

        #region Constructor

        public MainWindowViewModel()
        {
            _localizationService = App.GetService<SUSModder.Core.Services.Localization.ILocalizationService>();

            // Podłącz lokalizację dla tooltipów VT w ModItem
            ModItem.InitializeLocalization(_localizationService);
            ModInstanceItem.InitializeLocalization(_localizationService);
            DiscordServerViewModel.InitializeLocalization(_localizationService);

            // Inicjalizuj serwis skanowania bezpieczeństwa (VirusTotal)
            _securityScanService = App.GetService<SUSModder.Core.Services.ModSecurityScanService>();

            // Inicjalizuj serwis powiadomień toast (singleton z DI)
            ToastService = App.GetService<ToastService>();

            // Ustawienia użytkownika — potrzebne m.in. do znacznika zasad czatu.
            _userSettingsService = new UserSettingsService();

            // Zakotwiczenie czatu: preferencja przy starcie; efektywny tryb ocenia MainWindow z szerokości okna.
            _chatAnchored = _userSettingsService.LoadUserSettings().ChatAnchored;

            // Globalny komunikator — jedna instancja na okno, niezależna od zaznaczenia.
            CommunityChat = new CommunityChatPanelViewModel(
                App.GetService<ICommunityChatService>(),
                _localizationService,
                rulesState: new UserSettingsChatRulesStateStore(_userSettingsService),
                readState: App.GetService<IChatReadStateStore>());
            CommunityChat.DeleteConfirmation = async message =>
                await ShowConfirmDialogAsync(
                    message,
                    _localizationService.Get("UI.CommunityChat.Delete.ConfirmTitle"));
            CommunityChat.Start();

            // E5: czat jako nakładka — stan współdzielony z VM czatu, toasty wg polityki ChatToastPolicy.
            CommunityChat.RequestChatOpen = open => IsChatOpen = open;
            CommunityChat.ChatToastsRequested += OnChatToastsRequested;
            CommunityChat.ChatToastsDismissRequested += OnChatToastsDismissRequested;
            this.WhenAnyValue(x => x.IsChatOpen).Subscribe(open => CommunityChat.IsChatOpen = open)
                .DisposeWith(_chatSubscriptions);
            Mods.CollectionChanged += (_, _) => this.RaisePropertyChanged(nameof(ShowCatalogOfflineState));
            RetryCatalogConnectionCommand = ReactiveCommand.CreateFromTask(RetryCatalogConnectionAsync);

            // Inicjalizuj VM do zarządzania paczkami udostępnionymi przez użytkownika
            SharedPacks = new SharedModPacksViewModel(
                App.GetService<IModPackService>(),
                _localizationService,
                (msg, title, yes, no, _) => ShowConfirmDialogAsync(msg, title, yes, no),
                (title, msg) => ShowMessageAsync(title, msg),
                (msg, title) => ShowErrorDialogAsync(msg, title),
                action => Avalonia.Threading.Dispatcher.UIThread.Post(action),
                onClose: CloseModPackManager);

            _userInteractionService = new UserInteractionService(
                ShowConfirmDialogAsync,
                ShowMessageAsync,
                ShowErrorDialogAsync,
                ShowPromptDialogAsync,
                ShowSelectFileDialogAsync,
                Helpers.SteamQrAuthHelper.ShowDialogAsync
            );

            _diagnosticsOutput = new UIDiagnosticsOutput((message) =>
            {
                AppDiagnostics.Write($"[DLL Service] {message}");
            });

            var configService = new ConfigService();
            _dllModificationService = new DllModificationService(configService, _diagnosticsOutput);
            
            // Załaduj konfigurację z DI (cache'owana - budowana raz w App.ConfigureServices)
            _configuration = App.GetService<Microsoft.Extensions.Configuration.IConfiguration>();

            var configRepository = new ConfigRepository();
            ModConfigHandler.Initialize(configRepository, _userInteractionService);

            // Initialize commands
            TogglePaneCommand = ReactiveCommand.Create(TogglePane);
            InstallCommand = ReactiveCommand.Create(Install);
            InstallWithVersionSelectionCommand = ReactiveCommand.CreateFromTask(InstallWithVersionSelection);
            UninstallCommand = ReactiveCommand.CreateFromTask(UninstallAsync);
            LaunchCommand = ReactiveCommand.Create(Launch);
            UpdateCommand = ReactiveCommand.CreateFromTask(UpdateSelectedModAsync);
            CheckDllUpdatesCommand = ReactiveCommand.CreateFromTask(CheckDllUpdates);
            CheckForAppUpdatesCommand = ReactiveCommand.CreateFromTask(CheckForAppUpdatesManuallyAsync);
                        CheckForModUpdatesFromMenuCommand = ReactiveCommand.CreateFromTask(async () =>
            {
                IsPaneOpen = false;
                await CheckForModUpdatesAsync();
            });
            ShowInfoCommand = ReactiveCommand.Create(ShowInfo);
            ShowAdditionalActionsCommand = ReactiveCommand.Create(ShowAdditionalActions);
            OpenFolderCommand = ReactiveCommand.Create(OpenFolder);
            CreateShortcutCommand = ReactiveCommand.Create(CreateShortcut);
            SelectDllModCommand = ReactiveCommand.Create<ModItem>(SelectDllMod);
            InstallDllToModCommand = ReactiveCommand.CreateFromTask<ModItem>(InstallDllToMod);
            UninstallDllFromModCommand = ReactiveCommand.CreateFromTask<ModItem>(UninstallDllFromMod);
            CloseDllDialogCommand = ReactiveCommand.Create(CloseDllDialog);
            ShowAppSettingsCommand = ReactiveCommand.Create(ShowAppSettings);
            OpenModChangelogCommand = ReactiveCommand.CreateFromTask(OpenModChangelogAsync);
            OpenVirusTotalReportCommand = ReactiveCommand.Create(OpenVirusTotalReport);
            this.RaisePropertyChanged(nameof(IsDeveloperMode));
            ToggleFabModPackActionsCommand = ReactiveCommand.Create(ToggleFabModPackActions);
            ShareExistingPackCommand = ReactiveCommand.CreateFromTask(ShowShareExistingPackAsync);
            CreateLocalPackCommand = ReactiveCommand.CreateFromTask(ShowCreateLocalPackAsync);
            CreateAndSharePackCommand = ReactiveCommand.CreateFromTask(ShowCreateAndSharePackAsync);
            EnterModPackCodeCommand = ReactiveCommand.CreateFromTask(ShowModPackCodeEntryAsync);
            ShowModPackManagerCommand = ReactiveCommand.CreateFromTask(ShowModPackManagerModalAsync);
            ShowSUStatsConfigCommand = ReactiveCommand.Create(ShowSUStatsConfig);
            ExecuteRepairOptionCommand = ReactiveCommand.CreateFromTask<string>(ExecuteRepairOptionFromModalAsync);
            InitializeFrontendLayout();
            InitializeModInstances();
            InitializeDllBrowser();
            InitializeBrowserFilter();
            InitializeRoles();
            InitializeCatalogInspector();
            InitializeInspectorCompatExpand();
            InitializeBulkOperations();
            RefreshLaunchDiagnosticsPanelStrings();
            
            // Subscribe to language changes to update theme button text
            if (_localizationService is INotifyPropertyChanged localizationNotify)
            {
                localizationNotify.PropertyChanged += (s, e) =>
                {
                    this.RaisePropertyChanged(nameof(ToolModalTitle));
                    this.RaisePropertyChanged(nameof(ActiveViewTitle));
                    this.RaisePropertyChanged(nameof(ActiveViewSubtitle));
                    this.RaisePropertyChanged(nameof(ChatOnlineText));
                    RefreshLaunchDiagnosticsPanelStrings();
                    RefreshRolesLocalization();
                    RefreshBrowserSortLocalization();
                };
            }

            FixBlackScreenCommand = ReactiveCommand.CreateFromTask(ExecuteFixBlackScreenAsync);

            FixBlackScreenCommand.ThrownExceptions.Subscribe(HandleCommandError);
            CheckForAppUpdatesCommand.ThrownExceptions.Subscribe(HandleCommandError);
            // SUS-49 C5: wyjątek spoza runnera to dialog, nie zamknięcie aplikacji przez domyślny handler ReactiveUI.
            UninstallCommand.ThrownExceptions.Subscribe(HandleCommandError);
            UpdateCommand.ThrownExceptions.Subscribe(HandleCommandError);

            AppDiagnostics.Write("[MainWindowViewModel] Starting Discord icon preloader...");
            _ = Task.Run(async () =>
            {
                AppDiagnostics.Write("[MainWindowViewModel] Preloader task started");
                await DiscordIconPreloader.PreloadDiscordIconsAsync();
                AppDiagnostics.Write("[MainWindowViewModel] Preloader task completed");
            });

            // ClearEpicLogsOnStartup przeniesione do InitializeServicesAsync (tworzy ciężki EpicVersionManager)
            // LoadAppVersion() jest teraz wywoływane wewnątrz InitializeApplicationAsync() (KROK 0)
            // InitializeApplicationAsync() jest teraz wywoływane z App.axaml.cs po pokazaniu splash screen

            // Migracja istniejących instalacji jest teraz wewnątrz InitializeApplicationAsync()

            // Subskrybuj do zmiany trybu gry
            AppSettingsViewModel.GameModeChanged += LoadWindowTitle;

            ShowDllSelectionCommand = ReactiveCommand.Create(ShowDllSelectionFromSelectedMod);

            // Komenda dla dwukliku na modzie
            ModDoubleClickCommand = ReactiveCommand.Create<ModItem>(async (mod) =>
            {
                if (mod == null || mod.IsInstalling)
                    return;

                SelectedMod = mod;

                // SUS-49 C5: async lambda = async void; wyjątek nie może zamknąć aplikacji.
                try
                {
                    if (!string.IsNullOrEmpty(mod.InstallPath))
                        await LaunchModItemAsync(mod);
                    else
                        await InstallModItemAsync(mod, showPostInstallFlow: true);
                }
                catch (Exception ex)
                {
                    HandleCommandError(ex);
                }
            });
        }

        #endregion

        #region Simple UI Methods

        private void TogglePane()
        {
            IsPaneOpen = !IsPaneOpen;
            if (!IsPaneOpen)
                IsFabModPackActionsExpanded = false;
        }

        private void ToggleFabModPackActions()
        {
            IsFabModPackActionsExpanded = !IsFabModPackActionsExpanded;
        }

        private ReactiveCommand<TParam, Unit> ReportingErrors<TParam>(ReactiveCommand<TParam, Unit> command)
        {
            command.ThrownExceptions.Subscribe(HandleCommandError);
            return command;
        }

        private void HandleCommandError(Exception ex)
        {
            AppDiagnostics.Write($"Command error: {ex.Message}");

            Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
            {
                try
                {
                    AppDiagnostics.Write($"[HandleCommandError] {ex}");
                    await ShowErrorDialogAsync(
                        _localizationService.Get("Dialogs.Error.CommandMessage"),
                        _localizationService.Get("Dialogs.Error.Title"));
                }
                catch (Exception innerEx)
                {
                    AppDiagnostics.Write($"Error showing error dialog: {innerEx.Message}");
                }
            });
        }

        #endregion

        #region Dispose

        private bool _disposed;

        /// <summary>E9c: subskrypcje stanu nakładki czatu sprzątane przy Dispose okna.</summary>
        private readonly CompositeDisposable _chatSubscriptions = new();

        /// <summary>
        /// Zwalnia zasoby: timery, background taski, bitmapy, serwisy IDisposable.
        /// Wywoływane przy zamykaniu aplikacji przez MainWindow.OnClosing.
        /// Bezpieczne do wielokrotnego wywołania (_disposed guard).
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            CancelStatusBarBackgroundTask();
            _packUpdateCheckSemaphore.Dispose();
            _packRepairCheckSemaphore.Dispose();
            DisposeVelopackService();
            _chatSubscriptions.Dispose();
            _dllTargetItemSubscriptions.Dispose();
            CommunityChat.Dispose();
            DisposeIconAssets();
            DisposeStorageOverview();
            _toggleFavoriteCommand?.Dispose();
            _toggleFavoritesFilterCommand?.Dispose();
            _localizationService.PropertyChanged -= OnLibraryLanguageChanged;
            AppSettingsViewModel.GameModeChanged -= LoadWindowTitle;

            GC.SuppressFinalize(this);
        }

        private void DisposeVelopackService()
        {
            if (_velopackUpdateService != null)
            {
                _velopackUpdateService.Dispose();
                _velopackUpdateService = null;
            }
        }

        #endregion
    }
}

