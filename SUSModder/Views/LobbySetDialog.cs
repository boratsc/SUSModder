using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FluentIcons.Common;
using SUSModder.Core.Services.Localization;
using SUSModder.Core.Utilities;

namespace SUSModder.Views
{
    /// <summary>
    /// Rozmiar lobby (ModalDialog, SUS-50). OK (Enter) waliduje 4-255 i zapisuje liczbę graczy w plikach gry;
    /// przy błędzie okno zostaje otwarte z komunikatem. Wynik: <see cref="DialogResult"/> i <see cref="PlayerCount"/>.
    /// </summary>
    public class LobbySetDialog : ModalDialog
    {
        private readonly NumericUpDown PlayerCountNumeric;
        private readonly TextBlock ErrorMessage;

        public bool DialogResult { get; private set; } = false;
        public int PlayerCount { get; private set; } = 10;

        public LobbySetDialog()
        {
            var loc = App.GetService<ILocalizationService>();

            PlayerCountNumeric = new NumericUpDown
            {
                Name = "PlayerCountNumeric",
                Minimum = 4,
                Maximum = 255,
                Value = 18,
                Increment = 1,
                FormatString = "F0",
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            PlayerCountNumeric.Bind(NumericUpDown.BackgroundProperty, PlayerCountNumeric.GetResourceObservable("ModCardBackgroundBrush"));
            PlayerCountNumeric.Bind(NumericUpDown.ForegroundProperty, PlayerCountNumeric.GetResourceObservable("TextPrimaryBrush"));

            ErrorMessage = CreateText(null, 12, "DangerBrush", name: "ErrorMessage");
            ErrorMessage.IsVisible = false;
            ErrorMessage.TextWrapping = TextWrapping.Wrap;

            Width = 440;
            Height = 400;
            Build(new ModalDialogOptions
            {
                WindowTitle = loc.Get("Tools.SetLobbySize"),
                Icon = Symbol.People,
                Title = loc.Get("Tools.SetLobbySizeHeader"),
                Message = loc.Get("Tools.SetLobbySizePrompt"),
                Body = new StackPanel { Spacing = 15, Children = { PlayerCountNumeric, ErrorMessage } },
                Buttons = new[]
                {
                    new ModalDialogButton("OkButton", loc.Get("UI.Buttons.OK"), ModalButtonRole.Primary) { IsDefault = true, OnClick = _ => Run(OkButton_Click) },
                    new ModalDialogButton("CancelButton", loc.Get("UI.Buttons.Cancel"), ModalButtonRole.Secondary) { IsCancel = true, OnClick = _ => Run(CancelButton_Click) }
                }
            });
        }

        private static Task Run(System.Action handler)
        {
            handler();
            return Task.CompletedTask;
        }

        private void OkButton_Click()
        {
            var value = PlayerCountNumeric?.Value ?? 10;
            PlayerCount = (int)value;

            // Walidacja
            if (PlayerCount < 4 || PlayerCount > 255)
            {
                ErrorMessage.Text = App.GetService<ILocalizationService>().Get("Tools.SetLobbySizeRangeError");
                ErrorMessage.IsVisible = true;
                return;
            }

            // Wywołaj logikę ustawiania lobby
            if (LobbyUtils.SetLobbyPlayers(PlayerCount, out var error))
            {
                DialogResult = true;
                Close();
            }
            else
            {
                ErrorMessage.Text = App.GetService<ILocalizationService>().Get(ErrorKey(error));
                ErrorMessage.IsVisible = true;
            }
        }

        internal static string ErrorKey(LobbySetError error) => error switch
        {
            LobbySetError.OutOfRange => "Tools.SetLobbySizeRangeError",
            LobbySetError.ConfigMissing => "Tools.LobbyConfigMissing",
            LobbySetError.InvalidFormat => "Tools.LobbyConfigInvalid",
            _ => "Tools.LobbySetError"
        };

        private void CancelButton_Click()
        {
            DialogResult = false;
            Close();
        }
    }
}
