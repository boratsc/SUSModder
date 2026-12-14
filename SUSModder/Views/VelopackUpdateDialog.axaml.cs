using SUSModder.Core.Diagnostics;
using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using SUSModder.Core.Services;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    public partial class VelopackUpdateDialog : Window
    {
        private readonly ILocalizationService _localizationService;
        private VelopackUpdateService? _updateService;
        private VelopackUpdateCheckResult _checkResult;
        private string _currentVersion = string.Empty;
        private string _newVersion = string.Empty;
        private bool _isInitialized;

        public VelopackUpdateDialog()
        {
            _localizationService = App.GetService<ILocalizationService>();
            InitializeComponent();

            CurrentVersionText.Text = "-";
            NewVersionText.Text = "-";
        }

        public VelopackUpdateDialog(string currentVersion, VelopackUpdateCheckResult checkResult, VelopackUpdateService updateService)
            : this()
        {
            _currentVersion = currentVersion;
            _newVersion = checkResult.LatestVersion;
            _updateService = updateService ?? throw new ArgumentNullException(nameof(updateService));
            _checkResult = checkResult;
            _isInitialized = true;

            CurrentVersionText.Text = currentVersion;
            NewVersionText.Text = _newVersion;
        }

        private void NoButton_Click(object? sender, RoutedEventArgs e)
        {
            Close();
        }

        private async void YesButton_Click(object? sender, RoutedEventArgs e)
        {
            await StartUpdateProcessAsync();
        }

        private async Task StartUpdateProcessAsync()
        {
            try
            {
                if (!_isInitialized || _updateService == null)
                {
                    await ShowErrorAndCloseAsync(_localizationService.Get("Updates.MissingDependencies"));
                    return;
                }

                var updateInfo = _checkResult.UpdateInfo;
                if (updateInfo == null)
                {
                    await ShowErrorAndCloseAsync(_localizationService.Get("Updates.MissingUpdateInfo"));
                    return;
                }

                YesButton.IsEnabled = false;
                NoButton.IsEnabled = false;
                ProgressPanel.IsVisible = true;

                var progress = new Progress<int>(percentage =>
                {
                    ProgressBar.Value = percentage;
                    ProgressText.Text = _localizationService.GetFormatted("Updates.DownloadProgress", percentage);
                });

                var downloadResult = await _updateService.DownloadUpdateAsync(updateInfo, progress);
                if (!downloadResult.Success)
                {
                    await ShowErrorAndCloseAsync(_localizationService.GetFormatted("Updates.DownloadFailed", downloadResult.ErrorMessage ?? string.Empty));
                    return;
                }

                ProgressText.Text = _localizationService.Get("Updates.ApplyingUpdate");
                ProgressBar.Value = 100;

                await _updateService.ApplyUpdateAndRestartAsync(updateInfo);

                Environment.Exit(0);
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[VelopackUpdateDialog] {ex}");
                await ShowErrorAndCloseAsync(_localizationService.GetFormatted("Updates.UnexpectedUpdateError", ex.Message));
            }
        }

        private async Task ShowErrorAndCloseAsync(string message)
        {
            var dialog = new MessageDialog(_localizationService.Get("Dialogs.Error.Title"), message);
            await dialog.ShowDialog(this);
            Close();
        }
    }
}
