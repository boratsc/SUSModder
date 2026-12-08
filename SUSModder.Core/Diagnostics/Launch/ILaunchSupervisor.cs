namespace SUSModder.Core.Diagnostics.Launch;

/// <summary>
/// Dane potrzebne do uruchomienia moda – przekazywane z UI/ViewModel do LaunchSupervisor.
/// </summary>
public sealed class LaunchContext
{
    /// <summary>ID moda z katalogu.</summary>
    public int ModId { get; set; }

    /// <summary>Nazwa moda.</summary>
    public string ModName { get; set; } = string.Empty;

    /// <summary>Typ moda (full, dll, Vanilla).</summary>
    public string ModType { get; set; } = string.Empty;

    /// <summary>Platforma gry (steam, epic).</summary>
    public string PlatformMode { get; set; } = string.Empty;

    /// <summary>Ścieżka instalacji moda.</summary>
    public string InstallPath { get; set; } = string.Empty;

    /// <summary>Ścieżka do Among Us.exe.</summary>
    public string ExePath { get; set; } = string.Empty;

    /// <summary>Argumenty wiersza poleceń dla Among Us.exe (opcjonalne).</summary>
    public string? Arguments { get; set; }

    /// <summary>Czy SUStats/api_set.json ma być utworzone przed startem.</summary>
    public bool EnableSUStats { get; set; }

    /// <summary>Czy launch był wywołany z uprawnieniami administratora.</summary>
    public bool WasRunAsAdmin { get; set; }
}
