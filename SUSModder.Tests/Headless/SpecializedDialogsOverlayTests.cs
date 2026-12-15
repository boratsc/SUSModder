using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using SUSModder.Core.Models;
using SUSModder.Tests.Support;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>
/// SUS-50 (partia 2): okna przeniesione na ModalDialog zachowują wyniki, kolejność przycisków i Enter/Escape,
/// także w nakładce okna głównego (tam pokazuje je aplikacja).
/// </summary>
public sealed class SpecializedDialogsOverlayTests : HeadlessViewTestBase
{
    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static void Press(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static Window Owner()
    {
        var owner = new Window { Width = 1000, Height = 800, Content = new Grid { Children = { new ModalOverlayHost() } } };
        owner.Show();
        return owner;
    }

    // Przyciski z paska akcji (w nakładce treść dialogu jest w karcie okna głównego, nie w dialogu).
    private static Button[] ActionButtons(ModalDialog dialog) =>
        dialog.FindControl<TextBlock>("TitleText")!.GetLogicalAncestors().OfType<Grid>()
            .Select(g => g.Children.OfType<StackPanel>().FirstOrDefault(p => p.Classes.Contains("modal-actions")))
            .First(p => p != null)!.Children.OfType<Button>().ToArray();

    private static string?[] ButtonNames(ModalDialog dialog) => ActionButtons(dialog).Select(b => b.Name).ToArray();

    private static T Find<T>(Control root, string name) where T : Control =>
        root.FindControl<T>(name) ?? throw new InvalidOperationException($"Brak kontrolki {name}");

    // ---------- EnvironmentCheckProposalDialog ----------

    [AvaloniaFact]
    public async Task EnvironmentCheckProposal_CheckReturnsTrue_SkipAndEscapeReturnFalse()
    {
        var owner = Owner();

        var check = new EnvironmentCheckProposalDialog();
        var shown = check.ShowDialog<bool>(owner);
        Assert.True(check.IsInOverlay);
        Assert.Equal(new[] { "CheckButton", "SkipButton" }, ButtonNames(check));
        Assert.False(check.GetButton("CheckButton").IsDefault);
        Click(check.GetButton("CheckButton"));
        Assert.True(await shown);

        var skip = new EnvironmentCheckProposalDialog();
        shown = skip.ShowDialog<bool>(owner);
        Click(skip.GetButton("SkipButton"));
        Assert.False(await shown);

        var escape = new EnvironmentCheckProposalDialog();
        shown = escape.ShowDialog<bool>(owner);
        Press(owner, Key.Escape, PhysicalKey.Escape);
        Assert.False(await shown);
        Assert.Equal(false, escape.ResultValue);
    }

    [AvaloniaFact]
    public void EnvironmentCheckProposal_ShowsLocalizedTexts()
    {
        var dialog = new EnvironmentCheckProposalDialog();
        dialog.Show();
        Assert.Equal("UI.EnvironmentCheck.Proposal.Title", dialog.Title);
        Assert.Contains("UI.EnvironmentCheck.Proposal.Message", Texts(dialog));
        Assert.Equal("UI.EnvironmentCheck.Proposal.Check", dialog.GetButton("CheckButton").Content);
        Assert.Equal("UI.EnvironmentCheck.Proposal.Skip", dialog.GetButton("SkipButton").Content);
    }

    // ---------- EpicLoginRequiredDialog ----------

    [AvaloniaTheory]
    [InlineData("LoginButton", "login")]
    [InlineData("SwitchToSteamButton", "steam")]
    [InlineData("CloseButton", "close")]
    public async Task EpicLoginRequired_EachButtonReturnsItsChoice(string button, string expected)
    {
        var dialog = new EpicLoginRequiredDialog();
        var shown = dialog.ShowDialog<string>(Owner());
        Click(dialog.GetButton(button));
        Assert.Equal(expected, await shown);
    }

    [AvaloniaFact]
    public async Task EpicLoginRequired_EscapeReturnsClose_OrderKept()
    {
        var owner = Owner();
        var dialog = new EpicLoginRequiredDialog();
        var shown = dialog.ShowDialog<string>(owner);
        Assert.Equal(new[] { "LoginButton", "SwitchToSteamButton", "CloseButton" }, ButtonNames(dialog));
        Assert.DoesNotContain(ActionButtons(dialog), b => b.IsDefault);

        Press(owner, Key.Escape, PhysicalKey.Escape);
        Assert.Equal("close", await shown);
    }

    [AvaloniaFact]
    public async Task EpicLoginRequired_ClosedWithoutChoiceReturnsNull()
    {
        // Okno splash (bez nakładki): zamknięcie bez wyboru = null, App traktuje to jak „zamknij”.
        var splash = new Window();
        splash.Show();
        var dialog = new EpicLoginRequiredDialog();
        var shown = dialog.ShowDialog<string>(splash);
        Assert.False(dialog.IsInOverlay);
        dialog.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.Null(await shown);
    }

    // ---------- PackInstanceCloneDialog ----------

    [AvaloniaFact]
    public async Task Clone_EnterReturnsOptions_EscapeReturnsNull()
    {
        var owner = Owner();
        var dialog = new PackInstanceCloneDialog(new FakeLocalizationService(), "Kopia");
        var shown = dialog.ShowDialog<ModInstanceCloneOptions?>(owner);
        Assert.Equal(new[] { "CloneButton", "CancelButton" }, ButtonNames(dialog));
        Find<CheckBox>(dialog, "CopyTouConfigCheck").IsChecked = false;

        Press(owner, Key.Enter, PhysicalKey.Enter);
        var options = await shown;
        Assert.NotNull(options);
        Assert.Same(dialog.Options, options);
        Assert.Equal("Kopia", options!.NewDisplayName);
        Assert.True(options.CopyDlls);
        Assert.False(options.CopyTouConfig);
        Assert.True(options.CopyPinnedVersion);

        var cancel = new PackInstanceCloneDialog(new FakeLocalizationService(), "Kopia");
        var cancelShown = cancel.ShowDialog<ModInstanceCloneOptions?>(owner);
        Press(owner, Key.Escape, PhysicalKey.Escape);
        Assert.Null(await cancelShown);
        Assert.Null(cancel.Options);
    }

    [AvaloniaFact]
    public void Clone_EmptyNameKeepsOverlayOpenWithError()
    {
        var owner = Owner();
        var dialog = new PackInstanceCloneDialog(new FakeLocalizationService(), "");
        _ = dialog.ShowDialog<ModInstanceCloneOptions?>(owner);

        Press(owner, Key.Enter, PhysicalKey.Enter);

        Assert.True(dialog.IsOpen);
        Assert.True(Find<TextBlock>(dialog, "ErrorText").IsVisible);
        Assert.Equal("UI.Packs.DisplayNameRequired", Find<TextBlock>(dialog, "ErrorText").Text);
        dialog.Close();
    }

    // ---------- LobbySetDialog ----------

    [AvaloniaFact]
    public async Task Lobby_EscapeClosesWithDialogResultFalse_OrderKept()
    {
        var owner = Owner();
        var dialog = new LobbySetDialog();
        var shown = dialog.ShowDialog(owner);
        Assert.Equal(new[] { "OkButton", "CancelButton" }, ButtonNames(dialog));
        Assert.True(dialog.GetButton("OkButton").IsDefault);

        Press(owner, Key.Escape, PhysicalKey.Escape);
        await shown;
        Assert.False(dialog.DialogResult);
        Assert.False(dialog.IsOpen);
    }

    [AvaloniaFact]
    public void Lobby_EnterWithValueOutOfRangeKeepsOverlayOpen()
    {
        var owner = Owner();
        var dialog = new LobbySetDialog();
        _ = dialog.ShowDialog(owner);
        Find<NumericUpDown>(dialog, "PlayerCountNumeric").Value = 300;

        Press(owner, Key.Enter, PhysicalKey.Enter);

        Assert.True(dialog.IsOpen);
        Assert.Equal("Tools.SetLobbySizeRangeError", Find<TextBlock>(dialog, "ErrorMessage").Text);
        Assert.False(dialog.DialogResult);
        dialog.Close();
    }

    // ---------- HashDisplayDialog ----------

    [AvaloniaFact]
    public async Task HashDisplay_CopyKeepsDialogOpen_EscapeCloses()
    {
        var owner = Owner();
        var dialog = new HashDisplayDialog("ABCD1234");
        var shown = dialog.ShowDialog(owner);
        Assert.Equal(new[] { "CopyButton", "CloseButton" }, ButtonNames(dialog));
        Assert.True(dialog.GetButton("CopyButton").IsDefault);
        Assert.True(dialog.GetButton("CloseButton").IsCancel);
        Assert.Contains("Tools.HashDisplay.YourCodeLabel", Texts(owner));
        Assert.Contains("Tools.HashDisplay.ShareInstruction", Texts(owner));
        Assert.Equal("Tools.HashDisplay.SuccessMessage", Find<TextBlock>(dialog, "TitleText").Text);

        Click(dialog.GetButton("CopyButton"));
        Assert.True(dialog.IsOpen);

        Press(owner, Key.Escape, PhysicalKey.Escape);
        await shown;
        Assert.False(dialog.IsOpen);
        Assert.Null(dialog.ResultValue);
    }

    [AvaloniaFact]
    public void HashDisplay_MessageSetterUpdatesTitle()
    {
        var dialog = new HashDisplayDialog("A");
        dialog.Message = "inny";
        Assert.Equal("inny", Find<TextBlock>(dialog, "TitleText").Text);
    }

    // ---------- BulkUpdateSummaryDialog ----------

    private static BulkUpdateSummaryEntry Entry(string name, UpdatePreview? preview) => new()
    {
        ModName = name,
        CurrentVersion = "1.0",
        TargetVersion = "2.0",
        TargetAmongVersion = "2025.1",
        Preview = preview
    };

    [AvaloniaFact]
    public async Task BulkUpdate_EnterConfirms_EscapeCancels_OrderKept()
    {
        var owner = Owner();
        var entries = new[] { Entry("A", new UpdatePreview { ConfigStatus = UpdateConfigStatus.NotGuaranteed }) };

        var confirm = new BulkUpdateSummaryDialog(entries);
        var shown = confirm.ShowDialog(owner);
        Assert.Equal(new[] { "ConfirmButton", "CancelButton" }, ButtonNames(confirm));
        Press(owner, Key.Enter, PhysicalKey.Enter);
        await shown;
        Assert.True(confirm.Result);

        var cancel = new BulkUpdateSummaryDialog(entries);
        shown = cancel.ShowDialog(owner);
        Press(owner, Key.Escape, PhysicalKey.Escape);
        await shown;
        Assert.False(cancel.Result);
    }

    [AvaloniaFact]
    public void BulkUpdate_ShowsEntriesAndHidesWarningWhenNothingNeedsAttention()
    {
        var dialog = new BulkUpdateSummaryDialog(new[]
        {
            Entry("ModA", new UpdatePreview { ConfigStatus = UpdateConfigStatus.NotGuaranteed }),
            Entry("ModB", new UpdatePreview { ConfigStatus = UpdateConfigStatus.NotGuaranteed })
        });
        dialog.Show();

        var texts = Texts(dialog).ToList();
        Assert.Equal("Dialogs.BulkUpdate.Title", dialog.Title);
        Assert.Contains("Dialogs.BulkUpdate.Title", texts);
        Assert.Contains("UI.Bulk.UpdateSelected|2", texts);
        Assert.Contains("ModA", texts);
        Assert.Contains("ModB", texts);
        Assert.Contains("1.0 → 2.0", texts);
        Assert.Contains("Dialogs.UpdateMod.AmongVersion 2025.1", texts);
        Assert.Contains("Dialogs.UpdateMod.Preview.ConfigNotGuaranteed", texts);
        Assert.DoesNotContain("Dialogs.UpdateMod.Preview.Failed", texts);
        Assert.Equal(2, Find<StackPanel>(dialog, "ModsList").Children.Count);
        Assert.False(Find<TextBlock>(dialog, "WarningText").IsVisible);
    }

    [AvaloniaFact]
    public void BulkUpdate_MissingPreviewShowsUnknownConfigAndWarning()
    {
        var dialog = new BulkUpdateSummaryDialog(new[] { Entry("ModA", null) });
        dialog.Show();

        var texts = Texts(dialog).ToList();
        Assert.Contains("Dialogs.UpdateMod.Preview.ConfigUnknown", texts);
        Assert.Contains("Dialogs.UpdateMod.Preview.Failed", texts);
        Assert.True(Find<TextBlock>(dialog, "WarningText").IsVisible);
        Assert.Equal("Dialogs.BulkUpdate.Warning", Find<TextBlock>(dialog, "WarningText").Text);
    }

    [AvaloniaFact]
    public void BulkUpdate_AddonNeedingAttentionIsListedAndRaisesWarning()
    {
        var preview = new UpdatePreview
        {
            ConfigStatus = UpdateConfigStatus.NotGuaranteed,
            Addons = new[]
            {
                new UpdateAddonPreview { Name = "Ok", Status = UpdateAddonStatus.Retained },
                new UpdateAddonPreview { Name = "Zly", Status = UpdateAddonStatus.RetainedIncompatible }
            }
        };
        var dialog = new BulkUpdateSummaryDialog(new[] { Entry("ModA", preview) });
        dialog.Show();

        var texts = Texts(dialog).ToList();
        Assert.Contains(texts, t => t != null && t.StartsWith("Dialogs.UpdateMod.Preview.Addon.Retained|", StringComparison.Ordinal));
        Assert.Contains(texts, t => t != null && t.StartsWith("Dialogs.UpdateMod.Preview.Addon.Incompatible|", StringComparison.Ordinal));
        Assert.True(Find<TextBlock>(dialog, "WarningText").IsVisible);
    }

    [AvaloniaFact]
    public void BulkUpdate_EmptyAndNullEntriesAreSkipped()
    {
        var dialog = new BulkUpdateSummaryDialog(new BulkUpdateSummaryEntry[] { null!, Entry("A", null) });
        dialog.Show();
        Assert.Single(Find<StackPanel>(dialog, "ModsList").Children);
        Assert.Contains("UI.Bulk.UpdateSelected|1", Texts(dialog));
    }
}
