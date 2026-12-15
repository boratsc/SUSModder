using Avalonia;
using Avalonia.Automation;
using FluentIcons.Common;
using SUSModder.Core.Services.Localization;
using SUSModder.ViewModels;

namespace SUSModder.Views;

/// <summary>
/// Lista zmian moda (ModalDialog, SUS-50). Po otwarciu ładuje changelog (stany: ładowanie, pusto, błąd, wpisy),
/// wpisy przewijają się w treści. „Zamknij” (Enter i Escape) albo CloseRequested viewmodelu zamyka dialog.
/// W trybie okna można zmieniać rozmiar (min. 440x320).
/// </summary>
public class ModChangelogDialog : ModalDialog
{
    public ModChangelogDialog() : this(null!)
    {
    }

    public ModChangelogDialog(ModChangelogViewModel viewModel)
    {
        var loc = App.GetService<ILocalizationService>();
        var vm = viewModel ?? new ModChangelogViewModel(null!, loc, 0, string.Empty, "pl");
        DataContext = vm;
        vm.CloseRequested += (_, _) => Close();
        // Opened, nie Loaded treści: w nakładce treść podpina się ponownie po zamknięciu dialogu nad nią.
        Opened += async (_, _) => await vm.LoadChangelogAsync();

        AutomationProperties.SetName(this, vm.WindowTitle);
        Width = 580;
        Height = 560;
        Build(new ModalDialogOptions
        {
            WindowTitle = vm.WindowTitle,
            Icon = Symbol.Info,
            Title = vm.WindowTitle,
            Body = new ModChangelogView(),
            StretchBody = true,
            Padding = new Thickness(24, 32, 24, 20),
            Buttons = new[]
            {
                new ModalDialogButton("CloseButton", loc.Get("UI.Buttons.Close"), ModalButtonRole.Primary) { IsDefault = true, IsCancel = true }
            }
        });

        CanResize = true;
        MinWidth = 440;
        MinHeight = 320;
    }
}
