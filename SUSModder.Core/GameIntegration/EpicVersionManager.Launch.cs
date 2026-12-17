using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using SUSModder.Core.Utilities;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using System.Globalization;
using System.Text;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Services.Localization;

namespace SUSModder.Core.GameIntegration
{
    public partial class EpicVersionManager
    {
        private void HandleFailedLaunch(string commandArguments, LegendaryRunResult result)
        {
            // Sprawdź czy wystąpił błąd uruchamiania
            if (result.ExitCode == 1 && commandArguments.Contains("launch"))
            {
                // Sprawdź czy to konkretnie błąd FileNotFoundError
                bool isFileNotFoundError = result.ContainsError("FileNotFoundError") ||
                                           result.ContainsError("Nie można odnaleźć określonego pliku") ||
                                           result.ContainsError("[WinError 2]");

                if (isFileNotFoundError)
                {
                    Write("Wykryto błąd FileNotFoundError - pliki gry nie zostały znalezione");
                }

                _hasLaunchError = true;

                // Jeśli nie jesteśmy w trakcie retry, nie zwracaj jeszcze błędu do frontu
                if (!_isRetryingInstallation)
                {
                    Write("Błąd uruchamiania zostanie obsłużony przez automatyczną reinstalację");
                }
                else
                {
                    // Jeśli to już druga próba (po reinstalacji), wywala błąd
                    string logContent = GetLegendaryLogContent();
                    string modName = ExtractModNameFromLaunchCommand();
                    Write($"Błąd uruchamiania po reinstalacji dla moda: {modName}");
                    EpicLaunchError?.Invoke(modName, logContent);
                }
            }
        }

        /// <summary>
        /// Instalacja z przypiętym manifestem (<c>--manifest &lt;plik lokalny&gt;</c>).
        /// legendary nie odpytuje wtedy API CDN, więc korzysta wyłącznie z <c>base_urls</c> zapisanych
        /// w metadanych gry - a te są czyszczone przy każdym odświeżeniu metadanych Epic
        /// (np. po wydaniu nowej wersji Among Us, także przez <c>legendary list-games</c>).
        /// Bez tego zabezpieczenia instalacja kończy się błędem "No base URLs found, please try again.".
        /// </summary>
        /// <returns>true gdy instalacja zakończyła się powodzeniem.</returns>
        /// <summary>
        /// Po zwolnieniu wpisu innego zestawu install nie może ruszyć, gdy legendary w międzyczasie
        /// zarejestrował grę (install użyłby wtedy jej katalogu zamiast --base-path).
        /// </summary>
        private bool IsInstallTargetStillFree()
        {
            if (!_requireFreeRegistrationBeforeInstall)
                return true;

            if (LegendaryBaseUrlState.GetRegisteredInstallPath(legendaryConfigDirectory, EpicAppId, out _) == LegendaryInstallPathState.Missing)
                return true;

            Write("[Preflight] Po zwolnieniu wpisu legendary pojawiła się inna rejestracja - instalacja przerwana.");
            return false;
        }

        internal async Task<bool> RunPinnedManifestInstallAsync(string commandArguments)
        {
            if (await EnsureLegendaryBaseUrlsAsync() == BaseUrlState.Uncertain)
                return false;

            if (!IsInstallTargetStillFree())
                return false;

            var result = await RunLegendaryCommandCoreAsync(commandArguments);
            HandleFailedLaunch(commandArguments, result);

            // Timeout: drzewo procesów mogło przeżyć - nie wolno kontynuować ani powtarzać instalacji.
            if (result.TimedOut)
            {
                Write("[BaseUrls] Proces legendary przekroczył limit czasu - przerywam operację.");
                return false;
            }

            if (result.ExitCode == 0 || !result.ContainsError(NoBaseUrlsErrorMarker))
                return result.ExitCode == 0;

            Write("legendary zgłosił brak base_urls w metadanych - uzupełniam je i ponawiam instalację...");

            if (await EnsureLegendaryBaseUrlsAsync(forceRefresh: true) != BaseUrlState.Ready)
            {
                Write("BŁĄD: brak base_urls - nie można pobrać plików gry z przypiętego manifestu.");
                return false;
            }

            if (!IsInstallTargetStillFree())
                return false;

            var retryResult = await RunLegendaryCommandCoreAsync(commandArguments);
            HandleFailedLaunch(commandArguments, retryResult);

            if (retryResult.TimedOut)
            {
                Write("[BaseUrls] Proces legendary przekroczył limit czasu - przerywam operację.");
                return false;
            }

            if (retryResult.ExitCode != 0 && retryResult.ContainsError(NoBaseUrlsErrorMarker))
                Write("Ponowna próba instalacji również zgłosiła brak base_urls.");

            return retryResult.ExitCode == 0;
        }

        private int? GetLastLaunchId()
        {
            try
            {
                var settings = new UserSettingsService().LoadUserSettings();
                return settings.LastLaunchId;
            }
            catch (Exception ex)
            {
                Write($"Nie udało się odczytać LastLaunchId z user settings: {ex.Message}");
            }

            return null;
        }

        private void SaveLastLaunchId(int id)
        {
            try
            {
                var userSettings = new UserSettingsService();
                userSettings.UpdateUserSetting(s => s.LastLaunchId = id);
            }
            catch (Exception ex)
            {
                Write($"Nie udało się zapisać LastLaunchId do user settings: {ex.Message}");
            }
        }

        private string GetLegendaryLogContent()
        {
            try
            {
                if (File.Exists(legendaryLogFilePath))
                {
                    return File.ReadAllText(legendaryLogFilePath);
                }
                return CoreText.Get("GameLaunch.Epic.Errors.NoLogs");
            }
            catch (Exception ex)
            {
                Write($"Błąd odczytu logów: {ex.Message}");
                return CoreText.Get("GameLaunch.Epic.Errors.LogReadFailed");
            }
        }

        private string ExtractModNameFromLaunchCommand()
        {
            // Dla launch command argumenty wyglądają jak: "launch 963137e4c29d4c79a81323b8fab03a40 --skip-version-check"
            // Możemy spróbować wyciągnąć nazwę z kontekstu lub użyć domyślnej
            return "wybranego moda"; // Można to ulepszyć jeśli potrzebujemy dokładnej nazwy
        }
    }
}
