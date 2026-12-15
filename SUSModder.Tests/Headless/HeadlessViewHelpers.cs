using Avalonia.Controls;
using Avalonia.LogicalTree;

namespace SUSModder.Tests.Headless;

/// <summary>Wspólne pomocniki widoków headless (SUS-70): hostowanie w oknie i wyszukiwanie po logicznym drzewie.</summary>
internal static class HeadlessViewHelpers
{
    public static Window Host(Control view)
    {
        var window = new Window { Content = view };
        window.Show();
        return window;
    }

    public static IEnumerable<T> All<T>(Control root) where T : Control =>
        root.GetLogicalDescendants().OfType<T>();

    public static IEnumerable<string?> Texts(Control root) => All<TextBlock>(root).Select(t => t.Text);

    public static TextBlock ByClass(Control root, string cssClass, int index = 0) =>
        All<TextBlock>(root).Where(t => t.Classes.Contains(cssClass)).ElementAt(index);

    /// <summary>Przycisk po komendzie z VM: dowodzi, że binding Command trafia w tę właśnie komendę.</summary>
    public static Button ButtonFor(Control root, System.Windows.Input.ICommand command) =>
        All<Button>(root).Single(b => ReferenceEquals(b.Command, command));

    /// <summary>Button.Click nie wykonuje Command (robi to OnClick), więc wykonujemy komendę przycisku wprost.</summary>
    public static void Press(Button button)
    {
        Assert.NotNull(button.Command);
        Assert.True(button.Command!.CanExecute(button.CommandParameter));
        button.Command.Execute(button.CommandParameter);
    }
}
