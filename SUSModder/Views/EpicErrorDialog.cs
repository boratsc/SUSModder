using System.Threading.Tasks;
using Avalonia.Controls;
using FluentIcons.Common;
using SUSModder.Core.Services.Localization;
using SUSModder.ViewModels;

namespace SUSModder.Views
{
    /// <summary>
    /// Błąd uruchomienia gry przez Epic (ModalDialog, SUS-50): przewijany log, instrukcja z nazwą moda,
    /// „Kopiuj log” (okno zostaje) i „Zamknij” (Enter i Escape). Zamyka zdarzenie CloseRequested viewmodelu,
    /// więc działa tak samo w nakładce okna głównego i w zwykłym oknie. W oknie można zmieniać rozmiar (min. 640x480).
    /// </summary>
    public class EpicErrorDialog : ModalDialog
    {
        public EpicErrorDialog() : this(string.Empty, string.Empty)
        {
        }

        public EpicErrorDialog(string modName, string logContent)
        {
            var loc = App.GetService<ILocalizationService>();
            var body = new EpicErrorLogView();
            // Schowek z okna, w którym jest treść: w nakładce to okno główne, w trybie okna sam dialog.
            var vm = new EpicErrorDialogViewModel(modName, logContent, () => TopLevel.GetTopLevel(body)?.Clipboard);
            vm.CloseRequested += (_, _) => Close();
            DataContext = vm;

            Width = 640;
            Height = 540;
            Build(new ModalDialogOptions
            {
                WindowTitle = loc.Get("Errors.EpicLaunchError.Title"),
                Icon = Symbol.Warning,
                Tone = ModalDialogTone.Danger,
                Title = loc.Get("Errors.EpicLaunchError.Header"),
                Body = body,
                StretchBody = true,
                Padding = new Avalonia.Thickness(24, 32, 24, 20),
                Buttons = new[]
                {
                    // Akcje wykonują komendy viewmodelu (Command), dialog nie zamyka się sam.
                    new ModalDialogButton("CopyLogButton", loc.Get("Errors.EpicLaunchError.CopyLogButton"), ModalButtonRole.Secondary) { OnClick = _ => Task.CompletedTask },
                    new ModalDialogButton("CloseButton", loc.Get("Errors.EpicLaunchError.CloseButton"), ModalButtonRole.Primary) { IsDefault = true, IsCancel = true, OnClick = _ => Task.CompletedTask }
                }
            });
            GetButton("CopyLogButton").Command = vm.CopyLogCommand;
            GetButton("CloseButton").Command = vm.CloseCommand;

            CanResize = true;
            MinWidth = 640;
            MinHeight = 480;
        }
    }
}
