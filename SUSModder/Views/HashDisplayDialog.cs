using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;
using FluentIcons.Common;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    /// <summary>
    /// Hash zapisanej konfiguracji serwera do skopiowania (ModalDialog, SUS-50).
    /// „Kopiuj” (Enter) kopiuje hash do schowka i na 1,5 s zmienia napis, okno zostaje otwarte; „Zamknij” (Escape) zamyka.
    /// </summary>
    public class HashDisplayDialog : ModalDialog
    {
        private readonly ILocalizationService _localizationService;
        private readonly TextBox _hashBox;
        private readonly TextBlock _title;

        public HashDisplayDialog() : this(string.Empty)
        {
        }

        public HashDisplayDialog(string hash)
        {
            _localizationService = App.GetService<ILocalizationService>();

            _hashBox = new TextBox
            {
                Name = "HashTextBox",
                Text = hash,
                IsReadOnly = true,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 16,
                FontWeight = FontWeight.Bold,
                TextAlignment = TextAlignment.Center,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                SelectionForegroundBrush = Brushes.White
            };
            _hashBox.Bind(TextBox.ForegroundProperty, _hashBox.GetResourceObservable("AccentBrush"));
            _hashBox.Bind(TextBox.SelectionBrushProperty, _hashBox.GetResourceObservable("AccentBrush"));

            var hashBorder = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(15), Child = _hashBox };
            hashBorder.Bind(Border.BackgroundProperty, hashBorder.GetResourceObservable("SecondaryBackgroundBrush"));
            hashBorder.Bind(Border.BorderBrushProperty, hashBorder.GetResourceObservable("AccentMutedBrush"));

            var label = CreateText(_localizationService.Get("Tools.HashDisplay.YourCodeLabel"), 14, "TextSecondaryBrush");
            var instruction = CreateText(_localizationService.Get("Tools.HashDisplay.ShareInstruction"), 12, "TextSecondaryBrush");
            instruction.TextWrapping = TextWrapping.Wrap;
            instruction.TextAlignment = TextAlignment.Center;

            Width = 500;
            Height = 440;
            Build(new ModalDialogOptions
            {
                WindowTitle = _localizationService.Get("Tools.HashDisplay.WindowTitle"),
                Icon = Symbol.Checkmark,
                Tone = ModalDialogTone.Success,
                Title = _localizationService.Get("Tools.HashDisplay.SuccessMessage"),
                Body = new StackPanel { Spacing = 10, Children = { label, hashBorder, instruction } },
                Buttons = new[]
                {
                    new ModalDialogButton("CopyButton", _localizationService.Get("Tools.HashDisplay.CopyButton"), ModalButtonRole.Primary) { IsDefault = true, OnClick = _ => CopyAsync() },
                    new ModalDialogButton("CloseButton", _localizationService.Get("Tools.HashDisplay.CloseButton"), ModalButtonRole.Secondary) { IsCancel = true }
                }
            });
            _title = this.FindControl<TextBlock>("TitleText")!;
        }

        public string Hash
        {
            get => _hashBox.Text ?? string.Empty;
            set => _hashBox.Text = value;
        }

        public string Message
        {
            get => _title.Text ?? string.Empty;
            set => _title.Text = value;
        }

        private async Task CopyAsync()
        {
            var button = GetButton("CopyButton");
            // Przycisk, nie dialog: w nakładce dialog nie jest pokazanym oknem, schowek ma okno główne.
            var clipboard = TopLevel.GetTopLevel(button)?.Clipboard;
            if (clipboard == null)
                return;

            await clipboard.SetTextAsync(Hash);

            var originalContent = button.Content;
            button.Content = _localizationService.Get("Tools.HashDisplay.CopiedButton");
            button.IsEnabled = false;

            await Task.Delay(1500);

            button.Content = originalContent;
            button.IsEnabled = true;
        }

        protected override void OnOpened(EventArgs e)
        {
            base.OnOpened(e);
            _hashBox.SelectAll();
            _hashBox.Focus();
        }
    }
}
