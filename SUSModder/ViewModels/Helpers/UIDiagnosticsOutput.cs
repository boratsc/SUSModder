using System;
using Avalonia.Threading;
using SUSModder.Core.Diagnostics;

namespace SUSModder.ViewModels.Helpers
{
    /// <summary>
    /// Wyjście diagnostyczne dla operacji w UI, przekazuje komunikaty do UI thread
    /// </summary>
    public class UIDiagnosticsOutput : IDiagnosticsOutput
    {
        private readonly Action<string> _messageCallback;
        private readonly bool _marshalToUiThread;

        /// <param name="messageCallback">Odbiorca komunikatu.</param>
        /// <param name="marshalToUiThread">
        /// true (domyślnie): callback idzie przez Dispatcher.UIThread (bezpieczne dla kodu dotykającego UI).
        /// false: callback jest wołany na wątku wywołującym; tylko dla thread-safe sinków (np. AppDiagnostics.Write).
        /// </param>
        public UIDiagnosticsOutput(Action<string> messageCallback, bool marshalToUiThread = true)
        {
            _messageCallback = messageCallback;
            _marshalToUiThread = marshalToUiThread;
        }

        public void Write(string message)
        {
            if (_marshalToUiThread)
                Dispatcher.UIThread.InvokeAsync(() => _messageCallback(message));
            else
                _messageCallback(message);
        }
    }
}
