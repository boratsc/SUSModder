using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SUSModder.Views;

namespace SUSModder.Tests.Headless;

/// <summary>SUS-50: ModalDialog w nakładce okna (ModalOverlayHost) zamiast osobnego okna i fallback do okna.</summary>
public sealed class ModalOverlayHeadlessTests : HeadlessViewTestBase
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

    private static (Window Owner, ModalOverlayHost Host) OwnerWithOverlay()
    {
        var host = new ModalOverlayHost();
        var owner = new Window { Width = 1000, Height = 800, Content = new Grid { Children = { new TextBox(), host } } };
        owner.Show();
        return (owner, host);
    }

    private static bool InHost(ModalOverlayHost host, Control control) =>
        control.GetVisualAncestors().Contains(host);

    [AvaloniaFact]
    public async Task ShowDialog_OpensInOverlayAndReturnsClickedResult()
    {
        var (owner, host) = OwnerWithOverlay();
        var dialog = new ConfirmDialog("Usunąć?", "Na pewno?");
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        var shown = dialog.ShowDialog(owner);

        Assert.True(dialog.IsInOverlay);
        Assert.True(dialog.IsOpen);
        Assert.False(dialog.IsVisible);
        Assert.True(host.IsVisible);
        Assert.Same(dialog, host.TopDialog);
        Assert.Equal("Usunąć?", dialog.FindControl<TextBlock>("TitleText")!.Text);
        Assert.True(InHost(host, dialog.GetButton("YesButton")));

        Click(dialog.GetButton("YesButton"));
        await shown;

        Assert.True(dialog.Result);
        Assert.True(closed);
        Assert.False(dialog.IsOpen);
        Assert.False(host.HasDialogs);
        Assert.False(host.IsVisible);
    }

    [AvaloniaFact]
    public async Task ShowDialogOfT_ReturnsTypedResultAndDefaultOnClose()
    {
        var (owner, _) = OwnerWithOverlay();
        var dialog = new ModalDialog(new ModalDialogOptions
        {
            Title = "T",
            Buttons = new[] { new ModalDialogButton("A", "a", ModalButtonRole.Primary) { Result = 7 } }
        });
        var shown = dialog.ShowDialog<int>(owner);
        Click(dialog.GetButton("A"));
        Assert.Equal(7, await shown);

        var second = new ConfirmDialog("T", "M");
        var secondShown = second.ShowDialog<bool>(owner);
        second.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(await secondShown);
        Assert.Null(second.ResultValue);
    }

    [AvaloniaFact]
    public async Task EnterClicksDefaultButtonInOverlay()
    {
        var (owner, _) = OwnerWithOverlay();
        var dialog = new ConfirmDialog("T", "M");
        var shown = dialog.ShowDialog(owner);

        Press(owner, Key.Enter, PhysicalKey.Enter);

        await shown;
        Assert.True(dialog.Result);
    }

    [AvaloniaFact]
    public async Task EscapeClicksCancelButtonInOverlay()
    {
        var (owner, _) = OwnerWithOverlay();
        var dialog = new ConfirmDialog("T", "M");
        var shown = dialog.ShowDialog(owner);

        Press(owner, Key.Escape, PhysicalKey.Escape);

        await shown;
        Assert.False(dialog.Result);
        Assert.Equal(false, dialog.ResultValue);
    }

    [AvaloniaFact]
    public async Task SecondModalWaitsInQueueUntilFirstCloses()
    {
        var (owner, host) = OwnerWithOverlay();
        var first = new ConfirmDialog("1", "M");
        var second = new MessageDialog("2", "M");
        var firstShown = first.ShowDialog(owner);
        var secondShown = second.ShowDialog(owner);

        Assert.Same(first, host.TopDialog);
        Assert.True(second.IsOpen);
        Assert.False(InHost(host, second.GetButton("OkButton")));

        // Enter trafia tylko w dialog z wierzchu.
        Press(owner, Key.Enter, PhysicalKey.Enter);
        await firstShown;
        Assert.True(first.Result);
        Assert.False(secondShown.IsCompleted);
        Assert.Same(second, host.TopDialog);
        Assert.True(InHost(host, second.GetButton("OkButton")));

        Click(second.GetButton("OkButton"));
        await secondShown;
        Assert.False(host.HasDialogs);
    }

    [AvaloniaFact]
    public async Task DialogOwnedByOverlayDialogOpensOnTopWithoutQueue()
    {
        var (owner, host) = OwnerWithOverlay();
        var outer = new ConfirmDialog("1", "M");
        var outerShown = outer.ShowDialog(owner);

        var inner = new MessageDialog("2", "M");
        var innerShown = inner.ShowDialog(outer);

        Assert.True(inner.IsInOverlay);
        Assert.Same(inner, host.TopDialog);
        Assert.False(InHost(host, outer.GetButton("YesButton")));

        Click(inner.GetButton("OkButton"));
        await innerShown;
        Assert.Same(outer, host.TopDialog);
        Assert.True(InHost(host, outer.GetButton("YesButton")));

        Click(outer.GetButton("NoButton"));
        await outerShown;
        Assert.False(outer.Result);
    }

    [AvaloniaFact]
    public async Task ProgressShowDoesNotBlockQueueAndClosesFromCode()
    {
        var (owner, host) = OwnerWithOverlay();
        var progress = new UpdateProgressDialog("Mod");
        progress.Show(owner);
        Assert.True(progress.IsOpen);
        Assert.Same(progress, host.TopDialog);

        var confirm = new ConfirmDialog("T", "M");
        var shown = confirm.ShowDialog(owner);
        Assert.Same(confirm, host.TopDialog);

        Click(confirm.GetButton("YesButton"));
        await shown;
        Assert.Same(progress, host.TopDialog);

        progress.Close();
        Assert.False(progress.IsOpen);
        Assert.False(host.HasDialogs);
    }

    [AvaloniaFact]
    public void PromptInOverlayFocusesInput()
    {
        var (owner, _) = OwnerWithOverlay();
        var dialog = new PromptDialog("T", "M", "x");
        _ = dialog.ShowDialog(owner);
        Dispatcher.UIThread.RunJobs();

        Assert.Same(dialog.FindControl<TextBox>("InputTextBox"), owner.FocusManager!.GetFocusedElement());
    }

    [AvaloniaFact]
    public async Task ClosingOwnerCompletesOpenAndQueuedDialogs()
    {
        var (owner, host) = OwnerWithOverlay();
        var first = new ConfirmDialog("1", "M");
        var second = new ConfirmDialog("2", "M");
        var firstShown = first.ShowDialog<bool>(owner);
        var secondShown = second.ShowDialog<bool>(owner);

        owner.Close();
        Dispatcher.UIThread.RunJobs();

        Assert.True(firstShown.IsCompleted);
        Assert.True(secondShown.IsCompleted);
        Assert.False(await firstShown);
        Assert.False(await secondShown);
        Assert.False(host.HasDialogs);
    }

    [AvaloniaFact]
    public async Task OwnerWithoutOverlayFallsBackToWindow()
    {
        var owner = new Window();
        owner.Show();
        var dialog = new ConfirmDialog("T", "M");
        var shown = dialog.ShowDialog(owner);

        Assert.False(dialog.IsInOverlay);
        Assert.True(dialog.IsVisible);
        Assert.True(dialog.IsOpen);

        Click(dialog.GetButton("YesButton"));
        await shown;
        Assert.True(dialog.Result);
        Assert.False(dialog.IsOpen);
    }

    [AvaloniaFact]
    public void GenericDialogsKeepEnterAndEscapeButtons()
    {
        var ok = new MessageDialog("T", "M").GetButton("OkButton");
        Assert.True(ok.IsDefault);
        Assert.True(ok.IsCancel);

        var confirm = new ConfirmDialog("T", "M");
        Assert.True(confirm.GetButton("YesButton").IsDefault);
        Assert.True(confirm.GetButton("NoButton").IsCancel);

        var prompt = new PromptDialog("T", "M");
        Assert.True(prompt.GetButton("OkButton").IsDefault);
        Assert.True(prompt.GetButton("CancelButton").IsCancel);
    }
}
