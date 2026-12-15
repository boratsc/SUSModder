using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SUSModder.Tests.Support;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>SUS-70: okna z logiką w code-behind (wybór moda dla firewalla, klonowanie instancji, rozmiar lobby).</summary>
public sealed class CodeBehindDialogsHeadlessTests : HeadlessViewTestBase
{
    private static T Find<T>(Control root, string name) where T : Control =>
        root.FindControl<T>(name) ?? throw new InvalidOperationException($"Brak kontrolki {name}");

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    // ---------- FirewallModSelectionDialog ----------

    private static FirewallModSelectionDialog Firewall(params FirewallModItem[] mods)
    {
        var dialog = new FirewallModSelectionDialog(mods);
        dialog.Show();
        return dialog;
    }

    private static FirewallModItem Item(string name, bool predicted = false) =>
        new() { Name = name, ExePath = $@"C:\Games\{name}\Among Us.exe", IsPredicted = predicted };

    [AvaloniaFact]
    public void Firewall_ShowsLocalizedTitleAndDescription()
    {
        var dialog = Firewall(Item("A"));
        Assert.Equal("UI.Repair.Firewall.SelectModTitle", dialog.Title);
        Assert.Contains("UI.Repair.Firewall.SelectModDescription", Texts(dialog));
    }

    [AvaloniaFact]
    public void Firewall_ListsAllModsInOrder()
    {
        var dialog = Firewall(Item("Alfa"), Item("Beta"), Item("Gamma"));
        Assert.Equal(3, Find<ListBox>(dialog, "ModsListBox").ItemCount);
        Assert.Equal(new[] { "Alfa", "Beta", "Gamma" },
            Texts(dialog).Where(t => t is "Alfa" or "Beta" or "Gamma").ToArray());
    }

    [AvaloniaFact]
    public void Firewall_ConfirmDisabledUntilSelection()
    {
        var dialog = Firewall(Item("A"), Item("B"));
        Assert.False(Find<Button>(dialog, "ConfirmButton").IsEnabled);
    }

    [AvaloniaFact]
    public void Firewall_SelectingItemEnablesConfirm()
    {
        var dialog = Firewall(Item("A"), Item("B"));
        Find<ListBox>(dialog, "ModsListBox").SelectedIndex = 1;
        Assert.True(Find<Button>(dialog, "ConfirmButton").IsEnabled);
    }

    [AvaloniaFact]
    public void Firewall_ClearingSelectionDisablesConfirmAgain()
    {
        var dialog = Firewall(Item("A"));
        var list = Find<ListBox>(dialog, "ModsListBox");
        list.SelectedIndex = 0;
        list.SelectedIndex = -1;
        Assert.False(Find<Button>(dialog, "ConfirmButton").IsEnabled);
    }

    [AvaloniaFact]
    public void Firewall_ConfirmReturnsSelectedModAndCloses()
    {
        var a = Item("A");
        var b = Item("B");
        var dialog = Firewall(a, b);
        var closed = false;
        dialog.Closed += (_, _) => closed = true;
        Find<ListBox>(dialog, "ModsListBox").SelectedIndex = 1;

        Click(Find<Button>(dialog, "ConfirmButton"));

        Assert.Same(b, dialog.SelectedMod);
        Assert.True(closed);
    }

    [AvaloniaFact]
    public void Firewall_CancelLeavesNoSelectionEvenAfterPicking()
    {
        var dialog = Firewall(Item("A"));
        var closed = false;
        dialog.Closed += (_, _) => closed = true;
        Find<ListBox>(dialog, "ModsListBox").SelectedIndex = 0;

        Click(Find<Button>(dialog, "CancelButton"));

        Assert.Null(dialog.SelectedMod);
        Assert.True(closed);
    }

    [AvaloniaFact]
    public void Firewall_ButtonsUseLocalizedLabels()
    {
        var dialog = Firewall(Item("A"));
        Assert.Equal("UI.Repair.Firewall.AddException", Find<Button>(dialog, "ConfirmButton").Content);
        Assert.Equal("UI.Buttons.Cancel", Find<Button>(dialog, "CancelButton").Content);
    }

    [AvaloniaFact]
    public void Firewall_PredictedWarningShownOnlyForPredictedItems()
    {
        var dialog = Firewall(Item("Real"), Item("Epic", predicted: true));
        var warnings = All<TextBlock>(dialog).Where(t => t.Text == "UI.Repair.Firewall.PredictedPathWarning").ToList();
        Assert.Equal(2, warnings.Count);
        Assert.Equal(new[] { false, true }, warnings.Select(w => w.IsVisible).ToArray());
    }

    [AvaloniaFact]
    public void Firewall_FullExePathIsOnlyInTooltip()
    {
        var dialog = Firewall(Item("Alfa"));
        Assert.DoesNotContain(Texts(dialog), t => t?.Contains("Among Us.exe") == true);
        var border = All<Border>(dialog).Single(b => b.Classes.Contains("mod-item"));
        Assert.Equal(@"C:\Games\Alfa\Among Us.exe", ToolTip.GetTip(border));
    }

    [AvaloniaFact]
    public void Firewall_EmptyListKeepsConfirmDisabled()
    {
        var dialog = Firewall();
        Assert.Equal(0, Find<ListBox>(dialog, "ModsListBox").ItemCount);
        Assert.False(Find<Button>(dialog, "ConfirmButton").IsEnabled);
    }

    // ---------- PackInstanceCloneDialog ----------

    private static PackInstanceCloneDialog Clone(string suggested = "Kopia moda")
    {
        var dialog = new PackInstanceCloneDialog(new FakeLocalizationService(), suggested);
        dialog.Show();
        return dialog;
    }

    private static Button CloneButton(Control dialog) => Find<Button>(dialog, "CloneButton");

    [AvaloniaFact]
    public void Clone_PrefillsSuggestedName()
    {
        Assert.Equal("Kopia moda", Find<TextBox>(Clone(), "DisplayNameBox").Text);
    }

    [AvaloniaFact]
    public void Clone_ShowsLocalizedTitleDescriptionAndLabels()
    {
        var dialog = Clone();
        Assert.Equal("UI.Packs.CloneTitle", dialog.Title);
        Assert.Contains("UI.Packs.CloneDescription", Texts(dialog));
        Assert.Contains("UI.Packs.LocalDisplayNameLabel", Texts(dialog));
        Assert.Contains("UI.Packs.CloneOptionsLabel", Texts(dialog));
        Assert.Equal("UI.Packs.Clone", CloneButton(dialog).Content);
    }

    [AvaloniaFact]
    public void Clone_AllCopyOptionsCheckedByDefault()
    {
        var dialog = Clone();
        Assert.True(Find<CheckBox>(dialog, "CopyDllsCheck").IsChecked);
        Assert.True(Find<CheckBox>(dialog, "CopyTouConfigCheck").IsChecked);
        Assert.True(Find<CheckBox>(dialog, "CopyPinnedVersionCheck").IsChecked);
    }

    [AvaloniaFact]
    public void Clone_CheckboxLabelsAreLocalized()
    {
        var dialog = Clone();
        Assert.Equal("UI.Packs.CloneCopyDlls", Find<CheckBox>(dialog, "CopyDllsCheck").Content);
        Assert.Equal("UI.Packs.CloneCopyTouConfig", Find<CheckBox>(dialog, "CopyTouConfigCheck").Content);
        Assert.Equal("UI.Packs.CloneCopyPinnedVersion", Find<CheckBox>(dialog, "CopyPinnedVersionCheck").Content);
    }

    [AvaloniaFact]
    public void Clone_ErrorHiddenInitially()
    {
        Assert.False(Find<TextBlock>(Clone(), "ErrorText").IsVisible);
    }

    [AvaloniaFact]
    public void Clone_ConfirmWithDefaultsReturnsAllOptionsAndCloses()
    {
        var dialog = Clone("Nowa nazwa");
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        Click(CloneButton(dialog));

        Assert.NotNull(dialog.Options);
        Assert.Equal("Nowa nazwa", dialog.Options!.NewDisplayName);
        Assert.True(dialog.Options.CopyDlls);
        Assert.True(dialog.Options.CopyTouConfig);
        Assert.True(dialog.Options.CopyPinnedVersion);
        Assert.True(closed);
    }

    [AvaloniaFact]
    public void Clone_UncheckedOptionsAreReflectedInResult()
    {
        var dialog = Clone();
        Find<CheckBox>(dialog, "CopyDllsCheck").IsChecked = false;
        Find<CheckBox>(dialog, "CopyPinnedVersionCheck").IsChecked = false;

        Click(CloneButton(dialog));

        Assert.False(dialog.Options!.CopyDlls);
        Assert.True(dialog.Options.CopyTouConfig);
        Assert.False(dialog.Options.CopyPinnedVersion);
    }

    [AvaloniaFact]
    public void Clone_NameIsTrimmed()
    {
        var dialog = Clone();
        Find<TextBox>(dialog, "DisplayNameBox").Text = "   Moja instancja  ";
        Click(CloneButton(dialog));
        Assert.Equal("Moja instancja", dialog.Options!.NewDisplayName);
    }

    [AvaloniaFact]
    public void Clone_EmptyNameShowsErrorAndDoesNotClose()
    {
        var dialog = Clone();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;
        Find<TextBox>(dialog, "DisplayNameBox").Text = "";

        Click(CloneButton(dialog));

        var error = Find<TextBlock>(dialog, "ErrorText");
        Assert.True(error.IsVisible);
        Assert.Equal("UI.Packs.DisplayNameRequired", error.Text);
        Assert.Null(dialog.Options);
        Assert.False(closed);
    }

    [AvaloniaFact]
    public void Clone_WhitespaceOnlyNameIsRejected()
    {
        var dialog = Clone();
        Find<TextBox>(dialog, "DisplayNameBox").Text = "   ";
        Click(CloneButton(dialog));
        Assert.True(Find<TextBlock>(dialog, "ErrorText").IsVisible);
        Assert.Null(dialog.Options);
    }

    [AvaloniaFact]
    public void Clone_ErrorDisappearsAfterFixingNameAndRetrying()
    {
        var dialog = Clone();
        var box = Find<TextBox>(dialog, "DisplayNameBox");
        box.Text = "";
        Click(CloneButton(dialog));
        Assert.True(Find<TextBlock>(dialog, "ErrorText").IsVisible);

        box.Text = "Poprawna";
        Click(CloneButton(dialog));

        Assert.False(Find<TextBlock>(dialog, "ErrorText").IsVisible);
        Assert.Equal("Poprawna", dialog.Options!.NewDisplayName);
    }

    [AvaloniaFact]
    public void Clone_CancelClosesWithoutOptions()
    {
        var dialog = Clone();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        Click(All<Button>(dialog).Single(b => Equals(b.Content, "UI.Buttons.Cancel")));

        Assert.Null(dialog.Options);
        Assert.True(closed);
    }

    // ---------- LobbySetDialog ----------
    // OK z poprawną liczbą celowo nieklikany: SetLobbyPlayers zapisuje pliki w profilu użytkownika (poza izolacją testu).

    private static LobbySetDialog Lobby()
    {
        var dialog = new LobbySetDialog();
        dialog.Show();
        return dialog;
    }

    [AvaloniaFact]
    public void Lobby_ShowsLocalizedTitleHeaderAndPrompt()
    {
        var dialog = Lobby();
        Assert.Equal("Tools.SetLobbySize", dialog.Title);
        Assert.Contains("Tools.SetLobbySizeHeader", Texts(dialog));
        Assert.Contains("Tools.SetLobbySizePrompt", Texts(dialog));
    }

    [AvaloniaFact]
    public void Lobby_NumericDefaultsTo18WithinRange4To255()
    {
        var numeric = Find<NumericUpDown>(Lobby(), "PlayerCountNumeric");
        Assert.Equal(18m, numeric.Value);
        Assert.Equal(4m, numeric.Minimum);
        Assert.Equal(255m, numeric.Maximum);
    }

    // Ustawienie Value programowo nie jest przycinane do zakresu NumericUpDown, więc OK musi samo odrzucić
    // wartość spoza 4-255 (zanim dotknie plików gry) i zostawić okno otwarte.
    [AvaloniaTheory]
    [InlineData(3)]
    [InlineData(1)]
    [InlineData(256)]
    [InlineData(1000)]
    public void Lobby_OkWithValueOutsideRangeShowsRangeErrorAndStaysOpen(int value)
    {
        var dialog = Lobby();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;
        Find<NumericUpDown>(dialog, "PlayerCountNumeric").Value = value;

        Click(All<Button>(dialog).Single(b => Equals(b.Content, "UI.Buttons.OK")));

        var error = Find<TextBlock>(dialog, "ErrorMessage");
        Assert.True(error.IsVisible);
        Assert.Equal("Tools.SetLobbySizeRangeError", error.Text);
        Assert.False(dialog.DialogResult);
        Assert.False(closed);
        Assert.Equal(value, dialog.PlayerCount);
    }

    [AvaloniaFact]
    public void Lobby_ErrorHiddenAndResultDefaultsBeforeConfirm()
    {
        var dialog = Lobby();
        Assert.False(Find<TextBlock>(dialog, "ErrorMessage").IsVisible);
        Assert.False(dialog.DialogResult);
        Assert.Equal(10, dialog.PlayerCount);
    }

    [AvaloniaFact]
    public void Lobby_CancelClosesWithDialogResultFalse()
    {
        var dialog = Lobby();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        Click(All<Button>(dialog).Single(b => Equals(b.Content, "UI.Buttons.Cancel")));

        Assert.False(dialog.DialogResult);
        Assert.True(closed);
    }

    [AvaloniaFact]
    public void Lobby_OkAndCancelButtonsAreLocalizedAndMarkedDefaultAndCancel()
    {
        var dialog = Lobby();
        var ok = All<Button>(dialog).Single(b => Equals(b.Content, "UI.Buttons.OK"));
        var cancel = All<Button>(dialog).Single(b => Equals(b.Content, "UI.Buttons.Cancel"));
        Assert.True(ok.IsDefault);
        Assert.True(cancel.IsCancel);
    }
}
