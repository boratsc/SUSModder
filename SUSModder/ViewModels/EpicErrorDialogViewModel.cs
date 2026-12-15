using SUSModder.Core.Diagnostics;
using ReactiveUI;
using System;
using System.Reactive;
using System.Threading.Tasks;
using Avalonia.Input.Platform;

namespace SUSModder.ViewModels
{
    /// <summary>
    /// Okno błędu uruchomienia przez Epic. Zamknięcie zgłasza zdarzeniem <see cref="CloseRequested"/>:
    /// zamyka dialog (ModalDialog w nakładce albo okno), nie referencja do Window.
    /// </summary>
    public class EpicErrorDialogViewModel : ViewModelBase
    {
        private readonly Func<IClipboard?> _clipboard;
        private string _modName;
        private string _logContent;

        /// <param name="clipboard">Schowek okna, w którym dialog jest pokazany (główne okno albo okno dialogu).</param>
        public EpicErrorDialogViewModel(string modName, string logContent, Func<IClipboard?> clipboard)
        {
            _modName = modName;
            _logContent = logContent;
            _clipboard = clipboard;

            CopyLogCommand = ReactiveCommand.CreateFromTask(CopyLogAsync);
            CloseCommand = ReactiveCommand.Create(() => CloseRequested?.Invoke(this, EventArgs.Empty));
        }

        public event EventHandler? CloseRequested;

        public string ModName
        {
            get => _modName;
            set => this.RaiseAndSetIfChanged(ref _modName, value);
        }

        public string LogContent
        {
            get => _logContent;
            set => this.RaiseAndSetIfChanged(ref _logContent, value);
        }

        public ReactiveCommand<Unit, Unit> CopyLogCommand { get; }
        public ReactiveCommand<Unit, Unit> CloseCommand { get; }

        private async Task CopyLogAsync()
        {
            try
            {
                var clipboard = _clipboard();
                if (clipboard != null)
                {
                    await clipboard.SetTextAsync(LogContent);
                    AppDiagnostics.Write("Log skopiowany do schowka");
                }
                else
                {
                    AppDiagnostics.Write("Nie można uzyskać dostępu do schowka");
                }
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"Błąd kopiowania do schowka: {ex.Message}");
            }
        }
    }
}
