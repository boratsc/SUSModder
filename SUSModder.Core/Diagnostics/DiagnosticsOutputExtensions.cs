using System;
using System.Diagnostics;

namespace SUSModder.Core.Diagnostics;

public static class DiagnosticsOutputExtensions
{
    /// <summary>
    /// Zapis błędu/ostrzeżenia, który nigdy nie rzuca wyjątku (log nie może zmienić przepływu).
    /// Bez sinka zachowuje dotychczasowy ślad Debug.WriteLine (SUS-38).
    /// </summary>
    public static void TryWrite(this IDiagnosticsOutput? sink, string line)
    {
        if (sink == null)
        {
            Debug.WriteLine(line); // diag-fallback
            return;
        }

        try { sink.Write(line); }
        catch (Exception ex) { Debug.WriteLine($"[Diagnostics] Zapis do sinka nie powiódł się: {ex.Message}"); } // diag-fallback
    }
}
