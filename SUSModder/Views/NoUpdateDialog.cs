using Avalonia;
using Avalonia.Media;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    /// <summary>E6: stan sukcesu (zielona ikona ✓) + tytuł + zdanie; bieżąca wersja pod „Szczegóły”; GOLD OK (Enter i Escape).</summary>
    public class NoUpdateDialog : ModalDialog
    {
        public NoUpdateDialog() : this("-")
        {
        }

        public NoUpdateDialog(string currentVersion)
        {
            var loc = App.GetService<ILocalizationService>();
            var version = CreateText(currentVersion, 13, "AccentBrush", FontWeight.SemiBold, "CurrentVersionText");
            var versionRow = CreateValueGrid((loc.Get("Updates.CurrentVersion"), version));
            versionRow.Margin = new Thickness(0, 8, 0, 0);

            Width = 500;
            Height = 340;
            Build(new ModalDialogOptions
            {
                WindowTitle = loc.Get("Updates.UpdateAvailable"),
                Icon = "✓",
                Tone = ModalDialogTone.Success,
                Title = loc.Get("Updates.UpToDate"),
                Message = loc.Get("Updates.NoUpdatesMessage"),
                Details = versionRow,
                Buttons = new[]
                {
                    new ModalDialogButton("OkButton", loc.Get("UI.Buttons.OK"), ModalButtonRole.Primary) { IsDefault = true, IsCancel = true }
                }
            });
        }
    }
}
