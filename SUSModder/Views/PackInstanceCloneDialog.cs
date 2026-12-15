using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FluentIcons.Common;
using SUSModder.Core.Models;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Views;

/// <summary>
/// Klonowanie instancji paczki (ModalDialog, SUS-50): nazwa i trzy opcje kopiowania.
/// ShowDialog&lt;ModInstanceCloneOptions?&gt;: opcje po „Klonuj” (Enter), null po „Anuluj” (Escape) albo zamknięciu.
/// Pusta nazwa: komunikat pod polami, okno zostaje otwarte.
/// </summary>
public class PackInstanceCloneDialog : ModalDialog
{
    private readonly ILocalizationService _loc;
    private readonly TextBox DisplayNameBox;
    private readonly CheckBox CopyDllsCheck;
    private readonly CheckBox CopyTouConfigCheck;
    private readonly CheckBox CopyPinnedVersionCheck;
    private readonly TextBlock ErrorText;

    public ModInstanceCloneOptions? Options { get; private set; }

    public PackInstanceCloneDialog() : this(App.GetService<ILocalizationService>(), string.Empty)
    {
    }

    public PackInstanceCloneDialog(ILocalizationService loc, string suggestedName)
    {
        _loc = loc;

        DisplayNameBox = new TextBox { Name = "DisplayNameBox", Text = suggestedName };
        CopyDllsCheck = new CheckBox { Name = "CopyDllsCheck", IsChecked = true, Content = loc.Get("UI.Packs.CloneCopyDlls") };
        CopyTouConfigCheck = new CheckBox { Name = "CopyTouConfigCheck", IsChecked = true, Content = loc.Get("UI.Packs.CloneCopyTouConfig") };
        CopyPinnedVersionCheck = new CheckBox { Name = "CopyPinnedVersionCheck", IsChecked = true, Content = loc.Get("UI.Packs.CloneCopyPinnedVersion") };
        ErrorText = CreateText(null, 13, "DangerBrush", name: "ErrorText");
        ErrorText.TextWrapping = TextWrapping.Wrap;
        ErrorText.IsVisible = false;

        var nameLabel = new TextBlock { Text = loc.Get("UI.Packs.LocalDisplayNameLabel"), FontWeight = FontWeight.SemiBold };
        var optionsLabel = new TextBlock { Text = loc.Get("UI.Packs.CloneOptionsLabel"), FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) };

        Width = 480;
        Height = 560;
        Build(new ModalDialogOptions
        {
            WindowTitle = loc.Get("UI.Packs.CloneTitle"),
            Icon = Symbol.Copy,
            Title = loc.Get("UI.Packs.CloneTitle"),
            Message = loc.Get("UI.Packs.CloneDescription"),
            MessageMaxWidth = 420,
            Body = new StackPanel
            {
                Spacing = 10,
                Children = { nameLabel, DisplayNameBox, optionsLabel, CopyDllsCheck, CopyTouConfigCheck, CopyPinnedVersionCheck, ErrorText }
            },
            Buttons = new[]
            {
                new ModalDialogButton("CloneButton", loc.Get("UI.Packs.Clone"), ModalButtonRole.Primary) { IsDefault = true, OnClick = _ => Clone() },
                new ModalDialogButton("CancelButton", loc.Get("UI.Buttons.Cancel"), ModalButtonRole.Secondary) { IsCancel = true }
            }
        });
    }

    private Task Clone()
    {
        ErrorText.IsVisible = false;
        var name = DisplayNameBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            ErrorText.Text = _loc.Get("UI.Packs.DisplayNameRequired");
            ErrorText.IsVisible = true;
            return Task.CompletedTask;
        }

        Options = new ModInstanceCloneOptions
        {
            NewDisplayName = name,
            CopyDlls = CopyDllsCheck.IsChecked == true,
            CopyTouConfig = CopyTouConfigCheck.IsChecked == true,
            CopyPinnedVersion = CopyPinnedVersionCheck.IsChecked == true
        };
        Close(Options);
        return Task.CompletedTask;
    }
}
