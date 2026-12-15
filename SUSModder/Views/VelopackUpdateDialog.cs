using SUSModder.Core.Diagnostics;
using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia;
using Avalonia.Layout;
using Avalonia.Media;
using FluentIcons.Common;
using SUSModder.Core.Services;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    public class VelopackUpdateDialog : ModalDialog
    {
        private readonly ILocalizationService _localizationService;
        private VelopackUpdateService? _updateService;
        private VelopackUpdateCheckResult _checkResult;
        private string _currentVersion = string.Empty;
        private string _newVersion = string.Empty;
        private bool _isInitialized;

        // Kontrolki o dawnych nazwach z axaml (FindControl i testy ich używają).
        private readonly TextBlock CurrentVersionText = CreateText("-", 13, "TextPrimaryBrush", FontWeight.SemiBold, nameof(CurrentVersionText));
        private readonly TextBlock NewVersionText = CreateText("-", 13, "AccentBrush", FontWeight.SemiBold, nameof(NewVersionText));
        private readonly StackPanel ProgressPanel = new() { Name = nameof(ProgressPanel), IsVisible = false, Spacing = 8, Margin = new Thickness(0, 8, 0, 0) };
        private readonly TextBlock ProgressText;
        private readonly ProgressBar ProgressBar = new() { Name = nameof(ProgressBar), Height = 6, Minimum = 0, Maximum = 100, Value = 0, CornerRadius = new CornerRadius(3) };
        private readonly Button YesButton;
        private readonly Button NoButton;

        public VelopackUpdateDialog()
        {
            _localizationService = App.GetService<ILocalizationService>();
            var loc = _localizationService;

            ProgressText = CreateText(loc.Get("Updates.DownloadingUpdate"), 12, "TextSecondaryBrush", name: nameof(ProgressText));
            ProgressText.HorizontalAlignment = HorizontalAlignment.Center;
            ProgressBar.Bind(ProgressBar.BackgroundProperty, ProgressBar.GetResourceObservable("SecondaryBackgroundBrush"));
            ProgressBar.Bind(ProgressBar.ForegroundProperty, ProgressBar.GetResourceObservable("AccentBrush"));
            ProgressPanel.Children.Add(ProgressText);
            ProgressPanel.Children.Add(ProgressBar);

            var versions = CreateValueGrid(
                (loc.Get("Updates.CurrentVersion"), CurrentVersionText),
                (loc.Get("Updates.NewVersion"), NewVersionText));
            versions.Margin = new Thickness(0, 8, 0, 0);

            Width = 550;
            Height = 420;
            Build(new ModalDialogOptions
            {
                WindowTitle = loc.Get("Updates.UpdateAvailable"),
                Icon = Symbol.ArrowSync,
                Title = loc.Get("Updates.NewVersionAvailable"),
                Message = loc.Get("Updates.DownloadAndInstallQuestion"),
                MessageMaxWidth = 420,
                // „Szczegóły” i pasek postępu w treści własnej: pasek ma być pod szczegółami.
                Body = new StackPanel { Spacing = 12, Children = { CreateDetails(versions, loc), ProgressPanel } },
                Buttons = new[]
                {
                    new ModalDialogButton(nameof(YesButton), loc.Get("Updates.YesUpdate"), ModalButtonRole.Primary)
                    {
                        IsDefault = true,
                        OnClick = _ => StartUpdateProcessAsync()
                    },
                    new ModalDialogButton(nameof(NoButton), loc.Get("Updates.NoLater"), ModalButtonRole.Secondary) { IsCancel = true }
                }
            });
            YesButton = GetButton(nameof(YesButton));
            NoButton = GetButton(nameof(NoButton));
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
                await ShowErrorAndCloseAsync(_localizationService.Get("Updates.UnexpectedUpdateError"));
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
