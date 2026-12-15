using FluentIcons.Common;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    /// <summary>
    /// Dialog wyświetlany gdy weryfikacja logowania do Epic Games nie powiodła się (ModalDialog, SUS-50).
    /// ShowDialog&lt;string&gt;: "login", "steam", "close" (także Escape); null = okno zamknięte bez wyboru.
    /// </summary>
    public class EpicLoginRequiredDialog : ModalDialog
    {
        public EpicLoginRequiredDialog()
        {
            var loc = App.GetService<ILocalizationService>();
            Width = 560;
            Height = 360;
            Build(new ModalDialogOptions
            {
                WindowTitle = loc.Get("Dialogs.EpicLoginRequired.Title"),
                Icon = Symbol.Warning,
                Tone = ModalDialogTone.Danger,
                Title = loc.Get("Dialogs.EpicLoginRequired.Header"),
                Message = loc.Get("Dialogs.EpicLoginRequired.Message"),
                MessageMaxWidth = 460,
                Buttons = new[]
                {
                    new ModalDialogButton("LoginButton", loc.Get("Dialogs.EpicLoginRequired.LoginButton"), ModalButtonRole.Primary) { Result = "login" },
                    new ModalDialogButton("SwitchToSteamButton", loc.Get("Dialogs.EpicLoginRequired.SwitchToSteamButton"), ModalButtonRole.Secondary) { Result = "steam" },
                    new ModalDialogButton("CloseButton", loc.Get("Dialogs.EpicLoginRequired.CloseButton"), ModalButtonRole.Secondary) { Result = "close", IsCancel = true }
                }
            });
        }
    }
}
