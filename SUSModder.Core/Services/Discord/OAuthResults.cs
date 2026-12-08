namespace SUSModder.Core.Services.Discord;

/// <summary>
/// Wynik rozpoczęcia flow OAuth. Zawiera URL do otwarcia w przeglądarce oraz dane potrzebne do dokończenia flow.
/// </summary>
/// <param name="AuthUrl">URL do otwarcia w przeglądarce (Discord OAuth authorize)</param>
/// <param name="Port">Port lokalnego serwera nasłuchującego na callback</param>
/// <param name="CodeVerifier">Code verifier do weryfikacji PKCE (wymagany przy wymianie kodu na token)</param>
/// <param name="State">OAuth state parameter do weryfikacji CSRF</param>
public record OAuthStartResult(string AuthUrl, int Port, string CodeVerifier, string State);

/// <summary>
/// Wynik zakończenia flow OAuth — wymiany kodu na token.
/// </summary>
/// <param name="Success">Czy operacja się powiodła</param>
/// <param name="ErrorMessage">Komunikat błędu (jeśli Success = false)</param>
public record OAuthCompleteResult(bool Success, string? ErrorMessage);
