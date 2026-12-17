using Avalonia;
using Avalonia.Controls;
using FluentIcons.Common;
using SUSModder.Core.Services.Localization;
using System.Collections.Generic;
using System.Linq;

namespace SUSModder.Views;

/// <summary>
/// Reprezentuje grę lub mod do wyboru w dialogu firewalla.
/// ExePath to docelowa ścieżka programu; IsPredicted = gra jeszcze nie pobrana (Epic).
/// </summary>
public class FirewallModItem
{
    public string Name { get; set; } = string.Empty;
    public string ExePath { get; set; } = string.Empty;
    public bool IsPredicted { get; set; }
    public bool IsVanilla { get; set; }
}

/// <summary>
/// Dialog wyboru moda, dla którego dodajemy wyjątki firewalla (ModalDialog, SUS-50).
/// „Dodaj wyjątek” aktywny dopiero po wyborze z listy; <see cref="SelectedMod"/> = wybór albo null
/// po „Anuluj” (Escape) i zamknięciu.
/// </summary>
public class FirewallModSelectionDialog : ModalDialog
{
    private readonly ListBox ModsListBox;

    /// <summary>
    /// Wybrany mod (null jeśli anulowano)
    /// </summary>
    public FirewallModItem? SelectedMod { get; private set; }

    public FirewallModSelectionDialog() : this(Enumerable.Empty<FirewallModItem>())
    {
    }

    public FirewallModSelectionDialog(IEnumerable<FirewallModItem> mods)
    {
        var loc = App.GetService<ILocalizationService>();
        var body = new FirewallModListView();
        ModsListBox = body.FindControl<ListBox>("ModsListBox")!;
        ModsListBox.ItemsSource = mods.ToList();

        Width = 480;
        Height = 500;
        Build(new ModalDialogOptions
        {
            WindowTitle = loc.Get("UI.Repair.Firewall.SelectModTitle"),
            Icon = Symbol.ShieldKeyhole,
            Title = loc.Get("UI.Repair.Firewall.SelectModTitle"),
            Message = loc.Get("UI.Repair.Firewall.SelectModDescription"),
            Body = body,
            StretchBody = true,
            Padding = new Thickness(24, 32, 24, 20),
            Buttons = new[]
            {
                new ModalDialogButton("ConfirmButton", loc.Get("UI.Repair.Firewall.AddException"), ModalButtonRole.Primary)
                {
                    OnClick = _ =>
                    {
                        SelectedMod = ModsListBox.SelectedItem as FirewallModItem;
                        Close();
                        return System.Threading.Tasks.Task.CompletedTask;
                    }
                },
                new ModalDialogButton("CancelButton", loc.Get("UI.Buttons.Cancel"), ModalButtonRole.Secondary) { IsCancel = true }
            }
        });

        var confirm = GetButton("ConfirmButton");
        confirm.IsEnabled = false;
        ModsListBox.SelectionChanged += (_, _) => confirm.IsEnabled = ModsListBox.SelectedItem != null;
    }
}
