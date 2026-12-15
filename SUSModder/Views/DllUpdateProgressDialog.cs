using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    /// <summary>E6: postęp aktualizacji DLL w kolejnych lokalizacjach (mody FULL); procent w okręgu i pasek GOLD.</summary>
    public class DllUpdateProgressDialog : ModalDialog
    {
        private readonly TextBlock _dllModNameText;
        private readonly TextBlock _currentLocationText;
        private readonly TextBlock _statusText = new() { Name = "StatusText", Margin = new Thickness(0, 0, 0, 10) };
        private readonly ILocalizationService _localizationService;

        public DllUpdateProgressDialog()
        {
            _localizationService = App.GetService<ILocalizationService>();

            _currentLocationText = CreateText(null, 14, "AccentBrush", name: "CurrentLocationText");
            _currentLocationText.HorizontalAlignment = HorizontalAlignment.Center;
            _currentLocationText.TextAlignment = TextAlignment.Center;
            _currentLocationText.Margin = new Thickness(0, 0, 0, 10);
            _statusText.Classes.Add("modal-message");
            Grid.SetRow(_statusText, 1);

            Width = 500;
            Height = 330;
            Build(new ModalDialogOptions
            {
                Animation = ModalDialogAnimation.FadeOnly,
                Title = string.Empty,
                TitleName = "DllModNameText",
                TitleMargin = new Thickness(0, 0, 0, 10),
                Body = new Grid { RowDefinitions = new RowDefinitions("Auto,Auto"), Children = { _currentLocationText, _statusText } },
                ShowProgress = true,
                ProgressTrackWidth = 440, // Szerokość paska (500 - 2*30 margin - padding)
                ContentSpacing = 0,
                ContentInGridRows = true,
                PinActionsToBottom = false,
            });
            _dllModNameText = this.FindControl<TextBlock>("DllModNameText")!;
        }

        public DllUpdateProgressDialog(string dllModName) : this()
        {
            _dllModNameText.Text = dllModName;
            this.Title = _localizationService.GetFormatted("DllManager.UpdateProgress.WindowTitle", dllModName);
        }

        public void UpdateProgress(int current, int total, string locationName, string status)
        {
            Dispatcher.UIThread.Post(() =>
            {
                // Oblicz procent
                int percent = total > 0 ? (int)((current / (double)total) * 100) : 0;

                SetProgress(percent);

                _currentLocationText.Text = _localizationService.Get("DllManager.UpdateProgress.LocationPrefix") + locationName;
                _statusText.Text = status;
            });
        }

        public void SetCompleted()
        {
            Dispatcher.UIThread.Post(() =>
            {
                _statusText.Text = _localizationService.Get("DllManager.UpdateProgress.UpdateCompleted");
            });
        }

        public void SetError(string errorMessage)
        {
            Dispatcher.UIThread.Post(() =>
            {
                _statusText.Text = _localizationService.GetFormatted("DllManager.UpdateProgress.UpdateError", errorMessage);
            });
        }
    }
}
