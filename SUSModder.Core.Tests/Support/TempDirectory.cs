namespace SUSModder.Core.Tests.Support;

/// <summary>
/// Katalog tymczasowy tworzony na czas jednego testu i kasowany w <see cref="Dispose"/>.
/// Zastępuje ręcznie powtarzany wzorzec <c>Path.Combine(Path.GetTempPath(), …, Guid…)</c>
/// + <c>CreateDirectory</c> + <c>try/catch Delete</c> rozsiany po klasach testowych (SUS-42).
/// </summary>
public sealed class TempDirectory : IDisposable
{
    public TempDirectory(string? prefix = null)
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "SUSModder.Core.Tests",
            (prefix ?? "test") + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    /// <summary>Pełna ścieżka katalogu.</summary>
    public string Path { get; }

    public void Dispose()
    {
        try
        {
            if (!Directory.Exists(Path))
                return;

            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // Pozostałość w katalogu tymczasowym testów nie jest powodem obalenia testu.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
