using System;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FluentIcons.Common;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    /// <summary>
    /// Ogólny monit o tekst (wielowierszowe pole + OK/Anuluj) na ModalDialog (SUS-50).
    /// Wynik: <see cref="DialogResult"/> (true = OK) i <see cref="InputText"/>. Enter w polu dodaje wiersz.
    /// </summary>
    public class PromptDialog : ModalDialog
    {
        private readonly TextBox _input;

        public PromptDialog() : this(string.Empty, string.Empty)
        {
        }

        public PromptDialog(string title, string message, string defaultValue = "")
        {
            var loc = App.GetService<ILocalizationService>();
            DialogTitle = title;
            Message = message;

            _input = new TextBox
            {
                Name = "InputTextBox",
                Text = defaultValue,
                PlaceholderText = loc.Get("Dialogs.Prompt.Placeholder"),
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                Height = 130,
                VerticalContentAlignment = VerticalAlignment.Top,
                FontFamily = new FontFamily("Consolas, Courier New, monospace")
            };

            Width = 540;
            Height = 480;
            Build(new ModalDialogOptions
            {
                WindowTitle = title,
                Icon = Symbol.Edit,
                Title = title,
                Message = message,
                MessageMaxWidth = 460,
                Body = _input,
                ContentMaxHeight = 280,
                Buttons = new[]
                {
                    new ModalDialogButton("OkButton", loc.Get("UI.Buttons.OK"), ModalButtonRole.Primary) { Result = true, IsDefault = true },
                    new ModalDialogButton("CancelButton", loc.Get("UI.Buttons.Cancel"), ModalButtonRole.Secondary) { Result = false, IsCancel = true }
                }
            });
        }

        public string DialogTitle { get; }

        public string Message { get; }

        /// <summary>Tekst z pola (też przed zamknięciem okna).</summary>
        public string InputText
        {
            get => _input.Text ?? "";
            set => _input.Text = value;
        }

        public bool DialogResult => ResultValue is true;

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            _input.Focus();
        }
    }
}
