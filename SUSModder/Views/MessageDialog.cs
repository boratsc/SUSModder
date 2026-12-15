using FluentIcons.Common;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    /// <summary>Ogólny komunikat (tytuł + zdanie + OK) na ModalDialog (SUS-50). Enter i Escape zamykają okno.</summary>
    public class MessageDialog : ModalDialog
    {
        public MessageDialog() : this(string.Empty, string.Empty)
        {
        }

        public MessageDialog(string title, string message)
        {
            var loc = App.GetService<ILocalizationService>();
            Width = 420;
            Height = 320;
            Build(new ModalDialogOptions
            {
                WindowTitle = title,
                Icon = Symbol.Info,
                Title = title,
                Message = message,
                ContentMaxHeight = 130,
                Buttons = new[]
                {
                    new ModalDialogButton("OkButton", loc.Get("UI.Buttons.OK"), ModalButtonRole.Primary) { IsDefault = true, IsCancel = true }
                }
            });
        }
    }
}
