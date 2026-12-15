using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    /// <summary>E6: postęp aktualizacji moda/paczki; procent w złotym okręgu i pasek GOLD, bez przycisków.</summary>
    public class UpdateProgressDialog : ModalDialog
    {
        private readonly ILocalizationService _localizationService;
        private readonly TextBlock _modNameText;
        private readonly TextBlock _statusText = new() { Name = "StatusText", Margin = new Thickness(0, 0, 0, 10) };
        private string _modName = string.Empty;
        private string _status = string.Empty;
        private int _progress = 0;

        public UpdateProgressDialog()
        {
            _localizationService = App.GetService<ILocalizationService>();
            _statusText.Classes.Add("modal-message");
            Width = 500;
            Height = 280;
            Build(new ModalDialogOptions
            {
                Animation = ModalDialogAnimation.FadeOnly,
                Title = string.Empty,
                TitleName = "ModNameText",
                TitleMargin = new Thickness(0, 0, 0, 12),
                Body = _statusText,
                ShowProgress = true,
                // Zakładamy, że szerokość kontenera to ~410px (440 - 30 padding)
                ProgressTrackWidth = 410,
                ContentSpacing = 0,
                ContentInGridRows = true,
                PinActionsToBottom = false,
            });
            _modNameText = this.FindControl<TextBlock>("ModNameText")!;
            DataContext = this;
        }

        public UpdateProgressDialog(string modName) : this()
        {
            ModName = modName;
            Title = _localizationService.Get("Dialogs.Progress.WindowTitle");
        }

        public string ModName
        {
            get => _modName;
            set
            {
                _modName = value;
                Dispatcher.UIThread.Post(() =>
                {
                    _modNameText.Text = _localizationService.GetFormatted("Dialogs.Progress.UpdateLabel", value);
                });
            }
        }

        public string Status
        {
            get => _status;
            set
            {
                _status = value;
                Dispatcher.UIThread.Post(() =>
                {
                    _statusText.Text = value;
                });
            }
        }

        public int Progress
        {
            get => _progress;
            set
            {
                _progress = value;
                Dispatcher.UIThread.Post(() => SetProgress(value));
            }
        }

        public void UpdateProgress(int percentage, string status)
        {
            Progress = percentage;
            Status = status;
        }
    }
}
