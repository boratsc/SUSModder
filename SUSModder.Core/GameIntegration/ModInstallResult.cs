namespace SUSModder.Core.GameIntegration;

public sealed class ModInstallResult
{
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }

    /// <summary>
    /// Maszynowy kod błędu (<see cref="SUSModder.Core.Utilities.DownloadVerificationCodes"/>).
    /// UI mapuje go na zlokalizowany komunikat, więc Core nie musi znać języka użytkownika.
    /// </summary>
    public string? ErrorCode { get; init; }

    public IReadOnlyList<string> LogLines { get; init; } = [];

    public static ModInstallResult Succeeded(IReadOnlyList<string>? logLines = null) => new()
    {
        Success = true,
        LogLines = logLines ?? []
    };

    public static ModInstallResult Failed(string errorMessage, IReadOnlyList<string>? logLines = null, string? errorCode = null) => new()
    {
        Success = false,
        ErrorMessage = errorMessage,
        ErrorCode = errorCode,
        LogLines = logLines ?? []
    };

    public string GetLogText() => LogLines.Count == 0
        ? string.Empty
        : string.Join(Environment.NewLine, LogLines);
}
