using FluentIcons.Common;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    /// <summary>
    /// Ogólne potwierdzenie (tytuł + zdanie + Tak/Nie) na ModalDialog (SUS-50). Semantykę akcji zna wywołujący
    /// (<see cref="OkButtonText"/>, <see cref="CancelButtonText"/>). Zamknięcie krzyżykiem = false.
    /// </summary>
    public class ConfirmDialog : ModalDialog
    {
        public bool Result => ResultValue is true;

        public ConfirmDialog() : this(string.Empty, string.Empty)
        {
        }

        public ConfirmDialog(string title, string message)
        {
            var loc = App.GetService<ILocalizationService>();
            Width = 420;
            Height = 320;
            Build(new ModalDialogOptions
            {
                WindowTitle = title,
                Icon = Symbol.QuestionCircle,
                Title = title,
                Message = message,
                ContentMaxHeight = 130,
                Buttons = new[]
                {
                    new ModalDialogButton("YesButton", loc.Get("UI.Buttons.Yes"), ModalButtonRole.Primary) { Result = true, IsDefault = true },
                    new ModalDialogButton("NoButton", loc.Get("UI.Buttons.No"), ModalButtonRole.Secondary) { Result = false, IsCancel = true }
                }
            });
        }

        public string OkButtonText
        {
            get => GetButton("YesButton").Content?.ToString() ?? "";
            set => GetButton("YesButton").Content = value;
        }

        public string CancelButtonText
        {
            get => GetButton("NoButton").Content?.ToString() ?? "";
            set => GetButton("NoButton").Content = value;
        }
    }
}
