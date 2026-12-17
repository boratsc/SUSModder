namespace SUSModder.Core.Utilities;

/// <summary>
/// Postęp operacji ekstrakcji archiwum.
/// </summary>
/// <param name="BytesExtracted">Liczba bajtów już rozpakowanych.</param>
/// <param name="TotalBytes">Całkowity rozmiar (0 jeśli nieznany, np. dla 7z solid archive).</param>
/// <param name="CurrentFile">Nazwa aktualnie rozpakowywanego pliku (opcjonalne).</param>
/// <param name="PercentComplete">Procent ukończenia (0-100) od SharpCompress, jeśli dostępny.</param>
public record ExtractionProgress(
    long BytesExtracted,
    long TotalBytes,
    string? CurrentFile = null,
    double? PercentComplete = null);
