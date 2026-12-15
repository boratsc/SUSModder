using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.LogicalTree;
using SUSModder.Views;

namespace SUSModder.Tests.Headless;

/// <summary>SUS-70: okna komunikatów i prosty prompt - tytuł/treść, bindingi, kliknięcia i wynik.</summary>
public sealed class SimpleMessageDialogsHeadlessTests : HeadlessViewTestBase
{
    private static T Find<T>(Control root, string name) where T : Control =>
        root.FindControl<T>(name) ?? throw new InvalidOperationException($"Brak kontrolki {name}");

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static Button FindButtonByContent(Control root, string content) =>
        root.GetLogicalDescendants().OfType<Button>().Single(b => Equals(b.Content, content));

    [AvaloniaFact]
    public void MessageDialog_ShowsTitleMessageAndOkButton_OkCloses()
    {
        var dialog = new MessageDialog("Błąd", "Coś poszło nie tak");
        dialog.Show();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        Assert.Equal("Błąd", dialog.Title);
        Assert.Equal("Coś poszło nie tak", Find<TextBlock>(dialog, "MessageText").Text);

        var ok = dialog.GetLogicalDescendants().OfType<Button>().Single();
        Assert.Equal("UI.Buttons.OK", ok.Content);

        Click(ok);
        Dispatcher.UIThread.RunJobs();

        Assert.True(closed);
    }

    [AvaloniaFact]
    public void NoUpdateDialog_ShowsTitleVersionAndOkCloses()
    {
        var dialog = new NoUpdateDialog("4.1.0");
        dialog.Show();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        Assert.Equal("Updates.UpdateAvailable", dialog.Title);
        Assert.Equal("4.1.0", Find<TextBlock>(dialog, "CurrentVersionText").Text);
        Assert.Equal("UI.Buttons.OK", Find<Button>(dialog, "OkButton").Content);

        Click(Find<Button>(dialog, "OkButton"));
        Dispatcher.UIThread.RunJobs();

        Assert.True(closed);
    }

    [AvaloniaFact]
    public void PromptDialog_BindsTitleMessageAndDefaultInput()
    {
        var dialog = new PromptDialog("Nazwa", "Podaj nazwę", "domyślna");
        dialog.Show();

        Assert.Equal("Nazwa", dialog.Title);
        Assert.Equal("Nazwa", dialog.DialogTitle);
        Assert.Equal("Podaj nazwę", dialog.Message);
        Assert.Equal("domyślna", Find<TextBox>(dialog, "InputTextBox").Text);
    }

    [AvaloniaFact]
    public void PromptDialog_OkReadsTextBoxIntoInputText()
    {
        var dialog = new PromptDialog("T", "M", "stara");
        dialog.Show();

        Find<TextBox>(dialog, "InputTextBox").Text = "nowa";
        Click(FindButtonByContent(dialog, "UI.Buttons.OK"));
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("nowa", dialog.InputText);
        Assert.True(dialog.DialogResult);
    }

    [AvaloniaFact]
    public void PromptDialog_CancelSetsResultFalse()
    {
        var dialog = new PromptDialog("T", "M");
        dialog.Show();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        Click(FindButtonByContent(dialog, "UI.Buttons.Cancel"));
        Dispatcher.UIThread.RunJobs();

        Assert.False(dialog.DialogResult);
        Assert.True(closed);
    }
}
