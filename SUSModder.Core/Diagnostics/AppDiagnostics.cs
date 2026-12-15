using System.Threading;

namespace SUSModder.Core.Diagnostics;

/// <summary>
/// Statyczny punkt wejścia diagnostyki dla klas statycznych bez DI (SUS-38 faza 3).
/// Aplikacja ustawia <see cref="Current"/> na ten sam sink co kontener DI. Bez sinka wpis trafia do
/// Debug.WriteLine (jak dotąd), a zapis nigdy nie rzuca wyjątku. Sekrety maskuje sink plikowy.
/// </summary>
public static class AppDiagnostics
{
    private static IDiagnosticsOutput? _current;

    public static IDiagnosticsOutput? Current
    {
        get => Volatile.Read(ref _current);
        set => Volatile.Write(ref _current, value);
    }

    public static void Write(string line) => Current.TryWrite(line);
}
