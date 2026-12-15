using System.Threading.Tasks;
using Avalonia;
using FluentIcons.Common;
using SUSModder.Core.Models;
using SUSModder.Core.Services.Localization;
using SUSModder.ViewModels;

namespace SUSModder.Views;

/// <summary>
/// Logowanie Steam kodem QR (ModalDialog, SUS-50). ShowDialog&lt;bool&gt;: true = gra pobrana; false = „Anuluj”
/// (Escape), „Użyj kopii zapasowej (7z)”, przerwanie albo zamknięcie. Pobieranie rusza od razu po utworzeniu.
/// W trybie okna można zmieniać rozmiar (min. 480x520), kod QR przewija się, gdy się nie mieści.
/// </summary>
public class SteamQrAuthDialog : ModalDialog
{
    public SteamQrAuthDialog(SteamQrDownloadContext context) : this(new SteamQrAuthDialogViewModel(context))
    {
        _ = ((SteamQrAuthDialogViewModel)DataContext!).StartDownloadAsync();
    }

    /// <summary>Z gotowym viewmodelem, bez startu pobierania (testy i podgląd).</summary>
    internal SteamQrAuthDialog(SteamQrAuthDialogViewModel vm)
    {
        var loc = App.GetService<ILocalizationService>();
        DataContext = vm;
        vm.CloseRequested += (_, result) => Close(result);

        Width = 560;
        Height = 680;
        Build(new ModalDialogOptions
        {
            WindowTitle = loc.Get("Dialogs.SteamQr.Title"),
            Icon = Symbol.PersonKey,
            Title = loc.Get("Dialogs.SteamQr.Header"),
            Message = loc.Get("Dialogs.SteamQr.Description"),
            MessageMaxWidth = 480,
            Body = new SteamQrAuthView(),
            StretchBody = true,
            Padding = new Thickness(24, 32, 24, 20),
            Buttons = new[]
            {
                // Komendy viewmodelu zamykają okno same (CloseRequested), po anulowaniu pobierania.
                new ModalDialogButton("FallbackButton", loc.Get("Dialogs.SteamQr.FallbackButton"), ModalButtonRole.Secondary) { OnClick = _ => Task.CompletedTask },
                new ModalDialogButton("CancelButton", loc.Get("Dialogs.SteamQr.CancelButton"), ModalButtonRole.Secondary) { IsCancel = true, OnClick = _ => Task.CompletedTask }
            }
        });
        GetButton("FallbackButton").Command = vm.FallbackCommand;
        GetButton("CancelButton").Command = vm.CancelCommand;

        CanResize = true;
        MinWidth = 480;
        MinHeight = 520;
    }
}
