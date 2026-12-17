using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Services;
using SUSModder.Views;
using Avalonia.Threading;
using System.Threading.Tasks;

namespace SUSModder.ViewModels.Helpers
{
    /// <summary>
    /// Adapter dla interakcji użytkownika w kontekście operacji Epic Games
    /// </summary>
    public class EpicUserInteractionAdapter : IEpicUserInteraction
    {
        private readonly UserInteractionService _userInteractionService;

        public EpicUserInteractionAdapter(UserInteractionService userInteractionService)
        {
            _userInteractionService = userInteractionService;
        }

        public bool Confirm(string message)
        {
            AppDiagnostics.Write($"🔍 DEBUG: EpicUserInteractionAdapter.Confirm called with: {message}");
            AppDiagnostics.Write($"[EpicUserInteractionAdapter] Auto-confirm: {message}");
            return true;
        }

        public void ShowError(string message)
        {
            AppDiagnostics.Write($"🔍 DEBUG: EpicUserInteractionAdapter.ShowError called with: {message}");
            AppDiagnostics.Write($"[EpicUserInteractionAdapter] Error: {message}");
        }

        public string? Prompt(string message, string title = "")
        {
            AppDiagnostics.Write($"🔍 DEBUG: EpicUserInteractionAdapter.Prompt called with: {message}");
            return _userInteractionService.Prompt(message, title);
        }

        public async Task<string?> ShowEpicAuthDialogAsync(string browserUrl)
        {
            AppDiagnostics.Write($"🔍 DEBUG: EpicUserInteractionAdapter.ShowEpicAuthDialogAsync called with URL: {browserUrl}");

            // WAŻNE: Sprawdź czy jesteśmy na UI thread
            if (Dispatcher.UIThread.CheckAccess())
            {
                // Już jesteśmy na UI thread - wywołaj bezpośrednio (async)
                AppDiagnostics.Write($"🔍 DEBUG: Already on UI thread - showing dialog directly");

                var dialog = new EpicAuthDialog(browserUrl);

                // Znajdź główne okno jako parent
                var mainWindow = Avalonia.Application.Current?.ApplicationLifetime is
                    Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
                    ? desktop.MainWindow
                    : null;

                // ShowDialog jest async - await bezpośrednio (nie blokujemy message loop!)
                var dialogResult = mainWindow != null
                    ? await dialog.ShowDialog<bool?>(mainWindow)
                    : await dialog.ShowDialog<bool?>(dialog);

                if (dialogResult == true && dialog.DataContext is EpicAuthDialogViewModel vm)
                {
                    AppDiagnostics.Write($"🔍 DEBUG: Dialog returned result");
                    return vm.Result;
                }

                AppDiagnostics.Write($"🔍 DEBUG: Dialog cancelled or no result");
                return null;
            }
            else
            {
                // Nie jesteśmy na UI thread - użyj Dispatcher (async)
                AppDiagnostics.Write($"🔍 DEBUG: Not on UI thread - using Dispatcher");

                return await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    var dialog = new EpicAuthDialog(browserUrl);

                    var mainWindow = Avalonia.Application.Current?.ApplicationLifetime is
                        Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
                        ? desktop.MainWindow
                        : null;

                    var dialogResult = mainWindow != null
                        ? await dialog.ShowDialog<bool?>(mainWindow)
                        : await dialog.ShowDialog<bool?>(dialog);

                    if (dialogResult == true && dialog.DataContext is EpicAuthDialogViewModel vm)
                    {
                        AppDiagnostics.Write($"🔍 DEBUG: Dialog returned result from Dispatcher");
                        return vm.Result;
                    }

                    AppDiagnostics.Write($"🔍 DEBUG: Dialog cancelled from Dispatcher");
                    return null;
                });
            }
        }
    }
}
