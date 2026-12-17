using SUSModder.Core.Diagnostics;
using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using ReactiveUI;
using SUSModder.Core.Configuration;
using SUSModder.Core.Utilities;
using SUSModder.Views;

namespace SUSModder.ViewModels
{
    /// <summary>
    /// Partial class zawierający zarządzanie ustawieniami aplikacji i widokami pomocniczymi
    /// </summary>
    public partial class MainWindowViewModel
    {
        private async void ShowAppSettings()
        {
            try
            {
                IsPaneOpen = false;
                // Ustawienia to panel treści obok sidebara (nie modal): zamknij modale narzędziowe i tryb bulk.
                CloseToolModalCore();
                if (IsAnyToolModalOpen)
                    return; // np. kreator paczek z niezapisanymi zmianami odmówił zamknięcia
                IsBulkSelectionMode = false;
                IsAppSettingsVisible = true;
                SelectedMod = null;
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"Error opening app settings panel: {ex.Message}");
                await ShowErrorDialogAsync(
                    _localizationService.Get("Settings.Main.OpenFailed"),
                    _localizationService.Get("Dialogs.Error.Title"));
            }
        }

        private void OnSettingsSaved()
        {
            AppDiagnostics.Write("Settings were saved - refreshing application state");

            Dispatcher.UIThread.InvokeAsync(async () =>
            {
                try
                {
                    // Wymuś przeładowanie ustawień ścieżki
                    PathSettings.RefreshSettings();

                    // Wymuś przeładowanie ustawień deweloperskich
                    DeveloperModeSettings.RefreshSettings();


                    // Przeładuj listę modów
                    await RefreshModsListAsync();
                    this.RaisePropertyChanged(nameof(IsDeveloperMode));

                    AppDiagnostics.Write($"Application refreshed with new settings - ModsInstallPath: {PathSettings.ModsInstallPath}, DeveloperMode: {DeveloperModeSettings.IsEnabled}");
                }
                catch (Exception ex)
                {
                    AppDiagnostics.Write($"Error refreshing after settings change: {ex.Message}");
                }
            });
        }
        
        private async void OnUpdateChannelChanged(string newChannel)
        {
            AppDiagnostics.Write($"Update channel changed to: {newChannel}");

            try
            {
                // Pokaż dialog o konieczności restartu
                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    await ShowMessageAsync(
                        _localizationService.Get("Settings.UpdateChannel.RestartTitle"),
                        _localizationService.Get("Settings.UpdateChannel.RestartMessage")
                    );

                    // Restart aplikacji; przy porażce zostajemy otwarci i informujemy użytkownika
                    if (!Services.Desktop.RestartApp())
                    {
                        await ShowMessageAsync(
                            _localizationService.Get("AppSettings.RestartFailedTitle"),
                            _localizationService.Get("AppSettings.RestartFailedMessage"));
                    }
                });
            }
            catch (Exception ex)
            {
                // async void: wyjątek nie wraca do wołającego, więc go logujemy zamiast zrywać proces
                AppDiagnostics.Write($"Error handling update channel change: {ex}");
            }
        }
        
        public void HandleUpdateChannelChange(string newChannel)
        {
            AppDiagnostics.Write($"[MainWindowVM] Update channel changed to: {newChannel}");
            OnUpdateChannelChanged(newChannel);
        }

        private void ShowAdditionalActions()
        {
            IsPaneOpen = false;
            IsAdditionalActionsVisible = !IsAdditionalActionsVisible;

            if (IsAdditionalActionsVisible)
            {
                IsInfoPanelVisible = false;
                IsDllModificationsVisible = false;
                IsSUStatsConfigVisible = false;
                IsAppSettingsVisible = false;
                IsRepairOptionsVisible = false;
                IsDllInstallDialogVisible = false;
                CloseDllSelectionModal();
                SelectedMod = null;
            }

            this.RaisePropertyChanged(nameof(IsModPanelVisible));
        }

        private void ShowInfo()
        {
            IsPaneOpen = false;
            IsInfoPanelVisible = !IsInfoPanelVisible;

            if (IsInfoPanelVisible)
            {
                IsAdditionalActionsVisible = false;
                IsDllModificationsVisible = false;
                IsSUStatsConfigVisible = false;
                IsAppSettingsVisible = false;
                IsRepairOptionsVisible = false;
                IsDllInstallDialogVisible = false;
                CloseDllSelectionModal();
                SelectedMod = null;
            }

            this.RaisePropertyChanged(nameof(IsModPanelVisible));
        }
    }
}
