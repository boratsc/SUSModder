using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using SUSModder.Views;

namespace SUSModder.Tests.Headless;

/// <summary>SUS-50: wspólny ModalDialog używany wprost (przyszłe dialogi): wynik, pola wyboru, własna obsługa, wiersz info.</summary>
public sealed class ModalDialogHeadlessTests : HeadlessViewTestBase
{
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static ModalDialogOptions Options(params ModalDialogButton[] buttons) => new()
    {
        WindowTitle = "Okno",
        Title = "Tytuł",
        Message = "Treść",
        Buttons = buttons
    };

    [AvaloniaFact]
    public async Task ShowDialogReturnsResultOfClickedButton()
    {
        var owner = new Window();
        owner.Show();
        var dialog = new ModalDialog(Options(
            new ModalDialogButton("A", "a", ModalButtonRole.Primary) { Result = 1 },
            new ModalDialogButton("B", "b", ModalButtonRole.Secondary) { Result = 2 }));
        var shown = dialog.ShowDialog<int>(owner);

        Click(dialog.GetButton("B"));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(2, await shown);
        Assert.Equal(2, dialog.ResultValue);
        Assert.Equal("Okno", dialog.Title);
        Assert.Equal("Tytuł", dialog.FindControl<TextBlock>("TitleText")!.Text);
        Assert.Equal("Treść", dialog.FindControl<TextBlock>("MessageText")!.Text);
    }

    [AvaloniaFact]
    public void CheckBoxStateIsReadableAfterClose()
    {
        var remember = new ModalDialogCheckBox("RememberCheckBox", "Zapamiętaj");
        var options = new ModalDialogOptions
        {
            Title = "T",
            CheckBoxes = new[] { remember },
            Buttons = new[] { new ModalDialogButton("Ok", "OK", ModalButtonRole.Primary) { Result = true } }
        };
        var dialog = new ModalDialog(options);
        dialog.Show();

        var box = dialog.FindControl<CheckBox>("RememberCheckBox")!;
        Assert.Equal("Zapamiętaj", box.Content);
        box.IsChecked = true;
        Click(dialog.GetButton("Ok"));
        Dispatcher.UIThread.RunJobs();

        Assert.True(remember.IsChecked);
        Assert.Equal(true, dialog.ResultValue);
    }

    [AvaloniaFact]
    public void OnClickHandlerRunsWithoutClosing()
    {
        var calls = 0;
        var dialog = new ModalDialog(Options(
            new ModalDialogButton("Go", "go", ModalButtonRole.Primary) { OnClick = _ => { calls++; return Task.CompletedTask; } }));
        dialog.Show();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        Click(dialog.GetButton("Go"));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(1, calls);
        Assert.False(closed);
        Assert.Null(dialog.ResultValue);
    }

    [AvaloniaFact]
    public void NoIconAndNoButtonsMeansNoIconCircleAndNoActions()
    {
        var dialog = new ModalDialog(new ModalDialogOptions { Title = "T" });
        dialog.Show();

        Assert.DoesNotContain(dialog.GetLogicalDescendants().OfType<Border>(), b => b.Classes.Contains("modal-icon"));
        Assert.Empty(dialog.GetLogicalDescendants().OfType<Button>());
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void InfoRowStaysHiddenWhenLoaderFailsOrReturnsNull(bool fail)
    {
        var dialog = new ModalDialog(new ModalDialogOptions
        {
            Title = "T",
            InfoLoader = () => fail ? throw new IOException("brak dostępu") : Task.FromResult<string?>(null)
        });
        dialog.Show();

        for (var i = 0; i < 20; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }

        Assert.False(dialog.FindControl<Border>("SizeInfoBorder")!.IsVisible);
    }

    [AvaloniaFact]
    public void ProgressUpdatesPercentAndFill()
    {
        var dialog = new ModalDialog(new ModalDialogOptions { Title = "T", ShowProgress = true, ProgressTrackWidth = 200 });
        dialog.Show();

        dialog.SetProgress(25);

        Assert.Equal("25%", dialog.FindControl<TextBlock>("BigPercentText")!.Text);
        Assert.Equal("25%", dialog.FindControl<TextBlock>("PercentText")!.Text);
        Assert.Equal(50, dialog.FindControl<Border>("ProgressFill")!.Width);
    }
}
