using System.Threading.Tasks;
using Avalonia.Controls;
using SUSModder.ViewModels;
using SUSModder.Views;

namespace SUSModder.Services;

/// <summary>
/// Wspólny host dialogów dla widoków: dialog inline w MainWindowViewModel, a bez niego
/// okno modalne na <paramref name="owner"/> (bez właściciela: brak dialogu, odmowa/null).
/// </summary>
internal static class DialogHost
{
    /// <summary>ViewModel okna głównego, jeśli okno główne go posiada.</summary>
    public static MainWindowViewModel? GetMainWindowViewModel() =>
        (Desktop.GetMainWindow() as MainWindow)?.DataContext as MainWindowViewModel;

    public static async Task ShowMessageAsync(MainWindowViewModel? vm, Window? owner, string title, string message)
    {
        if (vm != null)
        {
            await vm.ShowInlineMessageAsync(title, message);
            return;
        }

        if (owner != null)
            await new MessageDialog(title, message).ShowDialog(owner);
    }

    public static async Task<bool> ShowConfirmAsync(MainWindowViewModel? vm, Window? owner, string title, string message)
    {
        if (vm != null)
            return await vm.ShowInlineConfirmAsync(title, message);

        if (owner == null)
            return false;

        var dialog = new ConfirmDialog(title, message);
        await dialog.ShowDialog(owner);
        return dialog.Result;
    }

    public static async Task<string?> ShowPromptAsync(MainWindowViewModel? vm, Window? owner, string title, string message)
    {
        if (vm != null)
            return await vm.ShowInlinePromptAsync(title, message);

        if (owner == null)
            return null;

        var dialog = new PromptDialog(title, message);
        await dialog.ShowDialog(owner);
        return dialog.DialogResult ? dialog.InputText : null;
    }
}
