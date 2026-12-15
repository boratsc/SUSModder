using System;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Microsoft.Extensions.Configuration;
using ReactiveUI;
using SUSModder.Core.Configuration;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Services;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Diagnostics.Launch;
using SUSModder.Core.Utilities;
using SUSModder.Services;
using SUSModder.Views;
using SUSModder.ViewModels.Helpers;

namespace SUSModder.ViewModels
{
    /// <summary>
    /// Partial class zawierający logikę uruchamiania gry
    /// </summary>
    public partial class MainWindowViewModel
    {
        public Task LaunchAsync() => LaunchModItemAsync(SelectedMod);

        /// <summary>
        /// Uruchamia moda o podanym ID (używane przez SystemTrayService do szybkiego uruchamiania).
        /// </summary>
        public async void LaunchModById(int modId)
        {
            // SUS-49 C5: async void z zasobnika; wyjątek (np. odczyt bazy) to dialog, nie zamknięcie aplikacji.
            try
            {
                var configService = new ConfigService();
                var configs = configService.LoadConfig();
                var modConfig = configs.FirstOrDefault(c => c.Id == modId);

                if (modConfig == null)
                    return;

                // Znajdź ModItem pasujący do konfiguracji
                var modItem = Mods?.FirstOrDefault(m =>
                    m.Name == modConfig.ModName && m.ModType == modConfig.ModType);

                if (modItem == null)
                    return;

                SelectedMod = modItem;
                await LaunchModItemAsync(modItem);
            }
            catch (Exception ex)
            {
                HandleCommandError(ex);
            }
        }

        // SUS-49 C5: wcześniej Task z odrzuconym wynikiem gubił wyjątek z prologu (kliknięcie bez reakcji).
        // Create zamiast CreateFromTask: start gry trwa (obserwacja procesu), a CreateFromTask wyłączyłby
        // „Uruchom" na ten czas dla każdego moda, nie tylko uruchamianego.
        private async void Launch()
        {
            try
            {
                await LaunchModItemAsync(SelectedMod);
            }
            catch (Exception ex)
            {
                HandleCommandError(ex);
            }
        }

        private ReactiveCommand<ModItem, Unit>? _quickLaunchCommand;

        /// <summary>
        /// Szybkie uruchomienie z wiersza katalogu — działa na klikniętym modzie,
        /// bez zmieniania zaznaczenia (nie otwiera panelu szczegółów).
        /// </summary>
        public ReactiveCommand<ModItem, Unit> QuickLaunchCommand =>
            _quickLaunchCommand ??= ReportingErrors(ReactiveCommand.CreateFromTask<ModItem>(async mod =>
            {
                if (mod is null || mod.IsInstalling)
                    return;
                await LaunchModItemAsync(mod);
            }));

        internal async Task LaunchModItemAsync(ModItem? modItem)
        {
            // 1) Walidacja wyboru
            if (modItem == null)
            {
                await ShowErrorDialogAsync(
                    _localizationService.Get("GameLaunch.NoModSelected"),
                    _localizationService.Get("Dialogs.Error.Title"));
                return;
            }

            // Pobierz konfigurację wybranego moda
            var configService = new ConfigService();
            var configs = configService.LoadConfig();
            var modConfig = configs.FirstOrDefault(c => c.ModName == modItem.Name);

            if (modConfig == null)
            {
                await ShowErrorDialogAsync(
                    _localizationService.Get("GameLaunch.NoVersionSelected"),
                    _localizationService.Get("Dialogs.Error.Title"));
                return;
            }

            var userSettings = _userSettingsService.LoadUserSettings();
            string mode = userSettings.Mode;

            if (!mode.Equals("epic", StringComparison.OrdinalIgnoreCase) &&
                IsVanillaModConfiguration(modConfig) &&
                !await EnsureSteamAmongUsInstallPathAsync())
            {
                return;
            }

            if (IsVanillaModConfiguration(modConfig))
            {
                modConfig = configService.LoadConfig().FirstOrDefault(c => c.ModName == modItem.Name);
                if (modConfig == null)
                {
                    await ShowErrorDialogAsync(
                        _localizationService.Get("GameLaunch.NoVersionSelected"),
                        _localizationService.Get("Dialogs.Error.Title"));
                    return;
                }
            }

            // Sprawdź czy mod jest zainstalowany
            if (string.IsNullOrEmpty(modConfig.InstallPath))
            {
                await ShowErrorDialogAsync(
                    _localizationService.Get("GameLaunch.ModNotInstalled"),
                    _localizationService.Get("Dialogs.Error.Title"));
                return;
            }

            // Stary błąd instalatora: pliki moda leżą za głęboko, więc gra ich nie zobaczy.
            // Decyzja użytkownika zapada PRZED jakimikolwiek zapisami i startem gry.
            await OldOverlayLayoutCheck.GuardLaunchAsync(
                modConfig.InstallPath,
                modItem.Name,
                _localizationService,
                File.Exists,
                Directory.Exists,
                ConfirmLaunchWithOldModLayoutAsync,
                () => ContinueLaunchAsync(modItem, modConfig, mode));
        }

        /// <summary>
        /// Dalsza część uruchamiania: UI „busy", zapisy SUStats i start gry.
        /// Wołana tylko gdy wolno startować (sprawny układ plików albo zgoda użytkownika).
        /// </summary>
        private async Task ContinueLaunchAsync(ModItem currentSelectedMod, ModConfiguration modConfig, string mode)
        {
            // SUS-49 C2: ta sama rezerwacja co instalacja/aktualizacja/odinstalowanie. Bez niej uruchomienie z
            // zasobnika startowało grę z katalogu w trakcie podmiany, a na końcu gasiło cudzą flagę zajętości.
            // Runner trzyma kartę „busy" (przyciski wyłączone) i zwalnia rezerwację przy każdym wyjściu,
            // także po anulowaniu decyzji SUStats.
            await Operations.RunAsync(new ModItemOperationTarget(currentSelectedMod), new OperationOptions
            {
                OnBusy = () =>
                {
                    ToastService.ShowWarning(_localizationService.Get("ModOperations.ModBusy"));
                    return Task.CompletedTask;
                },
                OnError = _ => ShowErrorDialogAsync(
                    _localizationService.Get("GameLaunch.LaunchError"),
                    _localizationService.Get("Dialogs.Error.Title"))
            }, async () =>
            {
                var statsChoice = await HandleSUStatsChoice(modConfig);

                if (statsChoice == null)
                {
                    // Użytkownik anulował - przerwij uruchamianie (runner zdejmuje stan „busy")
                    return OperationOutcome.Cancelled;
                }

                // Dopiero po decyzji: anulowanie nie może kasować istniejącego ApiSet.ini.
                await RemoveApiSetFileIfExists(modConfig);

                if (statsChoice.Value)
                {
                    // Użytkownik chce statystyk - utwórz plik
                    await CreateApiSetFileIfNeeded(modConfig);
                }
                else
                {
                    // Użytkownik nie chce statystyk - usuń plik i wyczyść wybór
                    await RemoveApiSetFileIfExists(modConfig);
                    ClearSUStatsSelection();
                }

                // 3) Ustalamy tryb uruchomienia
                if (mode.Equals("epic", StringComparison.OrdinalIgnoreCase))
                {
                    await LaunchEpicGameAsync(currentSelectedMod, modConfig);
                }
                else
                {
                    await LaunchSteamGameAsync(currentSelectedMod, modConfig);
                }

                return OperationOutcome.Succeeded;
            });
        }

        /// <summary>
        /// Pytanie wyświetlane przed startem, gdy mod ma stary, błędny układ plików.
        /// Przycisk główny = uruchom grę tak czy inaczej (bez tego moda).
        /// Anulowanie, „Najpierw przeinstaluję" i zamknięcie okna = nic nie startuje.
        /// </summary>
        private Task<bool> ConfirmLaunchWithOldModLayoutAsync(OldOverlayLayoutWarning warning) =>
            ShowConfirmDialogAsync(
                warning.Message,
                warning.Title,
                warning.LaunchWithoutMod,
                warning.ReinstallFirst);

        private async Task LaunchEpicGameAsync(ModItem currentSelectedMod, ModConfiguration modConfig)
        {
            currentSelectedMod.InstallStatusMessage = _localizationService.Get("LaunchDiagnostics.Progress.Starting");
            currentSelectedMod.InstallProgress = 5;

            var diagnosticsOutput = new UIDiagnosticsOutput((message) =>
            {
                AppDiagnostics.Write($"[Launch Epic] {message}");
            });

            var epicUserInteraction = new EpicUserInteractionAdapter(_userInteractionService);
            var epicManager = new EpicVersionManager(diagnosticsOutput, epicUserInteraction);

            epicManager.ResetErrorState();

            var legendaryErrorDetected = false;
            string legendaryErrorContent = string.Empty;

            epicManager.EpicLaunchError += async (modName, logContent) =>
            {
                legendaryErrorDetected = true;
                legendaryErrorContent = logContent;
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    await ShowEpicErrorDialogAsync(currentSelectedMod.Name, logContent);
                });
            };

            epicManager.ProgressChanged += (percentage, message) =>
            {
                Dispatcher.UIThread.InvokeAsync(() =>
                {
                    currentSelectedMod.InstallProgress = percentage;
                    currentSelectedMod.InstallStatusMessage = message;
                });
            };

            epicManager.SpeedChanged += (speed) =>
            {
                Dispatcher.UIThread.InvokeAsync(() =>
                {
                    currentSelectedMod.DownloadSpeed = speed;
                });
            };

            epicManager.LegendaryOutput += (message) =>
            {
                Dispatcher.UIThread.InvokeAsync(() =>
                    AppDiagnostics.Write($"[Legendary] {message}")
                );
            };

            if (string.IsNullOrEmpty(modConfig.InstallPath))
            {
                currentSelectedMod.InstallStatusMessage = _localizationService.Get("GameLaunch.NoInstallPath");
                return;
            }

            string actualModPath = PathSettings.GetActualModPath(modConfig.InstallPath);
            string exePath = Path.Combine(actualModPath, "Among Us.exe");

            var context = new LaunchContext
            {
                ModId = modConfig.Id,
                ModName = modConfig.ModName ?? currentSelectedMod.Name,
                ModType = modConfig.ModType ?? "full",
                PlatformMode = "epic",
                InstallPath = modConfig.InstallPath,
                ExePath = exePath,
                WasRunAsAdmin = false
            };

            currentSelectedMod.InstallProgress = 15;
            currentSelectedMod.InstallStatusMessage = _localizationService.Get("LaunchDiagnostics.Progress.Starting");

            try
            {
                // 1) Najpierw Legendary: auth / import / download / install.
                // 2) Dopiero sygnał GameLaunchStarting → start obserwacji Among Us.exe.
                var launchStarting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                epicManager.GameLaunchStarting += () => launchStarting.TrySetResult();

                var launchTask = epicManager.HandleEpicGameAsync(modConfig);

                var prepareFinished = await Task.WhenAny(launchStarting.Task, launchTask);
                if (prepareFinished == launchTask && !launchStarting.Task.IsCompleted)
                {
                    // Flow zakończył się bez legendary launch (błąd / early return).
                    try
                    {
                        await launchTask;
                    }
                    catch (Exception ex)
                    {
                        AppDiagnostics.Write($"[Launch Epic] Prepare failed: {ex.Message}");
                    }

                    var failed = new LaunchResult
                    {
                        Attempt = new LaunchAttempt
                        {
                            ModId = context.ModId,
                            ModName = context.ModName,
                            ModType = context.ModType,
                            PlatformMode = context.PlatformMode,
                            InstallPath = context.InstallPath,
                            ExePath = context.ExePath,
                            StartedAtUtc = DateTimeOffset.UtcNow
                        },
                        DiagnosisCodes = { DiagnosisCode.ProcessStartFailed },
                        Severity = DiagnosisSeverity.Critical,
                        IsSuccessful = false,
                        TechnicalSummary = legendaryErrorDetected
                            ? "Epic/Legendary launch error detected."
                            : "Epic prepare/install finished without starting the game."
                    };

                    _lastLaunchResult = failed;
                    currentSelectedMod.InstallProgress = 0;
                    currentSelectedMod.InstallStatusMessage = string.Empty;
                    await Dispatcher.UIThread.InvokeAsync(() => ShowLaunchDiagnostics(failed));
                    return;
                }

                // Legendary zaraz odpala grę — teraz dopiero nasłuchujemy procesu.
                currentSelectedMod.InstallProgress = 85;
                currentSelectedMod.InstallStatusMessage =
                    _localizationService.Get("LaunchDiagnostics.Progress.WaitingForGame");

                var supervisor = new EpicLaunchSupervisor();
                var result = await supervisor.ObserveExternalLaunchAsync(
                    context,
                    launchAction: async _ => await launchTask,
                    processAppearTimeout: TimeSpan.FromMinutes(5),
                    observationWindow: TimeSpan.FromSeconds(60),
                    cancellationToken: CancellationToken.None);

                if (legendaryErrorDetected)
                {
                    result.DiagnosisCodes.Add(DiagnosisCode.ProcessStartFailed);
                    result.Severity = DiagnosisSeverity.Critical;
                    result.IsSuccessful = false;
                    if (string.IsNullOrWhiteSpace(result.TechnicalSummary))
                        result.TechnicalSummary = "Epic/Legendary launch error detected.";
                }

                _lastLaunchResult = result;

                // Jak Steam: panel tylko przy realnym problemie (Critical), nie przy samym Warning/Stale.
                if (result.IsSuccessful)
                {
                    currentSelectedMod.InstallProgress = 100;
                    currentSelectedMod.InstallStatusMessage = _localizationService.Get("GameLaunch.GameStarted");
                }
                else
                {
                    currentSelectedMod.InstallProgress = 0;
                    currentSelectedMod.InstallStatusMessage = string.Empty;
                    await Dispatcher.UIThread.InvokeAsync(() => ShowLaunchDiagnostics(result));
                }
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[Launch Epic] Supervisor failed: {ex.Message}");

                var result = new LaunchResult
                {
                    Attempt = new LaunchAttempt
                    {
                        ModId = context.ModId,
                        ModName = context.ModName,
                        ModType = context.ModType,
                        PlatformMode = context.PlatformMode,
                        InstallPath = context.InstallPath,
                        ExePath = context.ExePath
                    },
                    DiagnosisCodes = { DiagnosisCode.ProcessStartFailed },
                    Severity = DiagnosisSeverity.Critical,
                    TechnicalSummary = legendaryErrorDetected
                        ? "Epic/Legendary launch error detected."
                        : ex.Message
                };

                if (legendaryErrorDetected && !string.IsNullOrEmpty(legendaryErrorContent))
                    result.TechnicalSummary = "Epic/Legendary launch error detected.";

                _lastLaunchResult = result;

                currentSelectedMod.InstallProgress = 0;
                currentSelectedMod.InstallStatusMessage = string.Empty;
                await Dispatcher.UIThread.InvokeAsync(() => ShowLaunchDiagnostics(result));
            }
        }

        private async Task LaunchSteamGameAsync(ModItem currentSelectedMod, ModConfiguration modConfig)
        {
            currentSelectedMod.InstallStatusMessage = _localizationService.Get("LaunchDiagnostics.Progress.Starting");
            currentSelectedMod.InstallProgress = 25;

            if (string.IsNullOrEmpty(modConfig.InstallPath))
            {
                currentSelectedMod.InstallStatusMessage = _localizationService.Get("GameLaunch.NoInstallPath");
                return;
            }

            string actualModPath = PathSettings.GetActualModPath(modConfig.InstallPath);
            string exePath = Path.Combine(actualModPath, "Among Us.exe");

            var context = new LaunchContext
            {
                ModId = modConfig.Id,
                ModName = modConfig.ModName ?? currentSelectedMod.Name,
                ModType = modConfig.ModType ?? "full",
                PlatformMode = "steam",
                InstallPath = modConfig.InstallPath,
                ExePath = exePath,
                WasRunAsAdmin = false
            };

            try
            {
                currentSelectedMod.InstallProgress = 50;
                currentSelectedMod.InstallStatusMessage = _localizationService.Get("LaunchDiagnostics.Progress.WaitingForGame");

                var supervisor = new SteamLaunchSupervisor();
                var result = await supervisor.LaunchAndObserveAsync(
                    context,
                    observationWindow: TimeSpan.FromSeconds(60),
                    cancellationToken: CancellationToken.None);

                _lastLaunchResult = result;

                if (result.IsSuccessful)
                {
                    currentSelectedMod.InstallProgress = 100;
                    currentSelectedMod.InstallStatusMessage = _localizationService.Get("GameLaunch.GameStarted");
                }
                else
                {
                    currentSelectedMod.InstallProgress = 0;
                    currentSelectedMod.InstallStatusMessage = string.Empty;

                    await Dispatcher.UIThread.InvokeAsync(() => ShowLaunchDiagnostics(result));
                }
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[Launch Steam] Supervisor failed: {ex.Message}");

                var result = new LaunchResult
                {
                    Attempt = new LaunchAttempt
                    {
                        ModId = context.ModId,
                        ModName = context.ModName,
                        ModType = context.ModType,
                        PlatformMode = context.PlatformMode,
                        InstallPath = context.InstallPath,
                        ExePath = context.ExePath
                    },
                    DiagnosisCodes = { DiagnosisCode.ProcessStartFailed },
                    Severity = DiagnosisSeverity.Critical,
                    TechnicalSummary = ex.Message
                };

                _lastLaunchResult = result;

                currentSelectedMod.InstallProgress = 0;
                currentSelectedMod.InstallStatusMessage = string.Empty;

                await Dispatcher.UIThread.InvokeAsync(() => ShowLaunchDiagnostics(result));
            }
        }

        private async Task ShowEpicErrorDialogAsync(string modName, string logContent)
        {
            try
            {
                var dialog = new EpicErrorDialog(modName, logContent);
                var mainWindow = Services.Desktop.GetMainWindow();

                if (mainWindow != null)
                {
                    await dialog.ShowDialog(mainWindow);
                }
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"Error showing Epic error dialog: {ex.Message}");
                // Fallback - pokaż standardowy dialog błędu
                await ShowErrorDialogAsync(
                    string.Format(_localizationService.Get("GameLaunch.EpicLaunchError"), logContent),
                    _localizationService.Get("GameLaunch.EpicErrorTitle"));
            }
        }

        #region SUStats Integration

        private async Task CreateApiSetFileIfNeeded(ModConfiguration modConfig)
        {
            try
            {
                // Sprawdź czy użytkownik wybrał jakiś serwer SUStats
                if (!SUStatsConfigViewModel.HasSelectedServer)
                {
                    AppDiagnostics.Write("[ApiSet] ⚠️ Brak wybranego serwera SUStats - pomijam tworzenie ApiSet.ini");
                    return;
                }

                // Pobierz dane wybranego serwera
                var serverData = SUStatsConfigViewModel.GetSelectedServerData();
                if (!serverData.HasValue)
                {
                    AppDiagnostics.Write("[ApiSet] ❌ Nie udało się pobrać danych wybranego serwera");
                    return;
                }

                var (id, serverName, token, secret, endpoint) = serverData.Value;
                AppDiagnostics.Write($"[ApiSet] 📊 Tworzenie konfiguracji SUStats dla serwera: {serverName}");

                // Sprawdź czy mod jest zainstalowany
                if (string.IsNullOrEmpty(modConfig.InstallPath))
                {
                    AppDiagnostics.Write("[ApiSet] ❌ Mod nie jest zainstalowany - brak ścieżki instalacji");
                    return;
                }

                if (!Directory.Exists(modConfig.InstallPath))
                {
                    AppDiagnostics.Write($"[ApiSet] ❌ Katalog moda nie istnieje: {modConfig.InstallPath}");
                    return;
                }

                // Uwzględnij strukturę Epic (podkatalog AmongUs) - używamy PathSettings.GetActualModPath
                string actualModPath = PathSettings.GetActualModPath(modConfig.InstallPath);
                
                // Stwórz ścieżkę do BepInEx\plugins
                string bepInExPluginsPath = Path.Combine(actualModPath, "BepInEx", "plugins");
                AppDiagnostics.Write($"[ApiSet] 📁 Ścieżka BepInEx\\plugins: {bepInExPluginsPath}");

                // Sprawdź czy katalog BepInEx\plugins istnieje
                if (!Directory.Exists(bepInExPluginsPath))
                {
                    AppDiagnostics.Write($"[ApiSet] ⚠️ Katalog BepInEx\\plugins nie istnieje: {bepInExPluginsPath}");
                    AppDiagnostics.Write("[ApiSet] 📁 Tworzenie katalogu BepInEx\\plugins...");

                    try
                    {
                        Directory.CreateDirectory(bepInExPluginsPath);
                        AppDiagnostics.Write("[ApiSet] ✅ Katalog BepInEx\\plugins utworzony pomyślnie");
                    }
                    catch (Exception ex)
                    {
                        AppDiagnostics.Write($"[ApiSet] ❌ Nie udało się utworzyć katalogu BepInEx\\plugins: {ex.Message}");
                        return;
                    }
                }

                // Ścieżka do pliku ApiSet.ini
                string apiSetPath = Path.Combine(bepInExPluginsPath, "ApiSet.ini");
                AppDiagnostics.Write($"[ApiSet] 📄 Ścieżka pliku ApiSet.ini: {apiSetPath}");

                // Diagnostics output do logowania
                var diagnosticsOutput = new UIDiagnosticsOutput((message) =>
                {
                    AppDiagnostics.Write($"[ApiSet] {message}");
                });

                // Zapisz plik ApiSet.ini - używamy ApiSetManager z Core
                bool success = await Task.Run(() =>
                    ApiSetManager.SaveApiSetFile(
                        apiSetPath,
                        token,
                        endpoint,
                        secret,
                        diagnosticsOutput
                    )
                );

                if (success)
                {
                    AppDiagnostics.Write($"[ApiSet] ✅ Konfiguracja SUStats zapisana pomyślnie");
                    AppDiagnostics.Write($"[ApiSet] 🎯 Serwer: {serverName}");
                    AppDiagnostics.Write($"[ApiSet] 📍 Lokalizacja: {apiSetPath}");
                }
                else
                {
                    AppDiagnostics.Write($"[ApiSet] ❌ Nie udało się zapisać konfiguracji SUStats");
                }
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[ApiSet] ❌ BŁĄD podczas tworzenia ApiSet.ini: {ex.Message}");
            }
        }

        private async Task RemoveApiSetFileIfExists(ModConfiguration modConfig)
        {
            try
            {
                AppDiagnostics.Write("[ApiSet] 🗑️ Sprawdzanie czy usunąć plik ApiSet.ini...");

                // Sprawdź czy mod jest zainstalowany
                if (string.IsNullOrEmpty(modConfig.InstallPath))
                {
                    AppDiagnostics.Write("[ApiSet] ⚠️ Mod nie jest zainstalowany - brak ścieżki instalacji");
                    return;
                }

                if (!Directory.Exists(modConfig.InstallPath))
                {
                    AppDiagnostics.Write($"[ApiSet] ⚠️ Katalog moda nie istnieje: {modConfig.InstallPath}");
                    return;
                }

                // Uwzględnij strukturę Epic (podkatalog AmongUs)
                string actualModPath = PathSettings.GetActualModPath(modConfig.InstallPath);
                
                // Stwórz ścieżkę do BepInEx\plugins\ApiSet.ini
                string bepInExPluginsPath = Path.Combine(actualModPath, "BepInEx", "plugins");
                string apiSetPath = Path.Combine(bepInExPluginsPath, "ApiSet.ini");

                AppDiagnostics.Write($"[ApiSet] 📄 Sprawdzanie pliku: {apiSetPath}");

                // Diagnostics output do logowania
                var diagnosticsOutput = new UIDiagnosticsOutput((message) =>
                {
                    AppDiagnostics.Write($"[ApiSet] {message}");
                });

                // Usuń plik ApiSet.ini jeśli istnieje - używamy ApiSetManager z Core
                bool success = await Task.Run(() =>
                    ApiSetManager.RemoveApiSetFile(
                        apiSetPath,
                        diagnosticsOutput
                    )
                );

                if (success)
                {
                    AppDiagnostics.Write($"[ApiSet] ✅ Operacja usuwania zakończona pomyślnie");
                }
                else
                {
                    AppDiagnostics.Write($"[ApiSet] ❌ Nie udało się usunąć pliku ApiSet.ini");
                }
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[ApiSet] ❌ BŁĄD podczas usuwania ApiSet.ini: {ex.Message}");
            }
        }

        private async Task<bool?> HandleSUStatsChoice(ModConfiguration modConfig)
        {
            try
            {
                // Sprawdź czy użytkownik wybrał jakiś serwer SUStats
                if (!SUStatsConfigViewModel.HasSelectedServer)
                {
                    AppDiagnostics.Write("[SUStats Choice] ⚠️ Brak wybranego serwera SUStats - pomijam dialog");
                    return true; // Kontynuuj bez statystyk
                }

                // Pobierz dane wybranego serwera
                var serverData = SUStatsConfigViewModel.GetSelectedServerData();
                if (!serverData.HasValue)
                {
                    AppDiagnostics.Write("[SUStats Choice] ❌ Nie udało się pobrać danych serwera");
                    return true; // Kontynuuj bez statystyk
                }

                var (id, serverName, token, secret, endpoint) = serverData.Value;
                AppDiagnostics.Write($"[SUStats Choice] 🤔 Pokazuję dialog wyboru dla serwera: {serverName}");

                // Pokaż dialog wyboru
                var dialog = new SUStatsConfirmDialog(serverName);
                var mainWindow = Services.Desktop.GetMainWindow();

                if (mainWindow != null)
                {
                    await dialog.ShowDialog(mainWindow);

                    if (dialog.DialogResult == true)
                    {
                        if (dialog.UseStats)
                        {
                            AppDiagnostics.Write($"[SUStats Choice] ✅ Użytkownik wybrał: TAK - uruchom z statystykami");
                            return true;
                        }
                        else
                        {
                            AppDiagnostics.Write($"[SUStats Choice] 🗑️ Użytkownik wybrał: NIE - skasuj i uruchom");
                            return false;
                        }
                    }
                    else
                    {
                        AppDiagnostics.Write($"[SUStats Choice] ❌ Użytkownik anulował uruchamianie");
                        return null; // Anulowano
                    }
                }

                return true; // Fallback - kontynuuj
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[SUStats Choice] ❌ BŁĄD podczas obsługi wyboru: {ex.Message}");
                return true; // W przypadku błędu - kontynuuj bez statystyk
            }
        }

        private static bool IsVanillaModConfiguration(ModConfiguration config) =>
            config.ModType.Equals("Vanilla", StringComparison.OrdinalIgnoreCase) ||
            (config.Id == 0 && config.ModName.Equals("AmongUs", StringComparison.OrdinalIgnoreCase));

        private static bool HasAmongUsExeAtInstallPath(string? installPath)
        {
            if (string.IsNullOrWhiteSpace(installPath))
                return false;

            var actualPath = PathSettings.GetActualModPath(installPath);
            return GameLocator.IsValidAmongUsInstallDirectory(actualPath);
        }

        /// <summary>
        /// Po starcie aplikacji (Steam) monituje o ścieżkę Among Us, gdy auto-wykrywanie się nie powiodło.
        /// </summary>
        public Task PromptAmongUsPathOnStartupIfNeededAsync()
        {
            var mode = _userSettingsService.LoadUserSettings().Mode;
            if (string.IsNullOrEmpty(mode) || mode.Equals("epic", StringComparison.OrdinalIgnoreCase))
                return Task.CompletedTask;

            return EnsureSteamAmongUsInstallPathAsync();
        }

        private async Task<bool> EnsureSteamAmongUsInstallPathAsync()
        {
            var configService = new ConfigService();
            var configs = configService.LoadConfig();
            var vanilla = configs.FirstOrDefault(IsVanillaModConfiguration);

            if (vanilla != null && HasAmongUsExeAtInstallPath(vanilla.InstallPath))
                return true;

            var discovered = GameLocator.TryFindSteamPath();
            if (discovered != null)
            {
                await RegisterVanillaPathAndRefreshAsync(discovered);
                return true;
            }

            while (true)
            {
                var dialogResult = await ShowAmongUsNotFoundModalAsync();
                if (dialogResult != AmongUsNotFoundResult.Browse)
                    return false;

                var selectedFile = await ShowSelectFileDialogAsync(
                    "Among Us executable|*.exe",
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));

                if (string.IsNullOrWhiteSpace(selectedFile))
                    continue;

                if (!File.Exists(selectedFile) ||
                    !string.Equals(Path.GetFileName(selectedFile), AmongUsPathDiscovery.GameExeName, StringComparison.OrdinalIgnoreCase))
                {
                    await ShowErrorDialogAsync(
                        _localizationService.Get("Dialogs.AmongUsNotFound.InvalidFileMessage"),
                        _localizationService.Get("Dialogs.AmongUsNotFound.InvalidFileTitle"));
                    continue;
                }

                var installDirectory = Path.GetDirectoryName(selectedFile);
                if (string.IsNullOrWhiteSpace(installDirectory) ||
                    !GameLocator.IsValidAmongUsInstallDirectory(installDirectory))
                {
                    await ShowErrorDialogAsync(
                        _localizationService.Get("Dialogs.AmongUsNotFound.InvalidFileMessage"),
                        _localizationService.Get("Dialogs.AmongUsNotFound.InvalidFileTitle"));
                    continue;
                }

                await RegisterVanillaPathAndRefreshAsync(installDirectory);
                return true;
            }
        }

        private async Task RegisterVanillaPathAndRefreshAsync(string installDirectory)
        {
            var configService = new ConfigService();
            _loadedConfigs = configService.LoadConfig();
            GameLocator.TryRegisterSteamVanillaPath(_loadedConfigs, installDirectory);
            await RefreshModsListAsync(preloadedConfigs: _loadedConfigs);
        }

        private async Task<AmongUsNotFoundResult> ShowAmongUsNotFoundModalAsync()
        {
            if (!Dispatcher.UIThread.CheckAccess())
                return await Dispatcher.UIThread.InvokeAsync(ShowAmongUsNotFoundModalAsync);

            var completionSource = new TaskCompletionSource<AmongUsNotFoundResult>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _amongUsNotFoundCompletionSource = completionSource;

            var vm = new AmongUsNotFoundViewModel(_localizationService);
            vm.CloseRequested += OnAmongUsNotFoundCloseRequested;
            AmongUsNotFoundViewModel = vm;
            IsAmongUsNotFoundVisible = true;

            return await completionSource.Task;
        }

        private void OnAmongUsNotFoundCloseRequested(object? sender, EventArgs e)
        {
            if (sender is AmongUsNotFoundViewModel vm)
                DismissAmongUsNotFoundModal(vm.Result);
        }

        private void DismissAmongUsNotFoundModal(AmongUsNotFoundResult result)
        {
            if (AmongUsNotFoundViewModel != null)
            {
                AmongUsNotFoundViewModel.CloseRequested -= OnAmongUsNotFoundCloseRequested;
                AmongUsNotFoundViewModel = null;
            }

            if (!IsAmongUsNotFoundVisible && _amongUsNotFoundCompletionSource == null)
                return;

            IsAmongUsNotFoundVisible = false;
            _amongUsNotFoundCompletionSource?.TrySetResult(result);
            _amongUsNotFoundCompletionSource = null;
        }

        private void ClearSUStatsSelection()
        {
            try
            {
                AppDiagnostics.Write("[SUStats Choice] 🧹 Czyszczenie wyboru serwera SUStats...");

                // Wyczyść globalny wybór
                SUStatsConfigViewModel.ClearGlobalSelection();

                AppDiagnostics.Write("[SUStats Choice] ✅ Wybór serwera SUStats wyczyszczony");
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[SUStats Choice] ❌ BŁĄD podczas czyszczenia wyboru: {ex.Message}");
            }
        }

        #endregion
    }
}
