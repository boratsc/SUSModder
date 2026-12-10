using System;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;

namespace SUSModder.Core.GameIntegration
{
    public partial class EpicVersionManager
    {
        /// <summary>
        /// Finalizuje uwierzytelnienie używając authorization code.
        /// Wywołuje legendary auth --code {authCode}
        /// </summary>
        /// <param name="authCode">Authorization code z Epic OAuth</param>
        /// <returns>True jeśli uwierzytelnienie się powiodło, false w przeciwnym razie</returns>
        private async Task<bool> AuthenticateWithCodeAsync(string authCode)
        {
            try
            {
                Write("Finalizowanie uwierzytelnienia z kodem autoryzacji...");

                // Kod autoryzacji jest sekretem - nie logujemy ani komendy (zawiera kod),
                // ani wyjścia procesu (legendary może je powtórzyć). Dlatego wołamy runnera
                // bezpośrednio, zamiast przez RunLegendaryCommandCoreAsync.
                var result = await _commandRunner($"auth --code {authCode}", null, null);

                if (result.ExitCode == 0)
                {
                    Write("✓ Pomyślnie uwierzytelniono z kodem autoryzacji!");
                    return true;
                }

                Write($"✗ Błąd uwierzytelnienia (exit code: {result.ExitCode})");
                return false;
            }
            catch (Exception)
            {
                Write("Błąd podczas finalizacji uwierzytelnienia.");
                return false;
            }
        }

        /// <summary>
        /// Wyciąga authorization code z różnych formatów wejściowych:
        /// - JSON response od Epic Games
        /// - Redirect URL (https://localhost/launcher/authorized?code=...)
        /// - Bezpośredni kod autoryzacji
        /// </summary>
        private string? ExtractAuthorizationCode(string input)
        {
            if (string.IsNullOrWhiteSpace(input))
                return null;

            input = input.Trim();

            // 1. Spróbuj JSON
            try
            {
                using var jsonDoc = JsonDocument.Parse(input);
                if (jsonDoc.RootElement.TryGetProperty("authorizationCode", out var codeElement))
                {
                    var code = codeElement.GetString();
                    if (!string.IsNullOrWhiteSpace(code))
                    {
                        Write("Wyciągnięto kod autoryzacji z JSON.");
                        return code;
                    }
                }
            }
            catch
            {
                // Nie jest JSON, kontynuuj
            }

            // 2. Spróbuj URL z query parameter ?code=
            if (input.Contains("?code=") || input.Contains("&code="))
            {
                try
                {
                    var codeIndex = input.IndexOf("?code=");
                    if (codeIndex < 0)
                        codeIndex = input.IndexOf("&code=");

                    if (codeIndex >= 0)
                    {
                        var startIndex = input.IndexOf('=', codeIndex) + 1;
                        var endIndex = input.IndexOf('&', startIndex);
                        var code = endIndex > startIndex
                            ? input.Substring(startIndex, endIndex - startIndex)
                            : input.Substring(startIndex);

                        if (!string.IsNullOrWhiteSpace(code))
                        {
                            Write("Wyciągnięto kod autoryzacji z redirect URL.");
                            return code.Trim();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Write($"Błąd parsowania URL: {ex.Message}");
                }
            }

            // 3. Użyj bezpośrednio jako kod (usuń whitespace i cudzysłowy)
            var cleanCode = input.Trim().Trim('"', '\'').Trim();
            // Epic authorization codes są zazwyczaj 32-znakowe hex stringi, ale akceptujmy 20-64 znaki alfanumeryczne
            if (cleanCode.Length >= 20 && cleanCode.Length <= 64 &&
                !cleanCode.Contains(" ") && !cleanCode.Contains("\n") && !cleanCode.Contains("\r"))
            {
                // Sprawdź czy to wygląda jak authorization code (alfanumeryczny)
                if (System.Text.RegularExpressions.Regex.IsMatch(cleanCode, @"^[a-zA-Z0-9]+$"))
                {
                    Write("Użyto bezpośredniego kodu autoryzacji.");
                    return cleanCode;
                }
            }

            Write("Nie udało się wyciągnąć kodu autoryzacji.");
            return null;
        }

        /// <summary>
        /// Próbuje uwierzytelnić użytkownika w Epic Games Store.
        /// Kolejność metod:
        /// 1. Import sesji z Epic Games Launcher (automatic) - legendary auth --import
        /// 2. Manual code entry z smart parser (fallback) - legendary auth --disable-webview + user input
        ///    Smart parser automatycznie wyciąga kod z JSON/URL/direct code.
        /// </summary>
        /// <returns>True jeśli uwierzytelnienie się powiodło, false w przeciwnym razie</returns>
        internal async Task<bool> AuthenticateAsync()
        {
            try
            {
                if (IsLegendaryBlocked())
                    return false;

                // === METODA 1: Próba importu sesji z Epic Games Launcher ===
                Write("Próba importu sesji z Epic Games Launcher...");

                // Wyjście procesu nie jest logowane - może zawierać dane sesji.
                var importResult = await _commandRunner("auth --import", null, null);
                string importStderr = string.Join(Environment.NewLine, importResult.StandardError);

                // Jeśli import się powiódł, zakończ
                if (importResult.ExitCode == 0
                    && !importStderr.Contains("ERROR")
                    && !importStderr.Contains("No EGS login session found"))
                {
                    Write("✓ Pomyślnie zaimportowano sesję z Epic Games Launcher");
                    return true;
                }

                // === METODA 2: Dedykowany dialog authentication (UX-friendly) ===
                Write("Import sesji nie powiódł się. Pokazuję dialog logowania...");

                // Używamy tego samego flow co legendary: /id/login?redirectUrl=<encoded>/id/api/redirect
                // (zob. legendary/api/egs.py:get_auth_url() oraz legendary issue #468).
                // Po zalogowaniu NativeWebView ładuje /id/api/redirect który zwraca JSON.
                // Wyciągamy authorizationCode z body przez InvokeScript (JavaScript injection).
                var redirectUrl = Uri.EscapeDataString(
                    "https://www.epicgames.com/id/api/redirect?clientId=34a02cf8f4414e29b15921876da36f9a&responseType=code");
                string oauthUrl = $"https://www.epicgames.com/id/login?redirectUrl={redirectUrl}";

                Write($"OAuth URL: {oauthUrl}");

                // Pokaż dedykowany dialog (async - nie blokuje UI thread)
                string? userInput = await ShowEpicAuthDialogAsync(oauthUrl);

                if (string.IsNullOrWhiteSpace(userInput))
                {
                    Write("Użytkownik anulował wprowadzanie kodu autoryzacji");
                    ShowError("Logowanie do Epic Games zostało anulowane.");
                    return false;
                }

                // Wyciągnij kod z różnych formatów (JSON, URL, bezpośredni kod)
                string? manualCode = ExtractAuthorizationCode(userInput);

                if (string.IsNullOrWhiteSpace(manualCode))
                {
                    Write("Nie udało się wyciągnąć kodu autoryzacji z podanych danych.");
                    ShowError("Nie można wyciągnąć kodu autoryzacji z podanych danych.\n\n" +
                             "Upewnij się, że wkleiłeś:\n" +
                             "- Cały JSON z przeglądarki\n" +
                             "- Lub redirect URL\n" +
                             "- Lub sam kod autoryzacji (20-64 znaki alfanumeryczne)");
                    return false;
                }

                // Użyj kodu do uwierzytelnienia
                Write("Użyto kodu autoryzacji z manual entry.");
                var authResult = await AuthenticateWithCodeAsync(manualCode);

                if (authResult)
                {
                    Write("✓ Uwierzytelnienie ręczne zakończone sukcesem!");
                    return true;
                }
                else
                {
                    ShowError("Nie udało się uwierzytelnić z podanym kodem.\n\n" +
                             "Spróbuj ponownie lub sprawdź czy kod jest poprawny.");
                    return false;
                }
            }
            catch (Exception ex)
            {
                Write($"Błąd podczas uwierzytelniania: {ex.Message}");
                ShowError($"Wystąpił błąd podczas logowania do Epic Games:\n{ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Wylogowuje użytkownika z Epic Games Store (legendary auth --delete).
        /// Usuwa zapisane dane uwierzytelniania.
        /// </summary>
        /// <returns>True jeśli wylogowanie się powiodło, false w przeciwnym razie</returns>
        public async Task<bool> LogoutAsync()
        {
            try
            {
                if (IsLegendaryBlocked())
                    return false;

                if (!File.Exists(legendaryPath))
                {
                    Write("Legendary.exe nie znaleziony.");
                    ShowError("Legendary.exe nie został znaleziony. Nie można wylogować.");
                    return false;
                }

                Write("Wylogowywanie z Epic Games Store...");

                var psi = new ProcessStartInfo
                {
                    FileName = legendaryPath,
                    Arguments = "auth --delete",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                using var tracked = await StartTrackedLegendaryAsync(psi);
                var process = tracked?.Process;
                if (process == null)
                {
                    Write("Nie udało się uruchomić legendary.exe");
                    ShowError("Nie udało się uruchomić procesu wylogowywania.");
                    return false;
                }

                var result = await ReadLegendaryProcessAsync(process, TimeSpan.FromSeconds(30));
                if (result.TimedOut)
                    return false;
                var stderr = result.Stderr;

                if (result.ExitCode == 0)
                {
                    Write("✓ Pomyślnie wylogowano z Epic Games Store");
                    return true;
                }
                else
                {
                    Write($"✗ Błąd wylogowywania (kod {result.ExitCode}).");
                    // Nawet jeśli zwróci błąd, często działa (np. gdy już byliśmy wylogowani)
                    if (stderr.Contains("No saved credentials") || stderr.Contains("not logged in"))
                    {
                        Write("Użytkownik nie był zalogowany - traktowane jako sukces");
                        return true;
                    }
                    return false;
                }
            }
            catch (Exception ex)
            {
                Write($"Błąd podczas wylogowywania: {ex.Message}");
                ShowError($"Wystąpił błąd podczas wylogowywania z Epic Games:\n{ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Loguje użytkownika do Epic Games Store.
        /// Publiczna wersja AuthenticateAsync do wywołania z UI.
        /// </summary>
        /// <returns>True jeśli logowanie się powiodło, false w przeciwnym razie</returns>
        public async Task<bool> LoginAsync()
        {
            if (!File.Exists(legendaryPath))
            {
                Write("Legendary.exe nie znaleziony.");
                ShowError("Legendary.exe nie został znaleziony. Nie można zalogować.");
                return false;
            }

            return await AuthenticateAsync();
        }
    }
}
