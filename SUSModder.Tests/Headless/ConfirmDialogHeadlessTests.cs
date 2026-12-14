using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SUSModder.Views;

namespace SUSModder.Tests.Headless;

/// <summary>SUS-70: dowody, że widoki z axaml da się załadować i obsłużyć w Avalonia.Headless.</summary>
public sealed class ConfirmDialogHeadlessTests : HeadlessViewTestBase
{
    private static T Find<T>(Control root, string name) where T : Control =>
        root.FindControl<T>(name) ?? throw new InvalidOperationException($"Brak kontrolki {name}");

    private static ConfirmDialog Open(string title = "Tytuł", string message = "Treść")
    {
        var dialog = new ConfirmDialog(title, message);
        dialog.Show();
        return dialog;
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public void ShowsTitleAndMessage()
    {
        var dialog = Open("Usunąć?", "Na pewno?");
        Assert.Equal("Usunąć?", dialog.Title);
        Assert.Equal("Usunąć?", Find<TextBlock>(dialog, "TitleText").Text);
        Assert.Equal("Na pewno?", Find<TextBlock>(dialog, "MessageText").Text);
        Assert.True(dialog.IsVisible);
    }

    [AvaloniaFact]
    public void ButtonsUseLocalizedBindings()
    {
        var dialog = Open();
        Assert.Equal("UI.Buttons.Yes", Find<Button>(dialog, "YesButton").Content);
        Assert.Equal("UI.Buttons.No", Find<Button>(dialog, "NoButton").Content);
    }

    [AvaloniaFact]
    public void ButtonTextOverridesReplaceContent()
    {
        var dialog = Open();
        dialog.OkButtonText = "Usuń";
        dialog.CancelButtonText = "Zostaw";
        Assert.Equal("Usuń", Find<Button>(dialog, "YesButton").Content);
        Assert.Equal("Zostaw", Find<Button>(dialog, "NoButton").Content);
    }

    [AvaloniaFact]
    public void YesClickSetsResultTrueAndClosesWindow()
    {
        var dialog = Open();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        Click(Find<Button>(dialog, "YesButton"));
        Dispatcher.UIThread.RunJobs();

        Assert.True(dialog.Result);
        Assert.True(closed);
    }

    [AvaloniaFact]
    public void NoClickSetsResultFalseAndClosesWindow()
    {
        var dialog = Open();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        Click(Find<Button>(dialog, "NoButton"));
        Dispatcher.UIThread.RunJobs();

        Assert.False(dialog.Result);
        Assert.True(closed);
    }

    [AvaloniaFact]
    public void TextBindingFollowsViewModelChanges()
    {
        var vm = new Vm { Text = "a" };
        var block = new TextBlock { DataContext = vm };
        block.Bind(TextBlock.TextProperty, new Avalonia.Data.Binding(nameof(Vm.Text)));
        var window = new Window { Content = block };
        window.Show();

        Assert.Equal("a", block.Text);
        vm.Text = "b";
        Assert.Equal("b", block.Text);
    }

    private sealed class Vm : INotifyPropertyChanged
    {
        private string _text = "";
        public event PropertyChangedEventHandler? PropertyChanged;
        public string Text
        {
            get => _text;
            set { _text = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text))); }
        }
    }
}
