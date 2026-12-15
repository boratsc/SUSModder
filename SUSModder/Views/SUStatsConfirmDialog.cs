using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using FluentIcons.Common;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views
{
    /// <summary>
    /// E6: ikona + tytuł + zdanie + wykryty serwer; GOLD „Tak” / DANGER „Nie” / outlined „Anuluj”.
    /// Zwykłe okno systemowe (z paskiem tytułu i ikoną aplikacji), bez animacji.
    /// </summary>
    public class SUStatsConfirmDialog : ModalDialog
    {
        private enum Choice { Yes, No, Cancel }

        /// <summary>true = wybrano Tak/Nie, false = Anuluj (także Escape), null = okno zamknięte bez wyboru.</summary>
        public bool? DialogResult => ResultValue switch
        {
            Choice.Yes or Choice.No => true,
            Choice.Cancel => false,
            _ => null
        };

        public bool UseStats => ResultValue is Choice.Yes;

        public SUStatsConfirmDialog() : this("[Nazwa serwera]")
        {
        }

        public SUStatsConfirmDialog(string serverName)
        {
            var loc = App.GetService<ILocalizationService>();
            Width = 600;
            Height = 355;
            MinWidth = 550;
            MinHeight = 325;
            MaxWidth = 700;
            MaxHeight = 425;
            Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://SUSModder/Assets/icon.ico")));

            var detected = CreateText(loc.Get("SUStatsConfirm.DetectedConfig"), 14, "TextPrimaryBrush");
            detected.TextAlignment = TextAlignment.Center;
            var server = CreateText(serverName, 16, "AccentBrush", FontWeight.SemiBold, "ServerNameText");
            server.TextAlignment = TextAlignment.Center;
            var serverRow = new Border { HorizontalAlignment = HorizontalAlignment.Center, MinWidth = 280, Child = server };
            serverRow.Classes.Add("modal-info-row");
            var question = CreateText(loc.Get("SUStatsConfirm.Question"), 14, "TextPrimaryBrush");
            question.Classes.Add("modal-message");

            Build(new ModalDialogOptions
            {
                WindowTitle = loc.Get("SUStatsConfirm.WindowTitle"),
                ExtendIntoTitleBar = false,
                Animation = ModalDialogAnimation.None,
                Icon = Symbol.Info,
                Title = loc.Get("SUStatsConfirm.Header"),
                Message = loc.Get("SUStatsConfirm.Subtitle"),
                MessageMaxWidth = double.PositiveInfinity,
                MessageMargin = default,
                Body = new StackPanel { Spacing = 10, Children = { detected, serverRow, question } },
                Padding = new Thickness(25),
                ContentSpacing = 16,
                ActionsMargin = new Thickness(0, 22, 0, 0),
                PinActionsToBottom = false,
                Buttons = new[]
                {
                    new ModalDialogButton("YesButton", loc.Get("SUStatsConfirm.YesButton"), ModalButtonRole.Primary) { Result = Choice.Yes },
                    new ModalDialogButton("NoButton", loc.Get("SUStatsConfirm.NoButton"), ModalButtonRole.Danger) { Result = Choice.No },
                    new ModalDialogButton("CancelButton", loc.Get("SUStatsConfirm.CancelButton"), ModalButtonRole.Secondary) { Result = Choice.Cancel, IsCancel = true }
                }
            });
        }
    }
}
