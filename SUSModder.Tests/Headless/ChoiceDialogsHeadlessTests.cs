using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.LogicalTree;
using SUSModder.Views;

namespace SUSModder.Tests.Headless;

/// <summary>SUS-70: dialogi z kilkoma opcjami - wynik, zamknięcie i bindingi lokalizacji.</summary>
public sealed class ChoiceDialogsHeadlessTests : HeadlessViewTestBase
{
    private static T Find<T>(Control root, string name) where T : Control =>
        root.FindControl<T>(name) ?? throw new InvalidOperationException($"Brak kontrolki {name}");

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Button ButtonByContent(Control root, string content) =>
        root.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, content));

    [AvaloniaFact]
    public void SUStatsConfirm_DialogShowsServerName()
    {
        var dialog = new SUStatsConfirmDialog("Serwer Polska");
        dialog.Show();

        Assert.Equal("Serwer Polska", Find<TextBlock>(dialog, "ServerNameText").Text);
        Assert.Equal("SUStatsConfirm.WindowTitle", dialog.Title);
    }

    [AvaloniaFact]
    public void SUStatsConfirm_YesSetsUseStatsTrue()
    {
        var dialog = new SUStatsConfirmDialog("S");
        dialog.Show();

        Click(ButtonByContent(dialog, "SUStatsConfirm.YesButton"));
        Dispatcher.UIThread.RunJobs();

        Assert.True(dialog.UseStats);
        Assert.True(dialog.DialogResult);
    }

    [AvaloniaFact]
    public void SUStatsConfirm_NoSetsUseStatsFalse()
    {
        var dialog = new SUStatsConfirmDialog("S");
        dialog.Show();

        Click(ButtonByContent(dialog, "SUStatsConfirm.NoButton"));
        Dispatcher.UIThread.RunJobs();

        Assert.False(dialog.UseStats);
        Assert.True(dialog.DialogResult);
    }

    [AvaloniaFact]
    public void SUStatsConfirm_CancelClosesWithDialogResultFalse()
    {
        var dialog = new SUStatsConfirmDialog("S");
        dialog.Show();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        Click(ButtonByContent(dialog, "SUStatsConfirm.CancelButton"));
        Dispatcher.UIThread.RunJobs();

        Assert.False(dialog.DialogResult);
        Assert.True(closed);
    }

    [AvaloniaFact]
    public void UninstallConfirm_ShowsLocalizedTitleAndMessage()
    {
        // Pusty installPath: rozmiar katalogu nie jest liczony, więc test jest deterministyczny.
        var dialog = new UninstallConfirmDialog("MojMod", "");
        dialog.Show();

        Assert.Equal("Dialogs.Uninstall.Title", dialog.Title);
        Assert.Equal("Dialogs.Uninstall.MessageWithName|MojMod", Find<TextBlock>(dialog, "TitleText").Text);
        Assert.Equal("Dialogs.Confirm.DeleteMessage", Find<TextBlock>(dialog, "MessageText").Text);
    }

    [AvaloniaFact]
    public void UninstallConfirm_ConfirmSetsResultTrue()
    {
        var dialog = new UninstallConfirmDialog("MojMod", "");
        dialog.Show();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        Click(Find<Button>(dialog, "ConfirmButton"));
        Dispatcher.UIThread.RunJobs();

        Assert.True(dialog.Result);
        Assert.True(closed);
    }

    [AvaloniaFact]
    public void UninstallConfirm_CancelSetsResultFalse()
    {
        var dialog = new UninstallConfirmDialog("MojMod", "");
        dialog.Show();

        Click(Find<Button>(dialog, "CancelButton"));
        Dispatcher.UIThread.RunJobs();

        Assert.False(dialog.Result);
    }

    [AvaloniaFact]
    public void FactoryReset_UsesLocalizedTextAndCancelSetsResultFalse()
    {
        // Pusta lista katalogów: pomiar rozmiaru nic nie robi (deterministyczne).
        var dialog = new FactoryResetConfirmDialog(Array.Empty<string>());
        dialog.Show();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        Assert.Equal("Tools.FactoryReset.Title", Find<TextBlock>(dialog, "TitleText").Text);
        Assert.Equal("Tools.FactoryReset.ResetButton", Find<Button>(dialog, "ResetButton").Content);

        Click(Find<Button>(dialog, "CancelButton"));
        Dispatcher.UIThread.RunJobs();

        Assert.False(dialog.Result);
        Assert.True(closed);
    }

    [AvaloniaFact]
    public void FactoryReset_ResetSetsResultTrue()
    {
        var dialog = new FactoryResetConfirmDialog(Array.Empty<string>());
        dialog.Show();

        Click(Find<Button>(dialog, "ResetButton"));
        Dispatcher.UIThread.RunJobs();

        Assert.True(dialog.Result);
    }

    [AvaloniaFact]
    public void EpicLoginRequired_ShowsLocalizedButtonsAndClosesWithAnyChoice()
    {
        var dialog = new EpicLoginRequiredDialog();
        dialog.Show();

        Assert.Equal("Dialogs.EpicLoginRequired.LoginButton", Find<Button>(dialog, "LoginButton").Content);
        Assert.Equal("Dialogs.EpicLoginRequired.SwitchToSteamButton", Find<Button>(dialog, "SwitchToSteamButton").Content);
        Assert.Equal("Dialogs.EpicLoginRequired.CloseButton", Find<Button>(dialog, "CloseButton").Content);

        AssertClosesOnClick(new EpicLoginRequiredDialog(), "LoginButton");
        AssertClosesOnClick(new EpicLoginRequiredDialog(), "SwitchToSteamButton");
        AssertClosesOnClick(new EpicLoginRequiredDialog(), "CloseButton");
    }

    [AvaloniaFact]
    public void EnvironmentCheckProposal_CheckAndSkipCloseWindow()
    {
        // Wartość wyniku (bool) jest czytelna tylko przez ShowDialog<T> z właścicielem;
        // tu dowodzimy, że oba przyciski zamykają okno po kliknięciu.
        AssertClosesOnClickByContent(new EnvironmentCheckProposalDialog(), "UI.EnvironmentCheck.Proposal.Check");
        AssertClosesOnClickByContent(new EnvironmentCheckProposalDialog(), "UI.EnvironmentCheck.Proposal.Skip");
    }

    private static void AssertClosesOnClick(Window dialog, string buttonName)
    {
        dialog.Show();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        Click(Find<Button>(dialog, buttonName));
        Dispatcher.UIThread.RunJobs();

        Assert.True(closed);
    }

    private static void AssertClosesOnClickByContent(Window dialog, string content)
    {
        dialog.Show();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        Click(ButtonByContent(dialog, content));
        Dispatcher.UIThread.RunJobs();

        Assert.True(closed);
    }
}
