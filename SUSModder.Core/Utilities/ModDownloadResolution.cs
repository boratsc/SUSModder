namespace SUSModder.Core.Utilities;

public sealed class ModDownloadResolution
{
    public required string Url { get; init; }
    public string? ExpectedSha256 { get; init; }

    /// <summary>
    /// Zaufany origin backendu (scheme://host:port), z którego pochodzi <see cref="Url"/>.
    /// Migawka skonfigurowanego źródła z chwili rozwiązania — nie globalny provider ponownie.
    /// </summary>
    public string? BackendBaseUrl { get; init; }

    /// <summary>
    /// Ustawiane tylko przez resolver dla URL-i zbudowanych przez własny backend. Wartość
    /// "true" nie wystarcza: ModManager i tak sprawdza, że <see cref="Url"/> leży na
    /// <see cref="BackendBaseUrl"/>. URL bez potwierdzonego pochodzenia backendowego nie
    /// dostaje tokenu pobierania w nagłówku Authorization (wyciek sekretu do obcych hostów).
    /// </summary>
    public bool SendDownloadToken { get; init; }

    /// <summary>
    /// Pełna decyzja o wysyłce tokenu: flaga resolvera + URL i zaufany backend muszą
    /// pochodzić z tej samej migawki, być poprawnymi HTTPS z identycznym scheme/host/port.
    /// </summary>
    public bool AllowsDownloadToken() =>
        SendDownloadToken
        && ModDownloadOriginPolicy.TryGetOrigin(Url, out var urlOrigin)
        && ModDownloadOriginPolicy.TryGetOrigin(BackendBaseUrl, out var backendOrigin)
        && string.Equals(urlOrigin, backendOrigin, System.StringComparison.Ordinal);
}

/// <summary>
/// Twarda granica tokenu pobierania: HTTPS, ten sam origin co skonfigurowany backend,
/// bez userinfo. Używana w ModManager tuż przed wysyłką nagłówka.
/// </summary>
public static class ModDownloadOriginPolicy
{
    /// <summary>
    /// Origin "scheme://host:port" z normalizacją domyślnych portów. Tylko poprawne
    /// absolutne URI HTTPS bez userinfo; inaczej false (token nie jest wysyłany).
    /// </summary>
    public static bool TryGetOrigin(string? url, out string origin)
    {
        origin = string.Empty;
        if (string.IsNullOrWhiteSpace(url) ||
            !System.Uri.TryCreate(url, System.UriKind.Absolute, out var uri) ||
            uri.Scheme != System.Uri.UriSchemeHttps ||
            !string.IsNullOrEmpty(uri.UserInfo) ||
            string.IsNullOrEmpty(uri.Host))
        {
            return false;
        }

        origin = uri.GetLeftPart(System.UriPartial.Authority);
        return true;
    }

    /// <summary>
    /// Jedyna decyzja wysyłki: HTTPS, brak userinfo i identyczny origin z backendem.
    /// </summary>
    public static bool AllowsDownloadToken(string? url, string? backendBaseUrl) =>
        TryGetOrigin(url, out var urlOrigin) && TryGetOrigin(backendBaseUrl, out var backendOrigin)
        && string.Equals(urlOrigin, backendOrigin, System.StringComparison.Ordinal);
}
