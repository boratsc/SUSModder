using SUSModder.Core.Storage;
using System.Threading.Tasks;
using FluentIcons.Common;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    /// <summary>
    /// E6 / makieta 12: ikona danger + pytanie + zdanie konsekwencji, DANGER „Usuń mod” + outlined „Anuluj”.
    /// Rozmiar katalogu moda jako drugorzędny wiersz (liczony w tle). Wzór cienkiego okna na ModalDialog (SUS-50).
    /// </summary>
    public class UninstallConfirmDialog : ModalDialog
    {
        public bool Result => ResultValue is true;

        public UninstallConfirmDialog() : this(string.Empty, string.Empty)
        {
        }

        public UninstallConfirmDialog(string modName, string installPath)
        {
            var loc = App.GetService<ILocalizationService>();
            Width = 480;
            Height = 340;
            Build(new ModalDialogOptions
            {
                WindowTitle = loc.Get("Dialogs.Uninstall.Title"),
                Icon = Symbol.Delete,
                Tone = ModalDialogTone.Danger,
                Title = loc.GetFormatted("Dialogs.Uninstall.MessageWithName", modName),
                Message = loc.Get("Dialogs.Confirm.DeleteMessage"),
                InfoLoader = () => Task.FromResult(DirectorySize.Measure(new[] { installPath }) is { Count: > 0 } size
                    ? loc.GetFormatted("Dialogs.Uninstall.SizeInfo", StorageSizeFormatter.Format(size.Bytes))
                    : null),
                Buttons = new[]
                {
                    new ModalDialogButton("ConfirmButton", loc.Get("Dialogs.Uninstall.ConfirmButton"), ModalButtonRole.Danger) { Result = true, ShakeIntensity = 8 },
                    new ModalDialogButton("CancelButton", loc.Get("Dialogs.Uninstall.CancelButton"), ModalButtonRole.Secondary) { Result = false, IsCancel = true }
                }
            });
        }
    }
}
