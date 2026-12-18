# Katalog funkcji desktopowej aplikacji SUSModder (podstawa testów E2E)

Katalog opisuje, co użytkownik może zrobić w aplikacji desktopowej SUSModder (Avalonia 12, .NET 10), i zamienia to w numerowane scenariusze E2E. Służy do trzech rzeczy: planowania pokrycia, wyboru testów według `git diff` (tabela obszarów mapuje ścieżki repo na obszary) i przydziału scenariuszy do warstw. Funkcje wyprowadzono z kodu (widoki `SUSModder/Views`, polecenia `SUSModder/ViewModels`, serwisy `SUSModder.Core/Services`), nie z dokumentacji. Warstwy testów:

- **H** - headless: `Avalonia.Headless` + prawdziwy `MainWindowViewModel` z atrapami usług (`SUSModder.Tests`, katalog `Headless/` i testy `ViewModels/` na `ModFlowTestBase`), uruchamiane w CI i na vm201, bez sieci i bez gry.
- **U** - FlaUI na prawdziwym `SUSModder.exe` w sesji interaktywnej vm201 (prawdziwe okna, WebView, tray, schowek, systemowe okna wyboru plików), na izolowanym katalogu `C:\E2E-work`.
- **D** - destrukcyjne na vm202 z migawką `clean-baseline` (UAC, firewall, magazyn certyfikatów, factory reset z restartem, instalator i aktualizacja Velopack, upgrade z 3.x), po serii `qm rollback`.

Kolumna "pokrycie dziś" podaje istniejącą klasę testu. "tylko render" oznacza, że istnieją wyłącznie testy wyglądu/lokalizacji/bindingów widoku, bez przepływu. "Core.Tests/X" oznacza test samej logiki w `SUSModder.Core.Tests`, bez UI. E2E na Core (`SUSModder.E2E.Tests`) pokrywają API, pobieranie, instalację plików, DLL, UAC, upgrade 3.x i start gry (Launch, tylko vm201), ale żaden nie dotyka UI.

Przełączniki użyte w tabelach: **Steam/Epic** (`UserSettings.Mode`, wymaga restartu), **PL/EN** (język), **beta** (kanał aktualizacji `stable`/`beta` oraz wersje beta modów), **tryb gry** (Steam/Epic), **dev** (tryb deweloperski), **tray** (minimalizacja do zasobnika), **offline** (brak API).

## Mapa obszarów na ścieżki repo

Ścieżki względem korzenia repo. Dla zmian w testach (`SUSModder.Tests/**`, `SUSModder.Core.Tests/**`, `SUSModder.E2E.Tests/**`) wybieraj obszar po nazwie klasy.

### Ścieżki wspólne (zmiana = uruchom wszystko)

- `SUSModder/App.axaml`, `SUSModder/App.axaml.cs`, `SUSModder/Program.cs`, `SUSModder/GlobalUsings.cs`, `SUSModder/ViewLocator.cs`, `SUSModder/SUSModder.csproj`, `SUSModder/app.manifest`, `SUSModder/appsettings.json`
- `SUSModder/ViewModels/MainWindowViewModel.cs`, `SUSModder/ViewModels/ViewModelBase.cs`, `SUSModder/ViewModels/MainWindowViewModel.Helpers.cs`, `SUSModder/ViewModels/MainWindowViewModel.Dialogs.cs`
- `SUSModder/Styles/**`, `SUSModder/Themes/**`, `SUSModder/Views/Modal*.cs`, `SUSModder/Views/ConfirmDialog.cs`, `SUSModder/Views/MessageDialog.cs`, `SUSModder/Views/PromptDialog.cs`, `SUSModder/Services/DialogHost.cs`
- `SUSModder/Services/Localization/**`, `SUSModder/Localization/*.json` (zmiana kluczy: uruchom wszystkie H w PL i EN)
- `SUSModder.Core/SUSModder.Core.csproj`, `SUSModder.Core/Data/DatabaseService*.cs`, `SUSModder.Core/Data/StartupMigrationCoordinator.cs`, `SUSModder.Core/Configuration/**`, `SUSModder.Core/Api/**`, `SUSModder.Core/Utilities/{AppPaths,ApplicationPaths,PathSettings,FileSystemUtilities,OperationRunner,ModOperationReservations,ModsInstallPathGuard,InstallPathWriteHelper}.cs`, `SUSModder.Core/Services/{UserSettingsService,ConfigService,InstallationMapManager,ModInstallTransaction}.cs`
- `*.sln`, `.github/workflows/**`, `Directory.*` i `global.json` (jeśli się pojawią)

### Obszary

| Area | Opis | Ścieżki (globy) |
|---|---|---|
| FirstRun | start aplikacji, splash, wybór języka i platformy, migracja bazy, ścieżka Among Us, instancja pojedyncza | `SUSModder/Views/{SplashWindow,LanguageSelectionDialog,PlatformSelectionDialog,AmongUsNotFoundView}*`, `SUSModder/ViewModels/{LanguageSelection,PlatformSelection,AmongUsNotFound}ViewModel.cs`, `SUSModder/ViewModels/MainWindowViewModel.Initialization.cs`, `SUSModder.Core/Data/{DatabaseService.Migration*,MigrationFailureInfo}.cs`, `SUSModder.Core/GameIntegration/{AmongUsPathDiscovery,GameLocator}.cs`, `SUSModder.Core/Services/DeepLinkIpc.cs` |
| Shell | główne okno, panel boczny, zakładki, pasek statusu, toasty, konsola, tray, motywy sezonowe | `SUSModder/Views/{MainWindow,ToastHost,ToastNotificationView,ConsoleWindow,BulkModeChip}*`, `SUSModder/ViewModels/{ToastNotification,ToastService,BrowserSessionState,ChatDockingLayout}.cs`, `SUSModder/ViewModels/MainWindowViewModel.{StatusBar,FrontendLayout,InspectorLayout,BrowserSession,IconAssets}.cs`, `SUSModder/Services/{SystemTrayService,Seasonal,ConsoleLogger,NotificationBadgeRenderer,ModIconPreloader}.cs`, `SUSModder/Controls/SnowOverlay.cs`, `SUSModder/Assets/**` |
| Catalog | przeglądanie katalogu modów: karty, wyszukiwanie, filtry, sortowanie, ulubione, inspektor (opis, zgodność, VirusTotal, changelog) | `SUSModder/Views/{ModDetailDrawer,ModChangelog*,InfoPanel}*` (część inspektora), `SUSModder/Controls/CatalogRow*`, `SUSModder/ViewModels/{CatalogBrowser,CatalogRowItem,ModItem,ModItemAdapter,ModChangelogViewModel,GameVersionText}.cs`, `SUSModder/ViewModels/MainWindowViewModel.{BrowserFilter,BrowserSort,Favorites,CatalogInspector,InspectorCompat,ModChangelog}.cs`, `SUSModder/Services/CompatibilityDisplayHelper.cs`, `SUSModder.Core/Services/{CatalogSyncService*,CompatibilityService,CompatibilityMerger,ModChangelogService,ModSecurityScanService}.cs`, `SUSModder.Core/Data/{FavoriteModsRepository,ModRepository,CompatibilityCache*,IconAssignmentRepository}.cs`, `SUSModder.Core/Api/Models/**` |
| Install | instalacja i odinstalowanie full modów, wybór wersji, beta, instalacja zbiorcza, ekrany po instalacji | `SUSModder/Views/{PostInstall*,VersionSelectionPanel,BulkActionBar,BulkUpdateSummaryDialog,UninstallConfirmDialog}*`, `SUSModder/ViewModels/{PostInstall*,VersionSelectionViewModel,InstallActivity}*`, `SUSModder/ViewModels/MainWindowViewModel.{ModOperations,BulkOperations,BetaVersions,InstallVersionFlyout}.cs`, `SUSModder.Core/GameIntegration/{ModManager,FullMod*,ModInstallResult,ModOverlayLayout,ModsStorageCleanupService}.cs`, `SUSModder.Core/Services/{ModInstanceInstaller*,ModInstallQueue,ModVersionService,ModVersionPinResolver,*FullModInstanceInstaller,FullModAddonPreservation*}.cs`, `SUSModder.Core/Utilities/{ModDownloadUrlBuilder,ModDownloadResolution,Sha256Verifier,SharpCompressExtractor}.cs` |
| ModUpdate | wykrywanie i instalacja aktualizacji modów (ręczna, zbiorcza, automatyczna), podgląd zmian, przypinanie wersji | `SUSModder/Views/{UpdateModConfirmDialog,UpdateProgressDialog,NoUpdateDialog,BulkUpdateSummaryDialog}*`, `SUSModder/ViewModels/MainWindowViewModel.{Updates,UpdatePreview}.cs`, `SUSModder.Core/GameIntegration/ModUpdateChecker.cs`, `SUSModder.Core/Services/{ModUpdateManager,ModInstanceUpdateChecker,UpdatePreview*,UpdateTargetRevalidator,StableUpdateTarget,FailedUpdateConfigRollback,ModInstanceInstaller.UpdateRecovery}.cs`, `SUSModder.Core/Models/{ModRelease,UpdatePreview,UpdateTargetValidation}.cs` |
| AppUpdate | aktualizacja samej aplikacji (Velopack, kanał stable/beta), changelog po aktualizacji, instalator, upgrade z 3.x | `SUSModder/Views/{VelopackUpdateDialog,ChangelogDialog,InfoPanel}*`, `SUSModder/ViewModels/MainWindowViewModel.Initialization.cs` (część Velopack i changelog), `SUSModder.Core/Services/{VelopackUpdateService,VelopackApiSource,ChangelogService,AppVersionInfo}.cs`, `SUSModder.Core/Utilities/{AppVersionResolver,RegistryInstaller}.cs`, `SUSModder.Bootstrapper/**`, `SKRYPTY/Build/**`, `SUSModder/version.json`, `.release-changelog.txt` |
| Modpacks | zestawy modów: kreator tworzenia i udostępniania, wpisanie kodu, podgląd, wynik, lista udostępnionych, deep link | `SUSModder/Views/{ModPackCreator*,ModPackCodeEntry*,ModPackPreview*,ModPackResult*,SharedPacksListView*,PackInstanceCloneDialog}*`, `SUSModder/ViewModels/{ModPackWizard/**,ModPackCodeEntryViewModel,ModPackPreviewViewModel,ModPackResultViewModel,SharedModPacksViewModel}.cs`, `SUSModder/ViewModels/MainWindowViewModel.{ModPacks,ModPackModals}.cs`, `SUSModder.Core/Services/{ModPackService*,ModPackInstaller.cs,ModPackCreateRequestSerializer,DeepLinkService,IModPackService,PackOwnerToken*}.cs`, `SUSModder.Core/Utilities/{ModPackCodeValidator,PackOwnerTokenStore}.cs`, `SUSModder.Core/Models/ModPack.cs` |
| PackInstance | zarządzanie zainstalowanym zestawem: szuflada, uruchom, aktualizuj, napraw, zmień nazwę, klonuj, usuń, konfiguracja ToU | `SUSModder/Views/PackInstanceDetailDrawer*`, `SUSModder/Controls/PackInstancesHintPanel*`, `SUSModder/ViewModels/{ModInstanceItem,ModPackRepair*}.cs`, `SUSModder/ViewModels/Helpers/ModPackRepair*.cs`, `SUSModder/ViewModels/MainWindowViewModel.{ModInstances,ModPackRepair}.cs`, `SUSModder.Core/Services/{ModPackInstaller.Repair*,ModInstanceInstaller.Clone,ModInstanceInstaller.RenameTypes,ModPackUpdateChecker,InstanceToModPackMapper,ModInstanceTouConfigService,RepairInstallationMapSaveException}.cs`, `SUSModder.Core/Data/{ModInstanceRepository,TouConfigRepository}.cs`, `SUSModder.Core/Models/{ModInstance*,ModPackRepairCheckResult,ModPackUpdateInfo}.cs` |
| Dll | dodatki DLL: zakładka, instalacja do modów, inspektor, zgodność, automatyczna aktualizacja | `SUSModder/Views/{DllManagementPanel,DllAddonInspector,DllModSelectionView,DllUpdate*}*`, `SUSModder/ViewModels/{DllModSelectionViewModel,DllCompatibilityLineItem,DllInstallTargetItem}.cs`, `SUSModder/ViewModels/MainWindowViewModel.DllManagement.cs`, `SUSModder.Core/Services/{DllModificationService*,DllReleaseResolver,DllUpdateManager,IDllModInstanceInstaller}.cs`, `SUSModder.Core/Models/{DllModInstallation,DllUpdateInfo,DllUpdateResult,InstallationMap}.cs` |
| Launch | uruchamianie gry (Steam/Epic), wybór SUStats, plik api-set, ostrzeżenie o starym układzie, diagnostyka startu, wsparcie AI, szybkie uruchomienie z tray | `SUSModder/Views/{EpicErrorDialog,EpicErrorLogView,LobbySetDialog}*` (część), `SUSModder/ViewModels/{EpicErrorDialogViewModel,Helpers/OldOverlayLayoutCheck}.cs`, `SUSModder/ViewModels/MainWindowViewModel.{GameLaunch,LaunchDiagnostics}.cs`, `SUSModder.Core/Diagnostics/{Launch/**,SupportBundleService,AppDiagnostics}.cs`, `SUSModder.Core/GameIntegration/{EpicVersionManager.Launch,GameLocator}.cs`, `SUSModder.Core/Utilities/SUStatsLaunchChoice.cs`, `SUSModder.Core/Configuration/ApiSetManager.cs`, `SUSModder.Core/Api/Support/**` |
| Settings | ustawienia aplikacji, ścieżka instalacji modów, język, tryb gry, kanał, telemetria, tray, reset fabryczny | `SUSModder/Views/{AppSettingsView,FactoryResetConfirmDialog}*`, `SUSModder/ViewModels/AppSettingsViewModel.cs`, `SUSModder/ViewModels/MainWindowViewModel.AppSettings.cs`, `SUSModder.Core/Services/{ApplicationFactoryResetService,UserSettingsService}.cs`, `SUSModder.Core/Data/{UserSettingsRepository,UserSettingsConflictException}.cs`, `SUSModder.Core/Configuration/{UserSettings,DeveloperModeSettings}.cs` |
| Discord | polecane serwery Discord (instalacja zestawu serwera), Discord Hub, logowanie Discord do SUStats, wybór serwera | `SUSModder/Views/{RecommendedDiscordsPanel,SUStatsConfigView,SUStatsConfirmDialog}*`, `SUSModder/ViewModels/{RecommendedDiscords,DiscordServer,SUStatsConfig}ViewModel.cs`, `SUSModder/Services/{OAuthLoopbackListener,OfficialDiscordHub}.cs`, `SUSModder/ViewModels/MainWindowViewModel.ExternalActions.cs` (ShowSUStatsConfig), `SUSModder.Core/Services/Discord/**`, `SUSModder.Core/Configuration/{DiscordFavoritesService,DiscordServerAdapter}.cs`, `SUSModder.Core/Data/{DiscordAuthRepository,SustatsCredentialsRepository}.cs` |
| Tools | panel narzędzi Town of Us: rozmiar lobby, zapis i wczytanie konfiguracji ToU (lokalnie, serwer, plik txt), nazwy presetów | `SUSModder/Views/{AdditionalActionsPanel,LobbySetDialog,LoadServerConfig*,ChangePresetNames*}*`, `SUSModder/ViewModels/{SavedConfigItem,PresetFileItem}.cs`, `SUSModder/ViewModels/MainWindowViewModel.cs` (ShowAdditionalActions), `SUSModder.Core/Utilities/{LobbyUtils,JsonPresets}.cs`, `SUSModder.Core/Models/TouConfig.cs`, `SUSModder.Core/Data/TouConfigRepository.cs` |
| Chat | czat społeczności: panel, wysyłanie, raport, usuwanie, regulamin, heurystyka, zadokowanie, nieprzeczytane | `SUSModder/Views/CommunityChatPanel*`, `SUSModder/ViewModels/{CommunityChat*,ChatToastPolicy,ChatDockingLayout}.cs`, `SUSModder/Services/CommunityChatEmojiRenderer.cs`, `SUSModder.Core/Services/{CommunityChatService*,ICommunityChatService,ChatReadStateStore,ChatRulesStateStore}.cs`, `SUSModder.Core/Validators/CommunityChat*.cs`, `SUSModder.Core/Models/CommunityChat*.cs` |
| Roles | zakładka Role: lista modów z rolami, role moda, filtry, szczegóły roli | `SUSModder/Views/{RolesPanel,RoleDetailDrawer}*`, `SUSModder/ViewModels/RolesBrowser.cs`, `SUSModder/ViewModels/MainWindowViewModel.Roles.cs`, `SUSModder/Services/RolesService.cs`, `SUSModder/Models/Role.cs` |
| Epic | tryb Epic Games: logowanie przez legendary, wersje legendary, instalacja i start przez Epic, wylogowanie | `SUSModder/Views/{EpicAuthDialog,EpicLoginRequiredDialog}*`, `SUSModder/ViewModels/EpicAuthDialogViewModel.cs`, `SUSModder/ViewModels/Helpers/EpicUserInteractionAdapter.cs`, `SUSModder/Services/ILegendaryVersionService.cs`, `SUSModder.Core/GameIntegration/{Epic*,Legendary*,IsolatedEpicVersionManager,TrackedLegendaryProcess,ILegendaryVersionProvider}.cs`, `SUSModder.Core/Services/EpicFullModInstanceInstaller.cs` |
| Steam | tryb Steam: pobranie czystej gry (DepotDownloader / archiwum 7z), logowanie Steam (QR), test logowania, wersje beta Steam | `SUSModder/Views/SteamQrAuth*`, `SUSModder/ViewModels/SteamQrAuthDialogViewModel.cs`, `SUSModder/ViewModels/Helpers/{SteamLinks,SteamLoginCheckMessages,SteamQrAuthHelper}.cs`, `SUSModder/ViewModels/MainWindowViewModel.SteamHeadlessCheck.cs`, `SUSModder.Core/GameIntegration/{Steam/**,SteamVanillaProvider*,VanillaCacheService,AmongUsVersionHelper}.cs`, `SUSModder.Core/Services/AmongUsManifestService.cs`, `SUSModder.Core/Models/SteamManifestInfo.cs` |
| Storage | podgląd zajętego miejsca (kafelki na kartach, okno przeglądu dysku, bez czyszczenia) | `SUSModder/Views/{StorageOverviewView,StorageOverviewDialog,DirectorySize}*`, `SUSModder/ViewModels/StorageOverviewViewModel.cs`, `SUSModder/ViewModels/MainWindowViewModel.StorageOverview.cs`, `SUSModder.Core/Storage/**` |
| Repair | narzędzia naprawcze: czarny ekran, certyfikaty, regiony, firewall, test środowiska, ostrzeżenie AV, logowanie Epic/Steam | `SUSModder/Views/{RepairOptionsPanel,EnvironmentCheck*,Firewall*,HashDisplayDialog}*`, `SUSModder/ViewModels/{RepairOption}.cs`, `SUSModder/ViewModels/Helpers/{EnvironmentCheck*,FirewallToolPlan}.cs`, `SUSModder/ViewModels/MainWindowViewModel.{EnvironmentCheck,ExternalActions}.cs`, `SUSModder.Core/Diagnostics/{Environment/**,WindowsSecurityDiagnostics}.cs`, `SUSModder.Core/Services/{FirewallRuleService,AntivirusDetectionService}.cs`, `SUSModder.Core/Utilities/{FixBlackScreen,CertificateRepairErrorMapper}.cs` |

Uwaga do mapy: pliki współdzielone (np. `ModDetailDrawer`, `MainWindowViewModel.ModOperations.cs`) dotykają kilku obszarów, więc przy zmianie takiego pliku uruchom wszystkie wskazane w opisie obszary.

## Katalog funkcji i scenariuszy

Format: `ID | scenariusz (kroki -> oczekiwany wynik) | warstwa | przełączniki | pokrycie dziś`.

### FirstRun

Funkcje: wybór języka przy pierwszym starcie; wybór platformy (Steam/Epic) z wymuszeniem; splash z postępem i migracją bazy; błąd migracji/inicjalizacji z `error.log`; wskazanie katalogu Among Us, gdy go nie znaleziono; druga instancja przekazuje aktywację/deep link do pierwszej; jednorazowa propozycja testu środowiska i ostrzeżenie AV; automatyczny test logowania Steam po pierwszej konfiguracji; ustawienie startowe po resecie fabrycznym (wymuszony onboarding).

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| FirstRun-01 | Czysty profil -> start -> dialog języka -> wybór EN -> dialog platformy -> wybór Steam -> główne okno w EN | U | PL/EN, Steam | częściowo: `UI.E2E FirstRunTests` (wariant PL + Steam, SUS-92) |
| FirstRun-02 | Czysty profil -> dialog języka zamknięty bez wyboru -> język domyślny PL | U | PL | brak |
| FirstRun-03 | Dialog platformy zamknięty bez wyboru -> aplikacja się zamyka | U | - | brak |
| FirstRun-04 | Pierwszy start z wyborem Epic -> przechodzi do logowania Epic (patrz Epic-01) | U | Epic | brak |
| FirstRun-05 | Start po resecie fabrycznym -> flaga wymusza onboarding (język i platforma pytane ponownie), dane właścicielskie tokenów paczek zostają | D | PL/EN | `FactoryResetFlowTests` (tylko logika, bez prawdziwego restartu) |
| FirstRun-06 | Splash pokazuje postęp, po załadowaniu znika i pojawia się główne okno z listą modów | U | PL/EN | brak |
| FirstRun-07 | Baza ze starszym schematem -> splash migruje -> start bez utraty ustawień i instancji | D | - | `Upgrade3xTests` (Core), `smoke-upgrade-3x-vm202.ps1` |
| FirstRun-08 | Migracja bazy kończy się błędem -> okno błędu z numerem migracji, `error.log` zapisany, aplikacja się nie wiesza | H/D | - | `StartupMigrationDiagnosticsTests`, `MigrationConsoleAdapterTests` (bez okna) |
| FirstRun-09 | Nie znaleziono Among Us (Steam) -> `AmongUsNotFoundView` -> "Wskaż folder" z poprawnym katalogiem -> vanilla zarejestrowana, lista odświeżona | H | Steam | `AmongUsNotFoundViewHeadlessTests` (widok), brak przepływu startowego |
| FirstRun-10 | `AmongUsNotFoundView` -> wskazanie katalogu bez `Among Us.exe` -> komunikat błędu, widok zostaje | H | Steam | `AmongUsNotFoundViewHeadlessTests` (częściowo) |
| FirstRun-11 | `AmongUsNotFoundView` -> zamknięcie bez wyboru -> aplikacja działa bez vanilli, bez zawieszenia | H | Steam | `AmongUsNotFoundViewHeadlessTests` |
| FirstRun-12 | Uruchomienie drugiej kopii exe -> pierwsze okno wraca na wierzch (także z tray), druga kopia kończy się | U | tray | `DeepLinkIpcMutexTests` (Core) |
| FirstRun-13 | Start z argumentem `susmodder://pack/KOD` -> okno podglądu zestawu (patrz Modpacks-12) | U | - | `DeepLinkServiceTests` (Core), UI brak |
| FirstRun-14 | Pierwszy start po aktualizacji -> jednorazowa propozycja testu środowiska (nie blokuje sprawdzania aktualizacji) | H | - | `EnvironmentCheckFlowTests` (decyzje), okno brak |
| FirstRun-15 | Wykryto zewnętrzny antywirus -> ostrzeżenie z listą produktów i ścieżką modów, "rozumiem" zapisuje sygnaturę i nie pokazuje ponownie | H | - | `EnvironmentCheckFlowTests` |
| FirstRun-16 | Świeża konfiguracja z wybranym Steam -> po starcie pętli głównej jednorazowy test logowania Steam (patrz Steam-06) | U | Steam | `SteamLoginCheckMessagesTests` (komunikaty) |
| FirstRun-17 | Aplikacja startuje offline -> lista z lokalnej bazy, pasek statusu pokazuje brak API, bez wyjątku | H | offline | `MainWindowViewModelSmokeTests` (konstruktor), offline brak |

### Shell

Funkcje: przełączanie panelu bocznego; zakładki Moje zestawy / Katalog / Dodatki DLL / Role / Serwery Discord; menu głównego (ustawienia, informacje, narzędzia ToU, naprawa, SUStats, polecane Discordy, sprawdź aktualizacje modów, przegląd dysku); pasek statusu (API, liczba online, miejsce na dysku, liczba modów i aktualizacji, chat); toasty; konsola (tryb dev); tray (minimalizacja, przywrócenie, szybkie uruchomienie, licznik nieprzeczytanych); okno "Informacje" (wersja, linki, wsparcie); motyw sezonowy (śnieg w okresie świątecznym).

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| Shell-01 | Start -> zakładki widoczne (`SelectBrowserTabCommand`) -> przełączenie każdej zakładki zmienia listę i zachowuje wyszukiwanie/filtr per zakładka | H | PL/EN | `BrowserFilterFavoritesHeadlessTests`, `BrowserSessionStateTests` |
| Shell-02 | `TogglePaneCommand` -> panel boczny zwija się i rozwija, stan zapamiętany po restarcie | H | - | `BrowserSessionStateTests` (częściowo) |
| Shell-03 | Menu głównego -> każda pozycja otwiera właściwy panel/okno i zamyka poprzedni modal (`CloseToolModalCommand`) | H | - | `DiscordLoginFlowTests` (tylko SUStats), reszta brak |
| Shell-04 | Pasek statusu: API OK -> zielony stan i liczba online; API niedostępne -> stan błędu, ponowna próba po odświeżeniu | H | offline | brak |
| Shell-05 | Pasek statusu: liczba zainstalowanych modów i dostępnych aktualizacji, tooltip z listą | H | - | `ModCardVersionTests` (częściowo) |
| Shell-06 | Pasek statusu: wolne miejsce na dysku modów, zmiana po instalacji moda | H | - | brak |
| Shell-07 | Toast sukcesu/błędu/info pojawia się, znika po czasie, kliknięcie zamyka | H | - | `ToastViewsHeadlessTests`, `ToastServiceTests` |
| Shell-08 | Zmiana języka PL -> EN w locie (z ustawień po restarcie) -> wszystkie widoczne etykiety w EN, brak surowych kluczy | H | PL/EN | `LocalizedBindingTests`, `LocalizationKeyUsageTests` |
| Shell-09 | Tryb dev wyłączony -> konsola niedostępna; włączony -> okno konsoli pokazuje logi i bufor wsteczny | H/U | dev | `ConsoleLogBacklogTests` (bufor), okno brak |
| Shell-10 | Minimalizacja z włączonym "zwiń do zasobnika" -> okno znika, ikona w tray, pierwszy raz pokazuje dymek, przywrócenie z tray | U | tray | brak |
| Shell-11 | Tray: menu "szybkie uruchomienie" zawiera ostatnie mody, kliknięcie uruchamia moda (Launch-01) | U | tray | brak (`AppSettingsFlowTests` tylko przełącznik) |
| Shell-12 | Tray: licznik nieprzeczytanych wiadomości czatu na ikonie, zerowanie po otwarciu czatu | U | tray | `NotificationBadgeRendererTests` (render ikony) |
| Shell-13 | Okno "Informacje" (`ShowInfoCommand`) -> wersja, linki Discord/e-mail, karta wsparcia, przycisk sprawdzenia aktualizacji | H | PL/EN | `InfoPanelHeadlessTests` |
| Shell-14 | Okres świąteczny -> nakładka śniegu włączona, poza okresem wyłączona | H | - | `SeasonalTests` (logika) |
| Shell-15 | Zmiana rozmiaru okna do minimum -> brak obciętych przycisków akcji, szuflady inspektora nie nakładają się na listę | U | - | `SettingsPanelLayoutGuardTests`, `ModalOverlayRenderTests` (częściowo) |
| Shell-16 | Dialog modalny (potwierdzenie) blokuje interakcję z tłem, Escape anuluje, Enter potwierdza | H | - | `ModalDialogHeadlessTests`, `ConfirmDialogHeadlessTests`, `ModalOverlayHeadlessTests` |

### Catalog

Funkcje: lista modów z karty (ikona, nazwa, wersja, status, badge beta/aktualizacja); wyszukiwanie; filtr ulubionych; sortowanie (popularność rosnąco/malejąco, nazwa A-Z/Z-A); gwiazdka ulubionych; szuflada szczegółów moda (opis, wersja, repo, zgodność z wersją gry, zgodne DLL, VirusTotal, changelog); szybka instalacja i uruchomienie z karty; podwójne kliknięcie; skrót na pulpit; otwarcie folderu.

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| Catalog-01 | Zakładka Katalog -> lista modów z katalogu z poprawnym statusem (zainstalowany / nie / aktualizacja) | H | Steam/Epic | `ModPresentationTests`, `CatalogRowHeadlessTests` |
| Catalog-02 | Wyszukiwanie po fragmencie nazwy -> lista zawęża się, brak wyników pokazuje stan pusty z "wyczyść filtry" | H | PL/EN | `CatalogSearchMatchTests`, `BrowserFilterFavoritesHeadlessTests` |
| Catalog-03 | Gwiazdka na karcie -> mod w ulubionych, filtr "tylko ulubione" pokazuje tylko jego, ulubione zostają po restarcie | H/U | - | `BrowserFilterFavoritesHeadlessTests`, `FavoriteModsRepositoryTests` (Core) |
| Catalog-04 | `ClearBrowserFiltersCommand` -> czyści wyszukiwanie i filtr ulubionych | H | - | `BrowserFilterFavoritesHeadlessTests` |
| Catalog-05 | Sortowanie: cztery opcje -> poprawna kolejność, zaznaczenie wybranej opcji w menu, wybór moda zostaje zaznaczony po zmianie sortowania | H | - | `ModListSortTests`, `SortChangeSelectionTests` |
| Catalog-06 | Kliknięcie karty -> szuflada szczegółów: opis, wersja, data, repozytorium, typ | H | PL/EN | `ModDetailDrawerHeadlessTests` |
| Catalog-07 | Szuflada: zgodność z zainstalowaną wersją gry (zgodny / niezgodny / sprawdzanie / błąd sprawdzania) | H | Steam/Epic | `CompatibilityLabelTests`, `ModDetailDrawerHeadlessTests` |
| Catalog-08 | Szuflada: lista zgodnych DLL i przejście do inspektora DLL (`OpenDllAddonFromCatalogCommand`) | H | - | `CatalogRowTemplateBindingTests` (tylko binding) |
| Catalog-09 | Szuflada: link VirusTotal (`OpenVirusTotalReportCommand`) widoczny tylko gdy jest wynik skanu | H | - | `ModDetailDrawerHeadlessTests` (widoczność) |
| Catalog-10 | Szuflada: "Changelog" otwiera okno zmian moda, zamknięcie wraca do szuflady | H | PL/EN | `ModChangelogServiceTests` (Core), UI brak |
| Catalog-11 | Szuflada: "Skrót" tworzy skrót .lnk na pulpicie uruchamiający moda; błąd tworzenia daje komunikat | U | - | `ModDetailDrawerHeadlessTests` (przycisk), skrót brak |
| Catalog-12 | Szuflada: "Otwórz folder" otwiera Eksplorator w katalogu instalacji moda | U | - | brak |
| Catalog-13 | Podwójne kliknięcie karty zainstalowanego moda -> uruchamia go; niezainstalowanego -> otwiera szczegóły | H | - | `ModInstallFlowTests` (częściowo) |
| Catalog-14 | Katalog niedostępny (offline) -> lista z lokalnej bazy z oznaczeniem, ponowna synchronizacja po powrocie sieci | H | offline | `CatalogSyncServiceTests` (Core), UI brak |
| Catalog-15 | Mod bez zgodności z wersją gry w trybie beta Steam -> ostrzeżenie o niezgodności przed instalacją | H | beta, Steam | `CompatibilityLabelTests` |
| Catalog-16 | Przełączenie języka -> nazwy kanałów, statusy i tooltipy w nowym języku bez restartu listy | H | PL/EN | `LocalizedBindingTests` |

### Install

Funkcje: Zainstaluj (full mod do izolowanej instancji, Steam: kopia vanilli + mod, Epic: nakładka na instalację legendary); Zainstaluj wybraną wersję (panel wyboru wersji i flyout historii wersji); instalacja wersji beta moda; odinstalowanie z potwierdzeniem; panel po instalacji (sukces: uruchom, dodaj DLL, changelog, Discord; porażka: ponów, kopiuj log, wsparcie AI); tryb zbiorczy (zaznacz wiele kart, zainstaluj/zaktualizuj/odinstaluj, podsumowanie); blokada równoległych operacji na tym samym modzie.

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| Install-01 | Zainstaluj moda z katalogu -> postęp -> panel sukcesu, mod oznaczony jako zainstalowany, wersja w mapie instalacji | H | Steam/Epic | `ModInstallFlowTests` (atrapa instalatora) |
| Install-02 | Instalacja Steam na prawdziwym API i CDN: vanilla z 7z + mod -> struktura BepInEx, `Among Us.exe`, brak plików poza katalogiem testowym | U/D | Steam | `ModInstallTests`, `ModExtractionTests` (Core, bez UI) |
| Install-03 | Instalacja Epic: nakładka na instalację legendary, mod startuje z pliku Epic | U | Epic | `ModInstallTests` (nakładka plikowa), UI brak |
| Install-04 | Instalacja przerwana błędem sieci -> panel porażki z zlokalizowanym komunikatem, brak śmieci w katalogu, ponów kończy się sukcesem | H | offline | `ModInstallFlowTests` (Failure_*, Retry) |
| Install-05 | Zła suma SHA256 pobranego archiwum -> instalacja odrzucona, stara wersja nietknięta | H | - | `Sha256VerifierTests` (Core), UI brak |
| Install-06 | Platforma nieznana lub mod nie w konfiguracji -> odmowa przed zapisem czegokolwiek | H | - | `ModInstallFlowTests` (Failure_UnknownPlatform, MissingFromConfiguration) |
| Install-07 | "Zainstaluj wybraną wersję" -> panel wersji -> wybór starszej wersji -> instalacja tej wersji, status "przypięta" | H | - | `VersionChangeTransactionTests`, `DllPackPinTests` (częściowo), flyout brak |
| Install-08 | Flyout historii wersji ładuje się, błąd ładowania pokazuje komunikat, wybór wersji instaluje ją (`InstallVersionFromFlyoutAsync`) | H | - | brak |
| Install-09 | Mod z dostępną betą -> "Zainstaluj betę" (`InstallAvailableBetaCommand`) -> instalacja bety, badge beta na karcie | H | beta | `Core.Tests/Api/CatalogBetaMappingTests`, `InstallationMapBetaTests` (Core), UI brak |
| Install-10 | Odinstaluj -> dialog potwierdzenia z nazwą moda; Anuluj/Escape nic nie zmienia; Potwierdź usuwa katalog i czyści konfigurację | H | Steam/Epic | `UninstallFlowTests` |
| Install-11 | Odinstalowanie ze ścieżką poza katalogiem modów (korzeń, rodzic, profil użytkownika) -> blokada z komunikatem, pliki nietknięte | H | - | `UninstallFlowTests` (Guard_*), `MainWindowViewModelSmokeTests` |
| Install-12 | Panel po instalacji: "Uruchom" startuje moda, "Dodaj DLL" otwiera wybór DLL, "Changelog", "Discord Hub"; "nie pokazuj więcej" zapisuje flagę i kolejne instalacje pokazują toast | H | - | `ModInstallFlowTests`, `PostInstallViewsHeadlessTests` |
| Install-13 | Panel porażki: "Kopiuj log" kopiuje do schowka, "Wsparcie AI" otwiera panel analizy z logiem instalacji | U | - | `PostInstallViewsHeadlessTests` (widok), schowek brak |
| Install-14 | Dwie operacje na tym samym modzie naraz (instalacja + aktualizacja/odinstalowanie) -> druga odmówiona, karta zablokowana na czas pierwszej | H | - | `OperationGuardWiringTests`, `InstallationConcurrencyWiringTests`, `ModOperationReservationsTests` (Core) |
| Install-15 | Tryb zbiorczy: włącz chip, zaznacz 3 mody, "Zainstaluj" -> kolejka, pasek pokazuje postęp, podsumowanie z wynikami | H | - | `BulkActionBarHeadlessTests`, `BulkInstallSummaryTests`, `MainWindowViewModelSmokeTests` |
| Install-16 | Tryb zbiorczy: mieszane zaznaczenie (zainstalowane + nie) -> przyciski i liczniki odpowiadają zaznaczeniu, beta z aktualizacją nie jest oferowana do update | H | beta | `BulkActionBarHeadlessTests` |
| Install-17 | Tryb zbiorczy: odinstaluj zaznaczone -> jedno potwierdzenie, wszystkie usunięte | H | - | `BulkActionBarHeadlessTests` (przyciski), operacja brak |
| Install-18 | Mało miejsca na dysku w trakcie instalacji -> błąd z czytelnym komunikatem, brak częściowej instancji | D | - | brak |
| Install-19 | Przywracanie po awarii: ubicie procesu w połowie instalacji -> przy starcie brak uszkodzonej instancji, ponowna instalacja działa | D | Steam | `ModInstallTransactionTests` (Core) |
| Install-20 | Antywirus usuwa plik z instalacji -> komunikat o wykluczeniu i link do narzędzia środowiska (Repair-05) | D | - | brak |

### ModUpdate

Funkcje: sprawdzanie aktualizacji modów przy starcie, cyklicznie w tle i z menu; okno potwierdzenia aktualizacji z podglądem zmian; aktualizacja pojedyncza i zbiorcza z postępem i podsumowaniem; automatyczna aktualizacja (przełącznik per mod); cofnięcie przy błędzie; ochrona przed downgrade'em i niezgodnym celem; przypięta wersja nie jest podbijana.

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| ModUpdate-01 | Zainstalowany mod w starszej wersji -> baner/badge aktualizacji na karcie i w pasku statusu | H | - | `ModCardVersionTests`, `ModUpdateFlowTests` |
| ModUpdate-02 | "Zaktualizuj" -> potwierdzenie z listą zmian -> postęp -> wersja nowa, toast "zaktualizowano" | H | Steam/Epic | `ModUpdateFlowTests` (Success_*), `UpdatePreviewStableTargetTests` |
| ModUpdate-03 | Aktualizacja kończy się błędem -> katalog, konfiguracja i karta wracają do stanu sprzed aktualizacji | H | - | `ModUpdateFlowTests` (Failure_*, rollback) |
| ModUpdate-04 | Katalog niedostępny podczas sprawdzania -> komunikat "nie udało się sprawdzić", nie "aktualne" | H | offline | `ModUpdateFlowTests` (Update_WhenCatalogIsUnreachable) |
| ModUpdate-05 | Ta sama wersja lub starsza w katalogu -> "masz najnowszą" i brak downgrade'u | H | - | `ModUpdateFlowTests` (NoUpdate, NoDowngrade) |
| ModUpdate-06 | Menu "Sprawdź aktualizacje modów" -> dialog "brak aktualizacji" lub lista aktualizacji | H | - | `ModUpdateFlowTests` (częściowo) |
| ModUpdate-07 | Wiele aktualizacji -> sekwencja dialogów lub podsumowanie zbiorcze (`BulkUpdateSummaryDialog`) z wynikiem per mod | H | - | `BulkInstallSummaryTests`, `SpecializedDialogsOverlayTests` (render) |
| ModUpdate-08 | Przełącznik auto-aktualizacji moda włączony -> aktualizacja cicha przy starcie z toastem, bez dialogu | H | - | brak (przełącznik: `DllManagementPanelHeadlessTests` tylko dla DLL) |
| ModUpdate-09 | Mod z przypiętą wersją -> aktualizacja pomija go, szuflada pokazuje informację o przypięciu | H | - | `ModVersionPinResolverTests` (Core), `PackDllRedesignTests` |
| ModUpdate-10 | Aktualizacja gdy aktualna operacja trwa -> polecenie ignorowane/odmowa, rezerwacja mod|operacja | H | - | `ModUpdateFlowTests` (Reservation_*, UpdateCommand_Ignored) |
| ModUpdate-11 | Cel aktualizacji zmieniony w katalogu między sprawdzeniem a potwierdzeniem -> ponowna walidacja odrzuca nieaktualny cel | H | - | `UpdateTargetRevalidatorTests` (Core), `UpdatePreviewStableTargetTests` |
| ModUpdate-12 | Aktualizacja full moda zachowuje dodatki DLL i konfigurację użytkownika | H/U | - | `FullModAddonPreservationServiceTests` (Core), `FullModUpdateGuardTests` |
| ModUpdate-13 | Aktualizacja trwa, aplikacja zamknięta w trakcie -> po starcie instancja odzyskana lub czysto cofnięta | D | Steam | `ModInstanceInstallerUpdateRecoveryTests` (Core) |
| ModUpdate-14 | Cykliczny odświeżacz w tle -> nowa aktualizacja pojawia się bez restartu i aktualizuje tray | U | tray | brak |

### AppUpdate

Funkcje: sprawdzenie aktualizacji aplikacji przy starcie i ręcznie ("Informacje" -> "Sprawdź aktualizacje"); dialog Velopack z postępem i restartem; kanał stable/beta (zmiana wymusza restart); changelog po pierwszym starcie nowej wersji; instalator (Bootstrapper/Setup) i upgrade z 3.x.

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| AppUpdate-01 | Ręczne "Sprawdź aktualizacje" bez nowszej wersji -> komunikat "masz najnowszą" | H | - | `InfoPanelHeadlessTests` (przycisk), `VelopackUpdateChannelTests` (Core) |
| AppUpdate-02 | Dostępna aktualizacja -> dialog z wersją i listą zmian -> "Aktualizuj" pobiera, pokazuje postęp, restartuje w nowej wersji | D | stable/beta | `VelopackUpdateDialogLocalizationTests` (tylko teksty), `VelopackMigrationTests` (Core) |
| AppUpdate-03 | Odmowa/odłożenie aktualizacji -> aplikacja działa dalej, ponowne pytanie przy następnym starcie | D | - | brak |
| AppUpdate-04 | Błąd sieci przy sprawdzaniu w tle -> bez dialogu; ręcznie -> komunikat błędu | H | offline | `VelopackUpdateChannelTests` (Core), UI brak |
| AppUpdate-05 | Zmiana kanału stable -> beta w ustawieniach + zapis -> komunikat o restarcie -> restart -> następne sprawdzenie używa kanału beta | D | beta | `UpdateChannelRestartLocalizationTests` (teksty) |
| AppUpdate-06 | Pierwszy start po aktualizacji -> okno changelogu, zamknięte nie pojawia się ponownie dla tej wersji | U | PL/EN | `ChangelogServiceTests`, `ChangelogDiagnosticsWiringTests` (Core/log) |
| AppUpdate-07 | Changelog niedostępny w API -> fallback do GitHub, a przy braku obu bez blokowania startu | H | offline | `ChangelogServiceTests` (Core) |
| AppUpdate-08 | Czysta instalacja z `Setup.exe` -> skrót, wpis ARP, rejestracja protokołu `susmodder://`, pierwszy start (FirstRun-01) | D | - | brak |
| AppUpdate-09 | Upgrade 3.1.5 -> 4.x instalatorem nad starą wersją -> migracja bazy 18 -> 24, dane użytkownika i instancje zachowane, aplikacja startuje | D | - | `Upgrade3xTests`, `smoke-upgrade-3x-vm202.ps1` (bez UI) |
| AppUpdate-10 | Aktualizacja Velopack 4.x -> 4.y na vm202: dane zostają, po restarcie nowa wersja w tytule okna | D | stable/beta | `build-dual-channel.ps1` (build), scenariusz brak |
| AppUpdate-11 | Odinstalowanie aplikacji z Panelu sterowania -> pliki programu usunięte, dane użytkownika według polityki | D | - | brak |
| AppUpdate-12 | Rejestracja protokołu i skrótów brakuje w rejestrze -> aplikacja sama naprawia wpis przy starcie (`CheckWindowsRegistryRegistration`) | D | - | brak |

### Modpacks

Funkcje: menu "Zestawy" (przycisk akcji FAB): wpisz kod, utwórz lokalny, utwórz i udostępnij, udostępnij istniejący, lista udostępnionych (kopiuj kod/link, usuń, odśwież); kreator (cel, mod główny z katalogu lub własny z GitHuba, dodatki DLL z katalogu/pliku/GitHub release, nazwa i ustawienia, podsumowanie, wykonanie z etapami); podgląd zestawu przed instalacją (nazwa lokalna, zgoda na zewnętrzne DLL); wynik z kodem i linkiem; deep link `susmodder://pack/KOD`.

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| Modpacks-01 | "Wpisz kod" -> poprawny kod -> podgląd z zawartością -> "Zainstaluj" -> zestaw w Moich zestawach | H | Steam/Epic | `ModPackFlowTests` (CodeEntry_Valid, Result_Success), `ModPackViewsHeadlessTests` |
| Modpacks-02 | Pusty lub zniekształcony kod -> komunikat o nieprawidłowym kodzie, brak zapytania do API | H | - | `ModPackFlowTests` (CodeEntry_EmptyOrMalformed), `ModPackCodeValidatorTests` (Core) |
| Modpacks-03 | Nieistniejący kod -> dialog "nie znaleziono", brak podglądu | H | - | `ModPackFlowTests` (UnknownCode) |
| Modpacks-04 | Błąd sieci przy pobraniu zestawu -> ogólny komunikat bez wycieku szczegółów | H | offline | `ModPackFlowTests` (NetworkError) |
| Modpacks-05 | Podgląd: nazwa lokalna przycinana, pusta -> instalator wybiera domyślną; "Anuluj" nic nie instaluje | H | - | `ModPackFlowTests` (Preview_*) |
| Modpacks-06 | Podgląd z zewnętrznym DLL -> wymaga zgody na ryzyko; DLL niezweryfikowany -> blokada mimo zgody | H | - | `ModPackFlowTests` (Preview_ExternalDll*) |
| Modpacks-07 | Instalacja zestawu na prawdziwym API: katalog + DLL -> instancja z wersjami z zestawu, Installation Map poprawna | D | Steam/Epic | `ModPackBackendIntegrationTests`, `ModPackInstallerTests` (Core) |
| Modpacks-08 | Kreator "Utwórz lokalny": cel Personal -> mod główny z katalogu -> dodatki -> nazwa -> podsumowanie -> wykonanie etapów -> instancja gotowa | H | Steam/Epic | `ModPackWizardEngineTests`, `ModPackViewsHeadlessTests` |
| Modpacks-09 | Kreator "Utwórz i udostępnij": cel ForFriends -> ważność (TTL) -> kod i link w wyniku, kopiowanie kodu/linku do schowka | H/U | - | `ModPackViewsHeadlessTests`, `ModPackServiceOwnerTokenTests` (Core), schowek brak |
| Modpacks-10 | Kreator "Udostępnij istniejący": źródło z Moich zestawów -> pomija krok celu -> wynik z kodem | H | - | `ModPackWizardSourceGuardTests`, `ModPackWizardCreateGuardTests` |
| Modpacks-11 | Kreator: własny mod z GitHuba (URL, wersja), własne DLL z pliku, własny full mod z wersją Among Us | H | - | `ModPackWizardEngineTests`, `ModPackInstallerCustomFullAmongVersionTests` (Core) |
| Modpacks-12 | Deep link przy działającej aplikacji (`susmodder://pack/KOD`) -> drugie wywołanie przekazuje kod do pierwszego, podgląd się otwiera; `autoInstall=true` instaluje bez pytania o podgląd | U | - | `DeepLinkServiceTests`, `DeepLinkIpcMutexTests` (Core), UI brak |
| Modpacks-13 | Lista udostępnionych: pozycje z kodem, "Kopiuj kod"/"Kopiuj link", "Usuń" z potwierdzeniem usuwa po stronie serwera (wymaga tokenu właściciela) | H | - | `SharedPacksListViewHeadlessTests`, `ModPackServiceListAndDeleteTests` (Core) |
| Modpacks-14 | Brak tokenu właściciela zestawu (po resecie) -> udostępnianie zablokowane z komunikatem, nie wysyła | H | - | `ModPackOwnerTokenGateTests`, `PackTouConfigSaveGuardTests` |
| Modpacks-15 | Kreator: błąd w trakcie etapu -> etap oznaczony jako nieudany, kolejne zatrzymane, możliwość zamknięcia bez uszkodzonej instancji | H | - | `ModPackWizardEngineTests` (stany etapów) |
| Modpacks-16 | Kod zestawu zawiera własną zawartość (custom content) -> przy instalacji przez inny komputer pliki trafiają do instancji | D | Steam | `ModPackServiceCustomContentTests` (Core), UI brak |
| Modpacks-17 | Menu zestawów (FAB): rozwinięcie/zwinięcie, każda z czterech akcji otwiera właściwe okno | H | - | `ModPackViewsHeadlessTests` (częściowo) |

### PackInstance

Funkcje: lista Moje zestawy z szybkim dostępem w panelu bocznym; szuflada instancji (wersja, zgodność z grą, zawartość, co się zmieniło, status naprawy); Uruchom; Aktualizuj; Napraw (z kontrolą zgodności i zgodą); Sprawdź ponownie; Zmień nazwę; Klonuj; Usuń; Udostępnij; Zapisz/Zastosuj konfigurację ToU; Otwórz folder.

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| PackInstance-01 | Moje zestawy -> lista instancji z nazwami i wersjami; wybór otwiera szufladę z poprawnymi danymi | H | Steam/Epic | `PackInstanceDetailDrawerHeadlessTests` |
| PackInstance-02 | Szuflada: zgodność z grą (zgodna / niezgodna z wersjami / nie sprawdzono / błąd), przycisk "sprawdź ponownie" | H | Steam/Epic | `PackInstanceDetailDrawerHeadlessTests`, `DllInstanceCompatibilityTests` |
| PackInstance-03 | "Uruchom zestaw" (`LaunchPackInstanceCommand`) -> gra startuje z instancji (Launch-01) | U | Steam/Epic | `ModPackRepairFlowTests` (RepairInProgress nie startuje), start brak |
| PackInstance-04 | "Aktualizuj" gdy zestaw ma nowszą wersję -> zmiany pokazane ("co się zmieniło"), instancja zaktualizowana | H | - | `PackUpdateDeltaTests`, `ModPackUpdateCheckerTests` (Core) |
| PackInstance-05 | Niezgodność wersji gry -> akcja "Napraw" -> zgoda użytkownika -> naprawa z tokenem kontroli -> ponowne sprawdzenie -> sukces dopiero po zweryfikowanym rechecku | H | Steam/Epic | `ModPackRepairFlowTests`, `ModPackRepairRowStateTests` |
| PackInstance-06 | Naprawa: odmowa zgody -> nic nie wywołane; zmiana zaznaczenia po zgodzie -> naprawa nie startuje; równoległa naprawa zablokowana | H | - | `ModPackRepairFlowTests` |
| PackInstance-07 | Naprawa na prawdziwej instalacji Steam (pobranie vanilli w innej wersji) -> instancja uruchamialna, wersja gry zgodna | U/D | Steam | `ModPackInstallerRepairTests` (Core) |
| PackInstance-08 | Naprawa wstrzymana (np. brak logowania Steam/Epic) -> stan "wstrzymana" z powodem, wznowienie po zalogowaniu | H | Steam/Epic | `ModPackRepairPausedTests` |
| PackInstance-09 | Zmień nazwę -> dialog -> nowa nazwa w liście i na dysku; pusta/zduplikowana nazwa odrzucona | H | - | `RenameInstanceWiringTests`, `ModInstanceInstallerTests` (Core) |
| PackInstance-10 | Klonuj -> dialog opcji (co skopiować) -> nowa instancja niezależna, edycja klonu nie zmienia oryginału | H | - | `ModInstanceInstallerTests` (Clone, Core), `PackInstanceDetailDrawerHeadlessTests` (przycisk) |
| PackInstance-11 | Usuń -> potwierdzenie -> katalog instancji i wpis w bazie usunięte, tray zaktualizowany | H | - | `PackInstanceDetailDrawerHeadlessTests`, `UninstallFlowTests` (analogia) |
| PackInstance-12 | Udostępnij instancję -> kreator w trybie ShareExisting z wstępnie wypełnionymi danymi | H | - | `ModPackWizardSourceGuardTests` |
| PackInstance-13 | "Zapisz konfigurację ToU" przechwytuje konfigurację z instancji, "Zastosuj" nadpisuje konfigurację gry; chroniony przed zapisem pustej | H | - | `PackTouConfigSaveGuardTests`, `PackTouConfigSaveWiringTests`, `ModInstanceTouConfigServiceTests` (Core) |
| PackInstance-14 | "Otwórz folder" otwiera katalog instancji w Eksploratorze | U | - | brak |
| PackInstance-15 | Pusta lista zestawów -> panel podpowiedzi (`PackInstancesHintPanel`) z akcją tworzenia | H | - | `PackDllRedesignTests` (częściowo) |
| PackInstance-16 | Podwójne kliknięcie zestawu w liście/panelu bocznym -> uruchamia instancję (`PackInstanceDoubleClickCommand`) | U | - | brak |

### Dll

Funkcje: zakładka Dodatki DLL (lista, wyszukiwanie, sortowanie); inspektor DLL (opis, wersja, zgodne mody, zainstalowane w, zgodność z grą, auto-aktualizacja); instalacja DLL do wybranych modów/zestawów i odinstalowanie (zmiany celów i "Zastosuj"); okno wyboru DLL z moda (`ShowDllSelectionCommand`); sprawdzenie aktualizacji DLL; zbiorcze otwarcie inspektora; dołączenie DLL do zestawu.

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| Dll-01 | Zakładka DLL -> lista z wersjami i statusami; wyszukiwanie zawęża | H | - | `DllManagementPanelHeadlessTests` |
| Dll-02 | Inspektor DLL: lista zgodnych modów, zaznaczenie celu, "Zastosuj zmiany" -> DLL zainstalowany w wybranym modzie | H | - | `DllManagementPanelHeadlessTests`, `DllManagementPanelBindingTests` |
| Dll-03 | Instalacja DLL do full moda: plik w `BepInEx/plugins`, wpis w Installation Map, SHA256 zgodny | U/D | Steam/Epic | `DllInstallLifecycleTests`, `DllModDownloadTests` (Core/API) |
| Dll-04 | Podmieniona treść DLL (zły SHA256) -> odrzucona, stary plik zostaje | D | - | `DllInstallLifecycleTests` |
| Dll-05 | Odinstalowanie DLL z moda -> plik usunięty, mapa instalacji zaktualizowana, inny mod z tym DLL nietknięty | H/U | - | `DllInstallLifecycleTests`, `DllModificationServiceMapTests` (Core) |
| Dll-06 | DLL dobrany przez serwer do wersji moda głównego (macierz zgodności) -> po zmianie wersji moda status "do aktualizacji" | H | - | `DllInstanceCompatibilityTests`, `DllReleaseResolverTests` (Core) |
| Dll-07 | "Sprawdź aktualizacje DLL" (`CheckDllUpdatesCommand`) -> lista aktualizacji -> potwierdzenie -> postęp -> podmiana pliku | H | - | brak (tylko `DllUpdateManagerCheckTests` w Core) |
| Dll-08 | Przełącznik auto-aktualizacji DLL (`ToggleDllAutoUpdateCommand`) zapisany i uwzględniony przy starcie | H | - | `DllManagementPanelHeadlessTests` |
| Dll-09 | DLL niezgodny z zainstalowaną wersją gry/moda -> ostrzeżenie w inspektorze, ukryte niezgodne cele z licznikiem | H | - | `DllInstanceCompatibilityTests`, `DllManagementPanelHeadlessTests` |
| Dll-10 | Okno wyboru DLL z moda (`DllModSelectionView`): zaznacz DLL -> OK/Zastosuj -> instalacja do tego moda | H | - | `DllInstanceCompatibilityTests` (częściowo), widok brak |
| Dll-11 | Instalacja DLL do zestawu: przypięcie wersji DLL w instancji zestawu, aktualizacja zestawu nie psuje DLL | H | - | `DllPackPinTests`, `ModPackInstallerDllResolutionTests` (Core) |
| Dll-12 | Zbiorczy inspektor DLL z trybu zbiorczego (`BulkOpenSelectedDllInspectorCommand`) | H | - | `BulkActionBarHeadlessTests` (przycisk) |
| Dll-13 | Instalacja DLL gdy mod nie jest zainstalowany -> komunikat "najpierw zainstaluj moda", brak zmian | H | - | `DllManagementPanelHeadlessTests` |
| Dll-14 | Błąd pobrania DLL (404 w katalogu, np. CrowdedMod 2.12.0 bez wariantów) -> czytelny komunikat, brak zepsutej instalacji | H/D | - | `DllModDownloadTests` zgłasza brak wariantu, UI brak |

### Launch

Funkcje: Uruchom moda (Steam: z katalogu instancji; Epic: przez legendary z izolowaną instalacją); wybór SUStats przed startem; tworzenie/usuwanie pliku api-set; ostrzeżenie o starym układzie overlay; nadzór nad startem i analiza `LogOutput.log`; panel diagnostyki startu (problem, folder moda, logi BepInEx, narzędzie firewall, wsparcie AI, paczka wsparcia); błąd Epic z logiem; szybkie uruchomienie (karta, tray); uruchom wiele instancji (dev).

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| Launch-01 | Uruchom zainstalowanego moda (Steam) -> proces gry z katalogu instancji, BepInEx ładuje wtyczki, brak panelu błędu | U | Steam | `ModLaunchTests` (vm201, filtr Launch, poza standardowym przebiegiem) |
| Launch-02 | Uruchom moda w trybie Epic -> start przez legendary z zalogowanym kontem | U | Epic | brak (wymaga konta Epic) |
| Launch-03 | "Uruchom" dla moda niezainstalowanego -> komunikat/instalacja, nie crashuje | H | - | `ModInstallFlowTests` (częściowo) |
| Launch-04 | Gra już działa -> odmowa drugiego startu z komunikatem | U | - | `ModLaunchTests` (guard w skrypcie) |
| Launch-05 | Mod z nieudanym ładowaniem (crash/`plugin_load_failed`) -> panel diagnostyki z wykrytym problemem i akcjami | H/U | - | `BepInExLogAnalyzerTests`, `LaunchSupervisorTests` (Core), `LaunchDiagnosticsFirewallToolTests` |
| Launch-06 | Panel diagnostyki: "Otwórz folder moda", "Otwórz logi BepInEx" otwierają Eksplorator we właściwym miejscu | U | - | brak |
| Launch-07 | Diagnostyka wskazuje blokadę firewalla -> przycisk narzędzia firewall otwiera Repair-04 z mod wstępnie wybranym | H | - | `LaunchDiagnosticsFirewallToolTests`, `ModDetailFirewallRulesTests` |
| Launch-08 | "Wsparcie AI": analiza problemu wysyła kontekst, wynik i ocena "pomogło/nie pomogło" (`AnalyzeProblemAsync`, `SendAiSupportFeedbackAsync`) | H | offline | `SupportDtosTests`, `SupportDiagnosticContextBuilderTests` (Core), UI brak |
| Launch-09 | "Generuj paczkę wsparcia" -> plik zip z logami i konfiguracją bez sekretów, ścieżka pokazana użytkownikowi | U | - | `SupportBundleServiceTests` (Core), UI brak |
| Launch-10 | Wybór SUStats przy starcie moda (zalogowany, wybrany serwer) -> dialog potwierdzenia, "tak" tworzy plik api-set, "nie" uruchamia bez; plik usuwany, gdy nie potrzebny | H/U | - | `SUStatsLaunchChoiceTests` (Core), `ApiSetManagerTests` (Core), UI brak |
| Launch-11 | Mod ze starym układem overlay -> ostrzeżenie z możliwością kontynuacji lub anulowania | H | - | `OldOverlayLayoutLaunchWiringTests`, `OldOverlayLayoutCheckTests` |
| Launch-12 | Błąd startu Epic -> okno błędu z logiem, "Kopiuj log", "Zamknij" | H | Epic | `EpicErrorDialogHeadlessTests`, `EpicErrorDialogViewModel` |
| Launch-13 | Szybkie uruchomienie z karty (`QuickLaunchCommand`) i z tray uruchamia właściwego moda, nie zaznacza go zbędnie | H/U | tray | brak |
| Launch-14 | Uruchomienie bez katalogu Among Us (usunięty) -> `AmongUsNotFoundView` zamiast crasha | H | Steam | `AmongUsNotFoundViewHeadlessTests` |
| Launch-15 | Tryb dev: "Uruchom wiele instancji" startuje drugi proces gry z tej samej instalacji | U | dev | brak |
| Launch-16 | Mod w karcie "Instaluje się" -> Uruchom zablokowany do końca operacji | H | - | `OperationGuardWiringTests` |

### Settings

Funkcje: okno ustawień (zapis, anuluj, domyślne, znacznik niezapisanych zmian); język; tryb gry (Steam/Epic, wymaga restartu); ścieżka instalacji modów (przeglądaj, reset, walidacja); kanał aktualizacji (restart); telemetria; tryb deweloperski i konsola; zasobnik (zwiń do tray, szybkie uruchomienie); kotwiczenie czatu; Steam: DepotDownloader; Epic: wersja legendary (zastosuj, przeładuj, ponów); reset fabryczny.

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| Settings-01 | Otwarcie ustawień ładuje zapisane wartości; zmiana pola oznacza niezapisane, cofnięcie zdejmuje znacznik | H | PL/EN | `AppSettingsFlowTests` |
| Settings-02 | Zapis przełączników (telemetria, tray, dev, kotwiczenie czatu) -> trwałe po restarcie | H/U | tray, dev | `AppSettingsFlowTests` |
| Settings-03 | Zmiana ścieżki modów: nowy katalog tworzony i zapisany; pusta ścieżka odrzucona; podczas trwającej instalacji zapis odrzucony | H | - | `AppSettingsFlowTests` (Save_NewModsFolder, Blank, WhileInstall), `ModsPathPickerLocalizationTests` |
| Settings-04 | Zmiana ścieżki modów -> lista modów przeładowana z nową ścieżką, stare instalacje nietknięte | H | - | `AppSettingsFlowTests` (częściowo) |
| Settings-05 | "Przeglądaj" otwiera systemowy wybór folderu, wybrany katalog trafia do pola | U | - | brak |
| Settings-06 | Zmiana trybu gry Steam -> Epic -> komunikat o restarcie -> aplikacja restartuje i startuje w Epic; nieudany restart zostawia aplikację otwartą z komunikatem | U | Steam/Epic | `AppSettingsFlowTests` (częściowo), restart brak |
| Settings-07 | Zmiana języka z zapisem -> nowy język po restarcie lub od razu, trwały | H | PL/EN | `AppSettingsFlowTests`, `StartupCultureApplierTests` |
| Settings-08 | Zmiana kanału aktualizacji -> komunikat o restarcie -> restart (patrz AppUpdate-05) | D | beta | `UpdateChannelRestartLocalizationTests` |
| Settings-09 | Konflikt zapisu: inna instancja zmieniła inne pola -> zmiany łączone; to samo pole -> raport konfliktu, ich wartość zostaje | H | - | `AppSettingsFlowTests` (Save_WhenAnotherInstance*) |
| Settings-10 | "Domyślne" (`ResetToDefaultCommand`) przywraca wartości i oznacza niezapisane | H | - | `AppSettingsFlowTests` (częściowo) |
| Settings-11 | Epic: sekcja wersji legendary -> lista wydań, "Zastosuj" przypina wersję, błąd listy z "Ponów", tryb ręczny | H | Epic | `LegendaryVersionContractTests`, `AppSettingsReorganizationTests`, `LegendaryVersionServiceTests` (Core) |
| Settings-12 | Steam: przełącznik DepotDownloader widoczny tylko w trybie Steam z ostrzeżeniem eksperymentalnym | H | Steam/Epic | `AppSettingsPanelHostingTests`, `AppSettingsReorganizationTests` |
| Settings-13 | Reset fabryczny: przycisk -> potwierdzenie -> usuwa mody i instalacje własne, zostawia vanillę i grę Steam, planuje reset AppData, restart | D | Steam/Epic | `FactoryResetFlowTests`, `ApplicationFactoryResetServiceTests` (Core, bez prawdziwego restartu) |
| Settings-14 | Po resecie fabrycznym następny start czyści AppData, zachowuje tokeny właściciela paczek, wymusza onboarding (FirstRun-05) | D | - | `FactoryResetFlowTests`, `FactoryResetCleanupSemanticsTests` (Core) |
| Settings-15 | Zamknięcie ustawień z niezapisanymi zmianami -> pytanie o zapis (zapisz / odrzuć / anuluj) | H | - | `SaveSettingsDialogLocalizationTests` (teksty), przepływ częściowo `AppSettingsFlowTests` |
| Settings-16 | Telemetria wyłączona -> brak heartbeatu, włączona -> wysłany w tle po starcie | H | - | brak (usługa bez testu UI) |

### Discord

Funkcje: panel Polecane serwery Discord (lista serwerów, dołączenie, instalacja/aktualizacja zestawu serwera, odświeżenie, Discord Hub); logowanie Discord do SUStats przez OAuth PKCE z lokalnym listenerem; wybór serwera SUStats z listy gildii; wylogowanie; auto-logowanie przy starcie.

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| Discord-01 | Menu "Polecane Discordy" -> lista serwerów z opisem, przyciskiem dołączenia i statusem zestawu | H | PL/EN | `RecommendedDiscordsPanelBindingTests`, `RecommendedDiscordsRowActionTests` |
| Discord-02 | "Dołącz" otwiera link zaproszenia w przeglądarce, "Discord Hub" otwiera oficjalny serwer | U | - | `DiscordServerPackTests` (logika), przeglądarka brak |
| Discord-03 | "Zainstaluj zestaw" serwera -> instalacja zestawu (patrz Modpacks-01); gdy zainstalowany starszy -> "Zaktualizuj" z badge aktualizacji | H | - | `RecommendedDiscordsUpdateBadgeTests`, `DiscordServerPackTests` |
| Discord-04 | Zestaw serwera niedostępny -> przycisk wyłączony z komunikatem; operacja trwa -> "zajęty" | H | - | `RecommendedDiscordsRowActionTests` |
| Discord-05 | "Odśwież" ładuje listę ponownie, błąd sieci zostawia poprzednią listę | H | offline | `DiscordServerAdapterTests` (Core), UI brak |
| Discord-06 | SUStats: stan niezalogowany pokazuje tylko "Zaloguj" | H | - | `DiscordLoginFlowTests` |
| Discord-07 | Logowanie: start otwiera przeglądarkę z URL PKCE, panel czeka na callback, powrót z kodem wymienia token, zapisuje zaszyfrowany, ładuje gildie (SUStats najpierw, potem po nazwie) | H | - | `DiscordLoginFlowTests` |
| Discord-08 | Logowanie na prawdziwym Discordzie: przeglądarka systemowa -> zgoda -> powrót na `127.0.0.1` -> panel zalogowany | U | - | brak (wymaga konta testowego) |
| Discord-09 | Anulowanie w przeglądarce / brak kodu / port zajęty / nie otwiera się przeglądarka -> zlokalizowany błąd, można ponowić | H | - | `DiscordLoginFlowTests` |
| Discord-10 | Wylogowanie -> token usunięty, wybrany serwer wyczyszczony, panel wraca do logowania | H | - | `DiscordLoginFlowTests` (częściowo), `SustatsCredentialsRepositoryTests` (Core) |
| Discord-11 | Wybór gildii SUStats -> zapisany, używany przy starcie moda (Launch-10) i zapisie konfiguracji na serwer (Tools-04) | H | - | `DiscordLoginFlowTests` |
| Discord-12 | Auto-logowanie przy starcie z zapisanym tokenem -> panel zalogowany bez interakcji; wygasły token -> bezpieczny powrót do stanu niezalogowanego | H | offline | `DiscordOAuthServiceSessionTests` (Core) |

### Tools

Funkcje: panel "Narzędzia ToU" (`AdditionalActionsPanel`): ustaw rozmiar lobby; zapisz konfigurację lokalnie; wczytaj lokalnie; zapisz na serwer SUStats; wczytaj z serwera; wczytaj z pliku txt; zmień nazwy presetów.

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| Tools-01 | Menu "Narzędzia ToU" -> panel z przyciskami; niedostępny, gdy nie wybrano zainstalowanego Town of Us | H | - | `CodeBehindDialogsHeadlessTests` (częściowo) |
| Tools-02 | "Ustaw rozmiar lobby" -> dialog -> wartość w zakresie -> zapis w konfiguracji moda; poza zakresem -> błąd zakresu | H | - | `CodeBehindDialogsHeadlessTests`, `LobbySizeRangeErrorLocalizationTests`, `LobbyUtilsCharacterizationTests` (Core) |
| Tools-03 | "Zapisz lokalnie" -> nazwa -> konfiguracja w bazie; "Wczytaj lokalnie" -> lista zapisanych -> wybrana nadpisuje konfigurację gry | H | - | `TouConfigRepositoryTests` (Core), przepływ UI brak |
| Tools-04 | "Zapisz na serwer" bez zalogowanego SUStats -> komunikat; zalogowany -> zapis i potwierdzenie | H | - | brak |
| Tools-05 | "Wczytaj z serwera" -> lista konfiguracji (`LoadServerConfigView`) -> wybór -> zastosowana | H | - | `MediumDialogsOverlayTests` (render), przepływ brak |
| Tools-06 | "Wczytaj z pliku txt" -> systemowy wybór pliku -> import presetów | U | - | brak |
| Tools-07 | "Zmień nazwy presetów" -> edycja i zapis nazw -> zapis do pliku konfiguracji ToU, walidacja pustych nazw | H | PL/EN | `ChangePresetNamesLocalizationTests`, `MediumDialogsOverlayTests` |
| Tools-08 | Uszkodzony plik konfiguracji -> czytelny błąd, plik nietknięty | H | - | brak |

### Chat

Funkcje: panel czatu społeczności (przełącznik w pasku, zadokowanie w układzie); lista wiadomości z historią i nieprzeczytanymi (dzielnik); wysyłanie z walidacją (długość, heurystyka spamu "wyślij mimo to"); raport i usunięcie własnej wiadomości; regulamin z akceptacją wersji; odświeżenie; stan offline; toast o nowych wiadomościach.

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| Chat-01 | Przełącznik czatu otwiera panel, historia ładuje się, widać dzielnik nieprzeczytanych, otwarcie zeruje licznik | H | PL/EN | `CommunityChatPanelViewModelTests`, `CommunityChatReadStateTests`, `CommunityChatOverlayTests` |
| Chat-02 | Wysłanie wiadomości -> pojawia się na liście jako własna (odznaka), pole czyszczone | H | - | `CommunityChatPanelViewModelTests`, `CommunityChatServiceTests` (Core) |
| Chat-03 | Pusta/za długa wiadomość -> przycisk Wyślij wyłączony lub błąd walidacji | H | - | `CommunityChatMessageValidatorTests` (Core), `CommunityChatPanelViewModelTests` |
| Chat-04 | Heurystyka wykrywa podejrzaną treść -> monit "popraw / wyślij mimo to"; "wyślij mimo to" wysyła | H | - | `CommunityChatHeuristicsTests` (Core), `CommunityChatPanelViewModelTests` |
| Chat-05 | Regulamin: pierwszy raz widoczny, bez akceptacji wysyłanie zablokowane, akceptacja zapisuje wersję, nowsza wersja pyta ponownie | H | - | `CommunityChatPanelViewModelTests`, `ChatRulesMigrationTests` (Core) |
| Chat-06 | "Zgłoś" wiadomość -> potwierdzenie; "Usuń" widoczne tylko dla własnych (lub moderatora) | H | - | `CommunityChatMessageViewModelTests`, `CommunityChatServiceTests` (Core) |
| Chat-07 | Odświeżenie ręczne i okresowe; backend niedostępny -> podpowiedź offline, ponowna próba | H | offline | `CommunityChatPanelViewModelTests`, `CommunityChatServiceHardeningTests` (Core) |
| Chat-08 | Czat zamknięty, przychodzi wiadomość -> toast (zgodnie z polityką) i licznik w tray | H/U | tray | `ChatToastPolicyTests`, `NotificationBadgeRendererTests` |
| Chat-09 | Kotwiczenie czatu (ustawienie) -> panel zadokowany obok listy, bez zakrywania akcji; wąskie okno zmienia układ | H | - | `ChatDockingLayoutTests`, `ChatAnchoringGuardTests` |
| Chat-10 | Emoji w wiadomościach renderują się (obrazki/tekst) | U | - | `CommunityChatEmojiRendererTests` (logika) |
| Chat-11 | Czat na prawdziwym backendzie: wysłanie i odbiór wiadomości testowej z tożsamością anonimową (`AnonymousUserHash`) | U | - | brak (wymaga środowiska testowego, bez spamu produkcji) |

### Roles

Funkcje: zakładka Role: lista modów z rolami, wybór moda -> lista ról (kategoria, typ), wyszukiwanie modów i ról, filtry, szczegóły roli w szufladzie, powrót do listy, "pokaż mod w katalogu", ponów po błędzie ładowania, czyszczenie filtrów, wejście z karty moda ("Role").

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| Roles-01 | Zakładka Role ładuje listę modów z rolami; stan ładowania i pusty | H | PL/EN | `RolesPanelHeadlessTests`, `RolesPanelEmptyStateTests` |
| Roles-02 | Wybór moda -> role z ikonami, filtry kategorii i typu zawężają listę, "wyczyść filtry" | H | - | `RolesBrowserTests`, `RolesPanelHeadlessTests` |
| Roles-03 | Wyszukiwanie roli i moda; brak wyników -> komunikat i podpowiedź | H | - | `RolesPanelHeadlessTests` |
| Roles-04 | Kliknięcie roli -> szuflada szczegółów; zamknięcie wraca do listy | H | - | `RolesPanelHeadlessTests` |
| Roles-05 | "Pokaż moda w katalogu" przechodzi do zakładki Katalog z zaznaczonym modem | H | - | `RolesBrowserTests` |
| Roles-06 | Błąd ładowania (offline) -> komunikat + "Ponów" -> po powrocie sieci lista się ładuje | H | offline | `RolesPanelHeadlessTests` (LoadError), `RolesLocalizationTests` |
| Roles-07 | Przycisk "Role" na karcie moda (`ShowModRolesCommand`) otwiera role tego moda | H | - | `ModDetailDrawerHeadlessTests` (przycisk) |
| Roles-08 | Zmiana języka -> nazwy i opisy ról w nowym języku | H | PL/EN | `RolesLocalizationTests` |

### Epic

Funkcje: logowanie do Epic przy starcie trybu Epic (pobranie legendary, okno kodu/URL, weryfikacja sesji); wylogowanie i ponowne logowanie z narzędzi naprawczych; instalacja moda jako nakładka na instalację Epic (izolowana kopia); start przez legendary; przypięcie wersji legendary; w razie odmowy logowania powrót do Steam.

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| Epic-01 | Start w trybie Epic bez sesji -> pobranie legendary -> okno logowania (otwórz przeglądarkę, wklej kod) -> potwierdzenie -> sesja zweryfikowana | U | Epic | `EpicAuthWebViewStatusLocalizationTests` (teksty), `EpicVersionManagerLegendaryFlowTests` (Core) |
| Epic-02 | Logowanie anulowane -> aplikacja proponuje przełączenie na Steam lub zamyka się, bez pętli | U | Epic | brak |
| Epic-03 | Nieprawidłowy kod autoryzacji -> błąd w oknie, można wkleić ponownie | U | Epic | `EpicVersionManagerLegendaryFlowTests` (Core), UI brak |
| Epic-04 | Instalacja moda Epic (nakładka na izolowaną kopię) -> mod uruchamialny | D | Epic | `EpicModInstallerTests`, `IsolatedEpicRepairGuardTests` (Core), `ModInstallTests` |
| Epic-05 | Narzędzia naprawcze: "Wyloguj z Epic" -> sesja usunięta; "Zaloguj do Epic" -> flow z Epic-01 | U | Epic | `RepairOptionsPanelHeadlessTests` (widoczność) |
| Epic-06 | Aktualizacja legendary w tle po starcie w trybie Epic nie nadpisuje ręcznie przypiętej wersji | H | Epic | `LegendaryBackgroundUpdaterTests`, `LegendaryVersionSafetyTests` (Core) |
| Epic-07 | Błąd pobrania gry/modu przez legendary -> `EpicErrorDialog` z logiem i "Kopiuj" | H | Epic | `EpicErrorDialogHeadlessTests` |
| Epic-08 | Dwie operacje legendary naraz -> druga czeka/odmowa (bramka operacji, proces nie zostaje sierotą) | H | Epic | `LegendaryProcessGuard` w Core.Tests (`EpicVersionManagerLegendaryFlowTests`), UI brak |
| Epic-09 | Przełączenie z Epic na Steam w ustawieniach -> instalacje Epic nie są widoczne jako Steam, mody wymagają ponownej instalacji | H | Steam/Epic | brak |

### Steam

Funkcje: przygotowanie czystej Among Us (kopia z biblioteki Steam, pobranie DepotDownloaderem po zalogowaniu, fallback archiwum 7z); logowanie do Steam przez kod QR; test logowania Steam (headless) i naprawa przy problemie; wybór wersji beta Steam dla modów wymagających innej wersji gry; cache vanilli.

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| Steam-01 | Instalacja moda przy istniejącej bibliotece Steam -> kopia vanilli z `steamapps` bez zmiany oryginału | U/D | Steam | `ModManagerSteamInstallPathTests`, `VanillaCacheSafetyTests` (Core) |
| Steam-02 | Wersja gry w bibliotece różna od wymaganej przez mod -> pobranie właściwej vanilli (DepotDownloader) lub fallback 7z | D | Steam | `SteamVanillaProviderFailureModeTests`, `DepotDownloaderRunnerTests` (Core) |
| Steam-03 | Logowanie QR: okno z kodem QR, skan telefonem -> sukces zamyka okno i wznawia pobieranie; "Anuluj"; "Użyj hasła" (`FallbackCommand`) | H/U | Steam | `MediumDialogsOverlayTests` (render), przepływ brak |
| Steam-04 | Wygaśnięcie kodu QR -> odświeżenie lub błąd, bez zawieszenia | H | Steam | brak |
| Steam-05 | Anulowanie pobrania vanilli -> katalog tymczasowy posprzątany, cache nieuszkodzony | H | Steam | `SteamVanillaProviderCancellationTests`, `VanillaCacheStagingTests` (Core) |
| Steam-06 | Test logowania Steam (Naprawa -> "Sprawdź logowanie Steam") -> wynik: zalogowany / brak sesji / nieznana gałąź, toast z akcją, "Otwórz log" | H | Steam | `SteamLoginCheckMessagesTests`, `SteamHeadlessLoginVerifierTests`, `SteamBranchEvaluatorTests` (Core) |
| Steam-07 | Dwa przebiegi testu logowania w jednym procesie -> automatyczny odpala się tylko raz po pierwszej konfiguracji | H | Steam | `SteamLoginCheckMessagesTests` (częściowo) |
| Steam-08 | Mod wymagający bety Steam -> aplikacja informuje o przełączeniu gałęzi/ otwiera Steam (`TryOpenSteamForBeta`) | U | beta, Steam | `SteamAppManifestTests` (Core), UI brak |
| Steam-09 | Brak miejsca/uprawnień przy pobieraniu vanilli -> komunikat o przyczynie, brak częściowych plików | D | Steam | `SteamVanillaProviderFailureModeTests` (Core) |
| Steam-10 | Przełącznik "Preferuj DepotDownloader" zmienia źródło vanilli przy następnej instalacji | H | Steam | brak |

### Storage

Funkcje: kafelek rozmiaru na kartach modów (liczony w tle, cache, odświeżanie po zmianach); okno "Przegląd miejsca" (łączny rozmiar, wolne miejsce na dysku, ścieżka biblioteki, lista kategorii, odśwież/anuluj, bez czyszczenia).

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| Storage-01 | Menu "Przegląd miejsca" -> okno z podsumowaniem, kategorie z rozmiarami, ścieżka biblioteki | H | PL/EN | `StorageOverviewViewModelTests`, `StorageOverviewDialogBindingTests` |
| Storage-02 | "Odśwież" przelicza rozmiary, "Anuluj" przerywa pomiar bez zawieszenia | H | - | `StorageOverviewViewModelTests`, `StorageSizeMeasurementServiceTests` (Core) |
| Storage-03 | Kafelek rozmiaru na karcie instaluje się po instalacji moda i znika po odinstalowaniu | H | - | brak (część w `StorageOverviewViewModelTests`) |
| Storage-04 | Duży katalog z dowiązaniami -> pomiar nie wychodzi poza bibliotekę (granica linków) | H | - | `StorageSizeMeasurementServiceTests` (Core) |
| Storage-05 | Okno nie oferuje usuwania ani czyszczenia (banner "tylko pomiar") | H | - | `StorageOverviewDialogBindingTests` |

### Repair

Funkcje: panel "Napraw grę" (`RepairOptionsPanel`): naprawa czarnego ekranu; naprawa certyfikatów (podwyższone uprawnienia); naprawa regionów; narzędzie firewall (reguły dla modów); test logowania Steam; Epic wyloguj/zaloguj; test środowiska (raport: wersja, AV, certyfikaty, regiony, firewall); ostrzeżenie AV z propozycją wykluczeń.

| ID | Scenariusz | Warstwa | Przełączniki | Pokrycie dziś |
|---|---|---|---|---|
| Repair-01 | Menu "Napraw grę" -> lista opcji zależna od trybu (Steam: test logowania Steam; Epic: wyloguj/zaloguj) | H | Steam/Epic | `RepairOptionsPanelHeadlessTests`, `RepairOptionsPanelBindingTests` |
| Repair-02 | "Napraw czarny ekran" -> potwierdzenie -> zmiana ustawień gry -> komunikat powodzenia/błędu (`ExecuteFixBlackScreenAsync`) | U/D | - | brak |
| Repair-03 | "Napraw certyfikaty" -> zgoda UAC -> `certutil` + import do `LocalMachine\Root` -> komunikat; odmowa UAC -> czytelny błąd, bez zmian | D | - | `ElevatedPowerShellTests` (Core, bez UI), `CertificateRepairErrorMapperTests` |
| Repair-04 | Narzędzie firewall: wybór modów -> utworzenie reguł dla `Among Us.exe` mod -> reguły widoczne w Zaporze; konflikt nazw -> dialog; zgoda UAC | D | - | `FirewallToolPlanTests`, `FirewallRuleServiceTests` (Core), `ModDetailFirewallRulesTests` |
| Repair-05 | Firewall z szuflady moda ("Reguły firewalla") -> okno z wstępnie wybranym modem | H | - | `ModDetailFirewallRulesTests` |
| Repair-06 | "Napraw regiony" -> przywrócenie listy regionów -> komunikat | D | - | brak |
| Repair-07 | "Test środowiska" -> raport z sekcjami (wersja systemu, AV, certyfikaty, firewall, regiony) i propozycjami napraw; zamknięcie raportu z AV zapisuje potwierdzenie | H/U | - | `EnvironmentCheckPresentationTests`, `EnvironmentCheckFlowTests`, `EnvironmentSelfCheckServiceTests` (Core) |
| Repair-08 | Wykryty antywirus innej firmy -> raport sugeruje wykluczenie folderu modów; po zmianie sygnatury ostrzeżenie wraca | H | - | `EnvironmentCheckFlowTests`, `AntivirusDetectionServiceTests` (Core) |
| Repair-09 | Epic wyloguj/zaloguj z panelu (Epic-05) | U | Epic | `RepairOptionsPanelHeadlessTests` |
| Repair-10 | Każda naprawa nie uruchamia się równolegle z instalacją/aktualizacją (operacja zajęta) | H | - | `OperationGuardWiringTests` (częściowo) |

## Lista priorytetowa (ścieżki krytyczne użytkownika)

1. **FirstRun-01** - pierwszy start na czystym profilu (język, platforma, splash) to brama do wszystkich dalszych funkcji i dziś nie ma żadnego testu z prawdziwym oknem.
2. **Install-01** - zainstalowanie moda z katalogu to główna czynność aplikacji, a istnieje tylko przepływ na atrapie instalatora.
3. **Install-02** - instalacja Steam na prawdziwym API i CDN w prawdziwej aplikacji wykrywa błędy kontraktu, skrótów SHA i układu BepInEx, których atrapa nie złapie.
4. **Launch-01** - uruchomienie moda w prawdziwej grze to jedyny dowód, że instalacja daje działający produkt (dziś tylko ręczny `ModLaunchTests` na vm201).
5. **Install-04** - przerwana instalacja musi zostawić czysty stan i działać ponownie, bo to najczęstszy błąd użytkowników (sieć, AV).
6. **Install-10** - odinstalowanie z blokadą ścieżek chroni katalogi użytkownika przed skasowaniem, więc błąd tu kosztuje utratę danych.
7. **ModUpdate-02** - aktualizacja moda z rollbackiem jest operacją niszczącą, a regresje w niej są kosztowne i trudne do zauważenia.
8. **Modpacks-01** - instalacja zestawu z kodu to główny kanał dystrybucji między graczami (Discord, deep link).
9. **Modpacks-12** - deep link do uruchomionej aplikacji (mutex, IPC, podgląd) działa tylko w prawdziwym procesie i nie ma testu UI.
10. **PackInstance-05** - naprawa niezgodności wersji gry z zestawem łączy instalator, sieć i weryfikację, a błędny "sukces" zostawia niegrywalną instancję.
11. **Settings-13** - reset fabryczny kasuje dane i restartuje proces, więc można go sprawdzić tylko na vm202 z migawką.
12. **AppUpdate-09** - upgrade z 3.x instalatorem nad istniejącą instalacją chroni dane istniejących użytkowników (migracja 18 -> 24) i wymaga D.
13. **AppUpdate-02** - aktualizacja samej aplikacji przez Velopack jest jedyną drogą dostarczania poprawek i błąd tu uniemożliwia naprawę czegokolwiek.
14. **Dll-03** - instalacja i podmiana DLL (SHA, zachowanie starego pliku przy błędzie) wpływa na każdy mod z dodatkami i na zestawy.
15. **Settings-06** - zmiana trybu Steam/Epic wymaga restartu i zmienia całą ścieżkę instalacji, więc błąd tu rozjeżdża konfigurację użytkownika.

## Wstępne uwagi do przydziału warstw

- H wystarcza dla logiki widoków i przepływów na atrapach (większość Install, ModUpdate, Modpacks, PackInstance, Chat, Roles, Dll, Tools); nowe H warto dodać najpierw tam, gdzie pokrycie to "brak" i warstwa to H (m.in. Catalog-08, Catalog-14, Install-08, Install-09, ModUpdate-08, Dll-07, Tools-04, Tools-05, Steam-10, Shell-04, Shell-06).
- U potrzebne dla: pierwszego startu, tray, schowka, systemowych wyborów plików/folderów, skrótów .lnk, deep linków, logowania OAuth w przeglądarce i uruchamiania gry.
- D potrzebne dla: wszystkiego z UAC/firewallem/certyfikatami, resetu fabrycznego z restartem, Velopack (instalacja, aktualizacja, odinstalowanie), upgrade'u z 3.x, niskiego miejsca na dysku i ubicia procesu w trakcie operacji.
