using System.Text.Json;

namespace SUSModder.Core.Utilities;

/// <summary>
/// Wspólne presety System.Text.Json (SUS-47): czytelny zapis plików i tolerancyjny odczyt.
/// Instancje współdzielone — nie mutować po pierwszym użyciu.
/// </summary>
internal static class JsonPresets
{
    internal static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    internal static readonly JsonSerializerOptions CaseInsensitive = new() { PropertyNameCaseInsensitive = true };
}
