using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reactive;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ReactiveUI;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Services;
using SUSModder.Core.Utilities;
using SUSModder.Core.Services.Localization;
using SUSModder.Views;
using SUSModder.ViewModels.Helpers;

namespace SUSModder.ViewModels
{
    /// <summary>
    /// Partial class zawierający akcje zewnętrzne: donacje, Discord, SUStats, lobby settings, fix black screen, shortcuts
    /// </summary>
    public partial class MainWindowViewModel
    {
        #region External Links & Windows

        private async void ShowSUStatsConfig()
        {
            try
            {
                IsPaneOpen = false;
                // Zamknij inne panele i pokaż panel SUStats Config
                IsInfoPanelVisible = false;
                IsAdditionalActionsVisible = false;
                IsDllModificationsVisible = false;
                IsAppSettingsVisible = false;
                IsRepairOptionsVisible = false;
                CloseDllSelectionModal();
                IsSUStatsConfigVisible = true;
                SelectedMod = null; // Zamknij panel wybranego moda
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error opening SUStats config panel: {ex.Message}");
                await ShowErrorDialogAsync(
                    _localizationService.GetFormatted("SUStatsConfig.OpenFailed", ex.Message),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
        }

        #endregion

        #region Game Settings & Tools

        private async Task ExecuteFixBlackScreenAsync()
        {
            try
            {
                IsPaneOpen = false;

                string platform = DeterminePlatform().ToLower();
                IsRepairSteamPlatform = platform == "steam";

                IsInfoPanelVisible = false;
                IsAdditionalActionsVisible = false;
                IsDllModificationsVisible = false;
                IsSUStatsConfigVisible = false;
                IsAppSettingsVisible = false;
                IsDllInstallDialogVisible = false;
                IsRepairOptionsVisible = true;
                CloseDllSelectionModal();
                SelectedMod = null;

                await Task.CompletedTask;
            }
            catch (Exception ex)
            {
                // Dialog błędu na UI thread
                await ShowErrorDialogAsync(
                    string.Format(_localizationService.Get("UI.Repair.Error"), ex.Message),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
        }

        private async Task ExecuteRepairOptionFromModalAsync(string optionKey)
        {
            if (!Enum.TryParse<RepairOption>(optionKey, ignoreCase: true, out var selectedOption))
            {
                return;
            }

            try
            {
                IsRepairOptionsVisible = false;
                await ExecuteRepairOptionAsync(selectedOption);
            }
            catch (Exception ex)
            {
                await ShowErrorDialogAsync(
                    string.Format(_localizationService.Get("UI.Repair.Error"), ex.Message),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
        }

        private async Task ExecuteRepairOptionAsync(RepairOption selectedOption)
        {
            switch (selectedOption)
            {
                case RepairOption.BlackScreen:
                    var confirmResult = await ShowConfirmDialogAsync(
                        _localizationService.Get("UI.Repair.BlackScreen.ConfirmMessage"),
                        _localizationService.Get("Dialogs.Confirm.Title"));

                    if (!confirmResult)
                    {
                        return;
                    }

                    await Task.Run(() => FixBlackScreen.ExecuteFixCore());

                    await ShowMessageAsync(
                        _localizationService.Get("Dialogs.Success.Title"),
                        _localizationService.Get("UI.Repair.BlackScreen.Success"));
                    break;

                case RepairOption.Certificates:
                    if (OperatingSystem.IsWindows())
                    {
                        await ExecuteFixCertificatesAsync();
                    }
                    else
                    {
                        await ShowMessageAsync(
                            _localizationService.Get("Dialogs.Info.Title"),
                            "This feature is only available on Windows.");
                    }
                    break;

                case RepairOption.Regions:
                    await ExecuteFixRegionsAsync();
                    break;

                case RepairOption.Firewall:
                    if (OperatingSystem.IsWindows())
                    {
                        await ExecuteFixFirewallAsync();
                    }
                    else
                    {
                        await ShowMessageAsync(
                            _localizationService.Get("Dialogs.Info.Title"),
                            "This feature is only available on Windows.");
                    }
                    break;

                case RepairOption.SteamLoginCheck:
                    await ExecuteSteamLoginCheckRepairAsync();
                    break;

                case RepairOption.EpicLogout:
                    await ExecuteEpicLogoutAsync();
                    break;

                case RepairOption.EpicLogin:
                    await ExecuteEpicLoginAsync();
                    break;

                case RepairOption.EnvironmentCheck:
                    await ShowEnvironmentCheckReportAsync();
                    break;

                case RepairOption.None:
                default:
                    break;
            }
        }

        private async Task ExecuteEpicLogoutAsync()
        {
            try
            {
                // Potwierdzenie przed wylogowaniem
                var confirmResult = await ShowConfirmDialogAsync(
                    _localizationService.Get("UI.Repair.EpicAuth.LogoutConfirm"),
                    _localizationService.Get("Dialogs.Confirm.Title"));

                if (!confirmResult)
                    return;

                // Utwórz instancję EpicVersionManager
                var diagnosticsOutput = new UIDiagnosticsOutput((message) =>
                {
                    System.Diagnostics.Debug.WriteLine($"[EpicAuth] {message}");
                });
                
                var epicManager = new SUSModder.Core.GameIntegration.EpicVersionManager(
                    diagnosticsOutput,
                    new EpicUserInteractionAdapter(_userInteractionService)
                );

                var result = await epicManager.LogoutAsync();

                if (result)
                {
                    await ShowMessageAsync(
                        _localizationService.Get("Dialogs.Success.Title"),
                        _localizationService.Get("UI.Repair.EpicAuth.LogoutSuccess"));
                }
                else
                {
                    await ShowErrorDialogAsync(
                        _localizationService.Get("UI.Repair.EpicAuth.LogoutError"),
                        _localizationService.Get("Dialogs.Error.Title"));
                }
            }
            catch (Exception ex)
            {
                await ShowErrorDialogAsync(
                    string.Format(_localizationService.Get("UI.Repair.EpicAuth.Error"), ex.Message),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
        }

        private async Task ExecuteEpicLoginAsync()
        {
            try
            {
                // Utwórz instancję EpicVersionManager
                var diagnosticsOutput = new UIDiagnosticsOutput((message) =>
                {
                    System.Diagnostics.Debug.WriteLine($"[EpicAuth] {message}");
                });
                
                var epicManager = new SUSModder.Core.GameIntegration.EpicVersionManager(
                    diagnosticsOutput,
                    new EpicUserInteractionAdapter(_userInteractionService)
                );

                var result = await epicManager.LoginAsync();

                if (result)
                {
                    await ShowMessageAsync(
                        _localizationService.Get("Dialogs.Success.Title"),
                        _localizationService.Get("UI.Repair.EpicAuth.LoginSuccess"));
                }
                else
                {
                    // Użytkownik anulował lub wystąpił błąd - obsługa jest już w EpicVersionManager
                }
            }
            catch (Exception ex)
            {
                await ShowErrorDialogAsync(
                    string.Format(_localizationService.Get("UI.Repair.EpicAuth.Error"), ex.Message),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        private async Task ExecuteFixCertificatesAsync()
        {
            string tempSstFile = Path.Combine(Path.GetTempPath(), "roots.sst");

            try
            {
                // Potwierdzenie dla naprawy certyfikatów
                var confirmResult = await ShowConfirmDialogAsync(
                    _localizationService.Get("UI.Repair.Certificates.ConfirmMessage"),
                    _localizationService.Get("Dialogs.Confirm.Title"));

                if (!confirmResult)
                    return;

                System.Diagnostics.Debug.WriteLine("[FixCertificates] Rozpoczynam naprawę certyfikatów...");

                // Krok 1: Generowanie pliku SST z certyfikatami Windows Update (certutil.exe)
                System.Diagnostics.Debug.WriteLine("[FixCertificates] Krok 1: Generowanie pliku SST...");
                
                var certutilProcess = new ProcessStartInfo
                {
                    // Bez cmd /c: '%' w ścieżce TEMP rozwinąłby się w cmd (SUS-57).
                    FileName = "certutil.exe",
                    Arguments = $"-generateSSTFromWU \"{tempSstFile}\"",
                    UseShellExecute = true,
                    Verb = "runas", // Wymaga uprawnień administratora
                    CreateNoWindow = true
                };

                using (var process = Process.Start(certutilProcess))
                {
                    if (process == null)
                    {
                        throw new InvalidOperationException(_localizationService.Get("UI.Repair.Certificates.ProcessError"));
                    }
                    await Task.Run(() => process.WaitForExit());

                    if (process.ExitCode != 0)
                    {
                        throw new InvalidOperationException(
                            FormatCertutilFailureMessage(process.ExitCode));
                    }
                }

                // Sprawdź czy plik SST został utworzony
                if (!File.Exists(tempSstFile))
                {
                    throw new FileNotFoundException(_localizationService.Get("UI.Repair.Certificates.SstNotFound"));
                }

                System.Diagnostics.Debug.WriteLine("[FixCertificates] Krok 2: Importowanie certyfikatów do magazynu...");

                // Krok 2: Import certyfikatów do magazynu LocalMachine\Root (PowerShell)
                // -LiteralPath + escapowany literał: '[' to wildcard dla -Path, apostrof zamknąłby literał.
                string psScript = $@"
                    $sstStore = Get-ChildItem -LiteralPath '{FileSystemUtilities.EscapePowerShellSingleQuoted(tempSstFile)}'
                    $sstStore | Import-Certificate -CertStoreLocation Cert:\LocalMachine\Root
                ";

                var psProcess = new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = FileSystemUtilities.BuildPowerShellEncodedArguments(psScript),
                    UseShellExecute = true,
                    Verb = "runas", // Wymaga uprawnień administratora
                    CreateNoWindow = true
                };

                using (var process = Process.Start(psProcess))
                {
                    if (process == null)
                    {
                        throw new InvalidOperationException(_localizationService.Get("UI.Repair.Certificates.ProcessError"));
                    }
                    await Task.Run(() => process.WaitForExit());

                    if (process.ExitCode != 0)
                    {
                        var importError = CertificateRepairErrorMapper.Classify(process.ExitCode);
                        throw new InvalidOperationException(
                            string.Format(
                                _localizationService.Get("UI.Repair.Certificates.ImportError"),
                                $"{importError.HexCode} ({importError.ExitCode})"));
                    }
                }

                System.Diagnostics.Debug.WriteLine("[FixCertificates] Naprawa certyfikatów zakończona pomyślnie.");

                // Dialog sukcesu
                await ShowMessageAsync(
                    _localizationService.Get("Dialogs.Success.Title"),
                    _localizationService.Get("UI.Repair.Certificates.Success"));
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                // Użytkownik anulował UAC prompt
                System.Diagnostics.Debug.WriteLine("[FixCertificates] Użytkownik anulował prompt UAC.");
                await ShowMessageAsync(
                    _localizationService.Get("Dialogs.Info.Title"),
                    _localizationService.Get("UI.Repair.Cancelled"));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[FixCertificates] Błąd: {ex.Message}");
                await ShowErrorDialogAsync(
                    string.Format(_localizationService.Get("UI.Repair.Certificates.Error"), ex.Message),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
            finally
            {
                // Posprzątaj plik tymczasowy
                try
                {
                    if (File.Exists(tempSstFile))
                    {
                        File.Delete(tempSstFile);
                        System.Diagnostics.Debug.WriteLine("[FixCertificates] Usunięto plik tymczasowy SST.");
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[FixCertificates] Nie udało się usunąć pliku tymczasowego: {ex.Message}");
                }
            }
        }

        private string FormatCertutilFailureMessage(int exitCode)
        {
            var classified = CertificateRepairErrorMapper.Classify(exitCode);
            var detailKey = CertificateRepairErrorMapper.GetDetailLocalizationKey(classified.Kind);
            var detail = _localizationService.Get(detailKey);

            if (string.IsNullOrWhiteSpace(detail) || detail == detailKey)
                detail = _localizationService.Get("UI.Repair.Certificates.Errors.Unknown");

            return string.Format(
                _localizationService.Get("UI.Repair.Certificates.CertutilError"),
                detail,
                classified.HexCode,
                classified.TechnicalName);
        }

        private async Task ExecuteFixRegionsAsync()
        {
            try
            {
                // Potwierdzenie dla naprawy regionów
                var confirmResult = await ShowConfirmDialogAsync(
                    _localizationService.Get("UI.Repair.Regions.ConfirmMessage"),
                    _localizationService.Get("Dialogs.Confirm.Title"));

                if (!confirmResult)
                    return;

                string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                string regionInfoPath = Path.Combine(userProfile, @"AppData\LocalLow\Innersloth\Among Us\regionInfo.json");

                System.Diagnostics.Debug.WriteLine($"[FixRegions] Próba usunięcia pliku: {regionInfoPath}");

                if (File.Exists(regionInfoPath))
                {
                    await Task.Run(() => File.Delete(regionInfoPath));
                    System.Diagnostics.Debug.WriteLine("[FixRegions] Plik regionInfo.json został usunięty.");

                    await ShowMessageAsync(
                        _localizationService.Get("Dialogs.Success.Title"),
                        _localizationService.Get("UI.Repair.Regions.Success"));
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine("[FixRegions] Plik regionInfo.json nie istnieje.");
                    await ShowMessageAsync(
                        _localizationService.Get("Dialogs.Info.Title"),
                        _localizationService.Get("UI.Repair.Regions.NotFound"));
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[FixRegions] Błąd: {ex.Message}");
                await ShowErrorDialogAsync(
                    string.Format(_localizationService.Get("UI.Repair.Error"), ex.Message),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        private Task ExecuteFixFirewallAsync() => ExecuteFixFirewallAsync(preselected: null);

        /// <summary>
        /// Preselekcja (menu „Więcej" karty moda) pomija dialog wyboru; walidacja, potwierdzenie,
        /// ownership pre-check, elewacja i sprzątanie identyczne jak przy wyborze z dialogu.
        /// </summary>
        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        private async Task ExecuteFixFirewallAsync(FirewallModItem? preselected)
        {
            string? scriptPath = null;
            string? outPath = null;
            try
            {
                var selected = preselected;
                if (selected == null)
                {
                    // Kandydaci: vanilla bieżącego trybu + zainstalowane mody full.
                    var settings = _userSettingsService.LoadUserSettings();
                    var mode = DeterminePlatform();
                    string? steamVanillaDir = null;
                    if (!string.Equals(mode, "epic", StringComparison.OrdinalIgnoreCase))
                    {
                        steamVanillaDir = AmongUsPathDiscovery.IsValidInstallDirectory(settings.VanillaInstallPath)
                            ? settings.VanillaInstallPath
                            : GameLocator.TryFindSteamPath();
                    }

                    var candidates = FirewallToolPlan.BuildCandidates(
                        mode,
                        steamVanillaDir,
                        PathSettings.ModsInstallPath,
                        Mods.Where(m => !string.IsNullOrEmpty(m.InstallPath) && m.ModType == "full")
                            .Select(m => (m.Name, m.InstallPath)),
                        _localizationService.Get("UI.Repair.Firewall.VanillaEntry"),
                        File.Exists);

                    if (candidates.Count == 0)
                    {
                        await ShowMessageAsync(
                            _localizationService.Get("Dialogs.Info.Title"),
                            _localizationService.Get("UI.Repair.Firewall.NoModsInstalled"));
                        return;
                    }

                    // Pokaż dialog wyboru (jawny wybór + potwierdzenie zostają).
                    var dialog = new FirewallModSelectionDialog(candidates);
                    var mainWindow = Services.Desktop.GetMainWindow();

                    if (mainWindow != null)
                    {
                        await dialog.ShowDialog(mainWindow);
                    }
                    else
                    {
                        dialog.Show();
                        return;
                    }

                    selected = dialog.SelectedMod;
                    if (selected == null)
                    {
                        return; // Anulowano
                    }
                }

                string targetExePath = selected.ExePath;
                if (!FirewallRuleService.IsValidProgramPath(targetExePath))
                {
                    System.Diagnostics.Debug.WriteLine($"[FixFirewall] Nieprawidłowa ścieżka programu: {targetExePath}");
                    await ShowErrorDialogAsync(
                        _localizationService.Get("UI.Repair.Firewall.InvalidPath"),
                        _localizationService.Get("Dialogs.Error.Title"));
                    return;
                }

                // Steam: exe musi istnieć. Epic: predykcja dopuszczona (IsPredicted).
                if (!selected.IsPredicted && !File.Exists(targetExePath))
                {
                    System.Diagnostics.Debug.WriteLine($"[FixFirewall] Nie znaleziono pliku gry: {targetExePath}");
                    await ShowErrorDialogAsync(
                        _localizationService.Get("UI.Repair.Firewall.ExeNotFound"),
                        _localizationService.Get("Dialogs.Error.Title"));
                    return;
                }

                // Potwierdzenie
                var confirmResult = await ShowConfirmDialogAsync(
                    string.Format(_localizationService.Get("UI.Repair.Firewall.ConfirmMessage"), selected.Name),
                    _localizationService.Get("Dialogs.Confirm.Title"));

                if (!confirmResult)
                    return;

                // Vanilla → "Among Us - Vanilla" (nazwa reguły tworzona przez to narzędzie).
                string ruleBaseName = FirewallRuleService.BuildRuleBaseName(selected.IsVanilla ? "Vanilla" : selected.Name);

                // Ownership pre-check bez elewacji — nie usuwamy cudzych reguł.
                var inboundOutput = await FirewallRuleService.TryShowRuleVerboseAsync(ruleBaseName, "Inbound");
                var outboundOutput = await FirewallRuleService.TryShowRuleVerboseAsync(ruleBaseName, "Outbound");
                var decision = FirewallToolPlan.Decide(inboundOutput, outboundOutput, targetExePath);
                if (decision == FirewallToolDecision.Conflict)
                {
                    System.Diagnostics.Debug.WriteLine($"[FixFirewall] Konflikt nazwy reguły: {ruleBaseName}");
                    await ShowFirewallNameConflictAsync();
                    return;
                }

                // Dane dynamiczne (nazwa, ścieżka) wyłącznie w walidowanym skrypcie;
                // w linii cmd tylko nasze stałe ścieżki tymczasowe. Jedna elewacja.
                var script = FirewallRuleService.BuildNetshScript(
                    new FirewallRuleRequest(ruleBaseName, targetExePath),
                    deleteOwnFirst: decision == FirewallToolDecision.Replace);
                var tempBaseName = Path.Combine(Path.GetTempPath(), "susmodder-firewall-" + Guid.NewGuid().ToString("N"));
                scriptPath = tempBaseName + ".txt";
                outPath = tempBaseName + ".out";
                if (!FileSystemUtilities.IsSafeForCmdQuotedArgument(tempBaseName))
                    throw new InvalidOperationException($"Ścieżka TEMP nie nadaje się do cmd (zawiera % lub \"): {tempBaseName}");
                // Acceptance 2026-11-16 (Win11 26300 PL): netsh -f przyjmuje skrypt wyłącznie jako UTF-8 bez BOM
                // (UTF-16 LE BOM = "command not found", OEM = zniekształcone polskie znaki).
                File.WriteAllText(scriptPath, script, new UTF8Encoding(false));

                System.Diagnostics.Debug.WriteLine($"[FixFirewall] Wykonanie skryptu dla: {targetExePath} (decision={decision})");

                var processInfo = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = $"/c netsh -f \"{scriptPath}\" > \"{outPath}\" 2>&1",
                    UseShellExecute = true,
                    Verb = "runas", // Wymaga uprawnień administratora
                    CreateNoWindow = true
                };

                var process = Process.Start(processInfo);
                if (process == null)
                {
                    await ShowErrorDialogAsync(
                        _localizationService.Get("UI.Repair.Firewall.ProcessError"),
                        _localizationService.Get("Dialogs.Error.Title"));
                    return;
                }

                using (process)
                {
                    await Task.Run(() => process.WaitForExit());
                }

                // Wynik uczciwie z odczytu reguł, nie z kodu wyjścia cmd.
                var outcome = FirewallRuleService.ParseScriptOutput(
                    FirewallToolPlan.ReadOutputFile(outPath), targetExePath);
                var messageKey = FirewallToolPlan.OutcomeMessageKey(outcome);
                if (messageKey == "UI.Repair.Firewall.NameConflict")
                {
                    await ShowFirewallNameConflictAsync();
                    return;
                }

                var titleKey = messageKey == "UI.Repair.Firewall.Success"
                    ? "Dialogs.Success.Title"
                    : "Dialogs.Info.Title";
                await ShowMessageAsync(
                    _localizationService.Get(titleKey),
                    _localizationService.Get(messageKey));
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                // Użytkownik anulował UAC prompt
                System.Diagnostics.Debug.WriteLine("[FixFirewall] Użytkownik anulował prompt UAC.");
                await ShowMessageAsync(
                    _localizationService.Get("Dialogs.Info.Title"),
                    _localizationService.Get("UI.Repair.Cancelled"));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[FixFirewall] Błąd: {ex}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("UI.Repair.Firewall.Error"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
            finally
            {
                foreach (var tempFile in new[] { scriptPath, outPath })
                {
                    if (tempFile == null)
                        continue;
                    try
                    {
                        if (File.Exists(tempFile))
                            File.Delete(tempFile);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[FixFirewall] Nie udało się usunąć pliku tymczasowego: {ex.Message}");
                    }
                }
            }
        }

        /// <summary>
        /// Konflikt nazwy pozwolenia: instrukcja 1-2-3 + jeden przycisk akcji (istniejący wzorzec
        /// ShowConfirmDialogAsync z przyciskami, jak „Otwórz Steam" przy wersji beta).
        /// </summary>
        private async Task ShowFirewallNameConflictAsync()
        {
            var openFirewall = await ShowConfirmDialogAsync(
                _localizationService.Get("UI.Repair.Firewall.NameConflict"),
                _localizationService.Get("Dialogs.Info.Title"),
                _localizationService.Get("UI.Repair.Firewall.NameConflictOpenFirewall"),
                _localizationService.Get("UI.Buttons.Close"));

            if (!openFirewall)
                return;

            try
            {
                Process.Start(new ProcessStartInfo("wf.msc") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[FixFirewall] Nie udało się otworzyć Zapory Windows: {ex.Message}");
                await ShowMessageAsync(
                    _localizationService.Get("Dialogs.Info.Title"),
                    _localizationService.Get("UI.Repair.Firewall.NameConflictOpenError"));
            }
        }

        private ReactiveCommand<ModItem, Unit>? _openModFirewallRulesCommand;

        /// <summary>„Reguły firewalla" w menu „Więcej" karty moda — narzędzie z preselekcją tego moda.</summary>
        public ReactiveCommand<ModItem, Unit> OpenModFirewallRulesCommand =>
            _openModFirewallRulesCommand ??= ReactiveCommand.CreateFromTask<ModItem>(OpenModFirewallRulesAsync);

        private async Task OpenModFirewallRulesAsync(ModItem mod)
        {
            if (!OperatingSystem.IsWindows())
            {
                await ShowMessageAsync(
                    _localizationService.Get("Dialogs.Info.Title"),
                    "This feature is only available on Windows.");
                return;
            }

            // Jednoelementowa lista → ta sama logika ścieżek Steam/Epic co globalne narzędzie.
            // Vanilla pomijamy: pozycja dotyczy modów full (vanilla obsługuje globalne wejście).
            var candidate = FirewallToolPlan.BuildCandidates(
                    DeterminePlatform(),
                    steamVanillaInstallDir: null,
                    PathSettings.ModsInstallPath,
                    new[] { (mod.Name, mod.InstallPath) },
                    vanillaDisplayName: string.Empty,
                    File.Exists)
                .FirstOrDefault(c => !c.IsVanilla);

            if (candidate == null)
            {
                await ShowMessageAsync(
                    _localizationService.Get("Dialogs.Info.Title"),
                    _localizationService.Get("UI.Repair.Firewall.ExeNotFound"));
                return;
            }

            await ExecuteFixFirewallAsync(candidate);
        }

        #endregion

        #region File & Folder Operations

        private void OpenFolder()
        {
            if (SelectedMod?.InstallPath != null && Directory.Exists(SelectedMod.InstallPath))
            {
                if (!Services.Desktop.OpenFolder(SelectedMod.InstallPath))
                {
                    Dispatcher.UIThread.InvokeAsync(async () =>
                    {
                        await ShowErrorDialogAsync(
                            _localizationService.Get("UI.Actions.OpenFolderFailed"),
                            _localizationService.Get("Dialogs.Error.Title"));
                    });
                }
            }
            else
            {
                Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    await ShowErrorDialogAsync(
                        _localizationService.Get("UI.Actions.OpenFolderMissing"),
                        _localizationService.Get("Dialogs.Error.Title"));
                });
            }
        }

        private void OpenVirusTotalReport()
        {
            if (SelectedMod == null)
                return;

            var permalink = SelectedMod.VtPermalink;
            if (string.IsNullOrWhiteSpace(permalink))
            {
                Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    await ShowErrorDialogAsync(
                        _localizationService.Get("SecurityScan.NoReportAvailable"),
                        _localizationService.Get("Dialogs.Error.Title"));
                });
                return;
            }

            if (!Services.Desktop.OpenUrl(permalink, out var openError))
            {
                System.Diagnostics.Debug.WriteLine($"[VT] Nie udało się otworzyć raportu: {openError}");
                Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    await ShowErrorDialogAsync(
                        string.Format(_localizationService.Get("SecurityScan.OpenReportError"), openError ?? string.Empty),
                        _localizationService.Get("Dialogs.Error.Title"));
                });
            }
        }

        private void CreateShortcut()
        {
            if (SelectedMod?.InstallPath != null && Directory.Exists(SelectedMod.InstallPath))
            {
                try
                {
                    // Uwzględnij strukturę Epic (podkatalog AmongUs)
                    string actualModPath = PathSettings.GetActualModPath(SelectedMod.InstallPath);
                    string amongUsExePath = Path.Combine(actualModPath, "Among Us.exe");
                    if (File.Exists(amongUsExePath))
                    {
                        // Sprawdź czy jesteśmy na Windows
                        if (OperatingSystem.IsWindows())
                        {
                            string desktopPath = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                            string shortcutPath = Path.Combine(desktopPath, $"{SelectedMod.Name}.lnk");

                            // Dla workingDirectory używamy actualModPath, aby skrót działał poprawnie
                            CreateWindowsShortcut(amongUsExePath, shortcutPath, actualModPath);
                        }
                        else
                        {
                            // Na innych platformach możesz pokazać komunikat lub zaimplementować inne rozwiązanie
                            System.Diagnostics.Debug.WriteLine("Shortcut creation is only supported on Windows");
                            // Opcjonalnie: pokaż komunikat użytkownikowi
                            _ = ShowMessageAsync(_localizationService.Get("ModOperations.InfoTitle"), _localizationService.Get("MainWindow.Shortcuts.WindowsOnlyMessage"));
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Nie udało się utworzyć skrótu: {ex.Message}");
                }
            }
        }

        [System.Runtime.Versioning.SupportedOSPlatform("windows")]
        private async void CreateWindowsShortcut(string targetPath, string shortcutPath, string workingDirectory)
        {
            try
            {
                Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null)
                {
                    await ShowShortcutCreateFailedAsync();
                    return;
                }

                dynamic? shell = Activator.CreateInstance(shellType);
                if (shell == null)
                {
                    await ShowShortcutCreateFailedAsync();
                    return;
                }

                dynamic shortcut = shell.CreateShortcut(shortcutPath);
                shortcut.TargetPath = targetPath;
                shortcut.WorkingDirectory = workingDirectory;
                shortcut.Description = _localizationService.GetFormatted("MainWindow.Shortcuts.Description", Path.GetFileNameWithoutExtension(targetPath));
                shortcut.Save();

                System.Diagnostics.Debug.WriteLine($"Shortcut created: {shortcutPath}");

                // Dialog sukcesu
                await ShowMessageAsync(_localizationService.Get("ModOperations.SuccessTitle"), _localizationService.GetFormatted("MainWindow.Shortcuts.CreatedMessage", Path.GetFileName(shortcutPath)));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error creating Windows shortcut: {ex.Message}");
                await ShowShortcutCreateFailedAsync();
            }
        }

        private Task ShowShortcutCreateFailedAsync() =>
            ShowErrorDialogAsync(
                _localizationService.Get("MainWindow.Shortcuts.CreateFailed"),
                _localizationService.Get("Dialogs.Error.Title"));

        #endregion
    }
}
