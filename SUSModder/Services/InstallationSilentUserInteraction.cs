using SUSModder.Core.Diagnostics;
using System.Collections.Generic;
using System.Threading.Tasks;
using SUSModder.Core.Models;
using SUSModder.Core.Services.Localization;
using SUSModder.Core.Utilities;

namespace SUSModder.Services
{
    /// <summary>
    /// Implementacja IUserInteraction dla automatycznych instalacji z obsługą retry
    /// </summary>
    public class InstallationSilentUserInteraction : IUserInteraction
    {
        private readonly Dictionary<string, int> _retryCounters = new();
        private const int MAX_RETRIES = 3;

        public bool Confirm(string message, string title = "")
        {
            AppDiagnostics.Write($"[Installation] Confirm request: {message}");

            // Pytania o ponowienie rozpoznajemy po szablonach z lokalizacji (działa w każdym języku), a nie po słowach w komunikacie.
            var retry = ClassifyRetry(message);
            if (retry is { } kind)
            {
                string errorKey = kind.Key;

                if (!_retryCounters.ContainsKey(errorKey))
                    _retryCounters[errorKey] = 0;

                _retryCounters[errorKey]++;

                if (_retryCounters[errorKey] <= MAX_RETRIES)
                {
                    AppDiagnostics.Write($"[Installation] Auto-retry {_retryCounters[errorKey]}/{MAX_RETRIES} for: {errorKey}");
                    return true; // Spróbuj ponownie
                }
                else
                {
                    AppDiagnostics.Write($"[Installation] Max retries reached for: {errorKey}");
                    // Rzuć wyjątek żeby przerwać instalację i pokazać błąd użytkownikowi
                    throw new System.InvalidOperationException($"Przekroczono maksymalną liczbę prób ({MAX_RETRIES}) dla: {kind.Description}");
                }
            }

            // Dla innych pytań - zawsze potwierdź
            return true;
        }

        private static (string Key, string Description)? ClassifyRetry(string message)
        {
            if (Matches(message, "ModOperations.Install.Prompts.ModDownloadRetry")) return ("mod_download", "pobierania pliku moda");
            if (Matches(message, "ModOperations.Vanilla.Prompts.Download7zRetry")) return ("vanilla_download", "pobierania pliku gry vanilla");
            if (Matches(message, "ModOperations.Vanilla.Prompts.Extract7zRetry")) return ("extract_error", "rozpakowywania archiwum");
            return null;
        }

        // Szablon może mieć jeden argument (nazwa moda) albo żadnego: porównujemy początek i koniec wokół miejsca na argument.
        private static bool Matches(string message, string key)
        {
            var template = CoreText.GetFormatted(key, "\0");
            var slot = template.IndexOf('\0');
            if (slot < 0)
                return message == template;
            var (head, tail) = (template[..slot], template[(slot + 1)..]);
            return message.StartsWith(head, System.StringComparison.Ordinal)
                && message.EndsWith(tail, System.StringComparison.Ordinal);
        }

        public void ShowInfo(string message, string title = "")
        {
            AppDiagnostics.Write($"[Installation] Info: {message}");
        }

        public void ShowError(string message, string title = "")
        {
            AppDiagnostics.Write($"[Installation] Error: {message}");
            // Rzuć wyjątek żeby błąd został obsłużony w głównym try/catch
            throw new System.InvalidOperationException(message);
        }

        public string? Prompt(string message, string title = "") => null;
        public string? SelectFile(string filter, string initialDirectory = "") => null;

        public Task ShowInfoAsync(string message, string title = "")
        {
            ShowInfo(message, title);
            return Task.CompletedTask;
        }

        public Task ShowErrorAsync(string message, string title = "")
        {
            ShowError(message, title);
            return Task.CompletedTask;
        }

        public Task<bool> ShowConfirmAsync(string message, string title = "")
        {
            return Task.FromResult(Confirm(message, title));
        }

        public Task<string?> ShowPromptAsync(string message, string title = "")
        {
            return Task.FromResult<string?>(null);
        }

        public Task<string?> ShowSelectFileDialogAsync(string filter, string initialDirectory = "")
        {
            return Task.FromResult<string?>(null);
        }

        public Task<bool> RunSteamQrDownloadAsync(SteamQrDownloadContext context) =>
            Task.FromResult(false);

        /// <summary>
        /// Resetuje liczniki retry - wywołaj przed nową instalacją
        /// </summary>
        public void ResetRetryCounters()
        {
            _retryCounters.Clear();
        }
    }
}

