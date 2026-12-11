namespace SUSModder.Core.Data;

/// <summary>
/// Znaczniki nieudanej migracji schematu przekazywane z <see cref="DatabaseService"/> do diagnostyki
/// startowej (SUS-40). Wyłącznie stałe etykiety i liczba – bez ścieżek, tekstów ani danych użytkownika.
/// </summary>
public static class MigrationFailureInfo
{
    /// <summary>Udokumentowany klucz w <see cref="Exception.Data"/>. Jawnie rozpoznawany przez App.</summary>
    public const string ExceptionDataKey = "SUSModder.MigrationFailure.Version";

    /// <summary>
    /// Znacznik nieudanego bootstrapu schematu – tworzenia bazy tabel i wersji początkowej, wykonywanego
    /// przed migracjami numerowanymi (dla dowolnej wersji wejściowej). To nie jest migracja v1, więc
    /// świadomie nie niesie żadnego numeru wersji.
    /// </summary>
    public const string BootstrapExceptionDataKey = "SUSModder.MigrationFailure.Bootstrap";

    /// <summary>Dopuszczalny zakres numerowanych migracji.</summary>
    internal const int MinVersion = 2;
    internal const int MaxVersion = DatabaseService.LatestSchemaVersion;

    /// <summary>Best-effort znacznik numeru na wyjątku; nigdy nie rzuca i nie nadpisuje istniejącej wartości.</summary>
    public static void Mark(Exception exception, int version)
    {
        if (!IsKnownVersion(version))
            return;
        try
        {
            if (!exception.Data.Contains(ExceptionDataKey))
                exception.Data[ExceptionDataKey] = version;
        }
        catch { /* metadane nie mogą maskować pierwotnego wyjątku */ }
    }

    /// <summary>Best-effort znacznik bootstrapu na wyjątku; nigdy nie rzuca i nie nadpisuje istniejącej wartości.</summary>
    public static void MarkBootstrap(Exception exception) => MarkFlag(exception, BootstrapExceptionDataKey);

    /// <summary>Zwraca wersję tylko dla dokładnie udokumentowanego klucza i int w poprawnym zakresie.</summary>
    public static bool TryGetVersion(Exception? exception, out int version)
    {
        version = 0;
        var data = exception?.Data;
        if (data == null || !data.Contains(ExceptionDataKey) || data[ExceptionDataKey] is not int value)
            return false;
        if (!IsKnownVersion(value))
            return false;
        version = value;
        return true;
    }

    /// <summary><c>true</c> gdy wyjątek niesie dokładnie udokumentowany znacznik bootstrapu.</summary>
    public static bool IsBootstrapFailure(Exception? exception)
    {
        var data = exception?.Data;
        return data != null && data.Contains(BootstrapExceptionDataKey) && data[BootstrapExceptionDataKey] is true;
    }

    private static void MarkFlag(Exception exception, string key)
    {
        try
        {
            if (!exception.Data.Contains(key))
                exception.Data[key] = true;
        }
        catch { /* metadane nie mogą maskować pierwotnego wyjątku */ }
    }

    private static bool IsKnownVersion(int version) => version >= MinVersion && version <= MaxVersion;
}
