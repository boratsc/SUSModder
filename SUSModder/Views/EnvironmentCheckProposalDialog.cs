using Avalonia.Automation;
using FluentIcons.Common;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views;

/// <summary>
/// Jednorazowa propozycja sprawdzenia środowiska (wariant C) na ModalDialog (SUS-50).
/// ShowDialog&lt;bool&gt;: true = Sprawdź; false (Nie teraz, Esc lub zamknięcie okna) = Nie teraz.
/// </summary>
public class EnvironmentCheckProposalDialog : ModalDialog
{
    public EnvironmentCheckProposalDialog()
    {
        var loc = App.GetService<ILocalizationService>();
        var title = loc.Get("UI.EnvironmentCheck.Proposal.Title");
        Width = 480;
        Height = 380;
        AutomationProperties.SetName(this, title);
        Build(new ModalDialogOptions
        {
            WindowTitle = title,
            Icon = Symbol.ShieldCheckmark,
            Title = title,
            Message = loc.Get("UI.EnvironmentCheck.Proposal.Message"),
            Buttons = new[]
            {
                new ModalDialogButton("CheckButton", loc.Get("UI.EnvironmentCheck.Proposal.Check"), ModalButtonRole.Primary) { Result = true },
                new ModalDialogButton("SkipButton", loc.Get("UI.EnvironmentCheck.Proposal.Skip"), ModalButtonRole.Secondary) { Result = false, IsCancel = true }
            }
        });
    }
}
