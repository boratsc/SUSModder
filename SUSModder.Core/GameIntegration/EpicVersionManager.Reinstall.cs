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

namespace SUSModder.Core.GameIntegration
{
    public partial class EpicVersionManager
    {
        /// <summary>
        /// Wersja Among Us dla zainstalowanego moda. Wiersz katalogu opisuje bieżące wydanie
        /// (bywa nim beta na innej wersji gry), więc pierwszeństwo ma mapa instalacji.
        /// </summary>
        private static async Task<string> ResolveInstalledAmongVersionAsync(ModConfiguration modConfig)
        {
            var fullMod = (await SUSModder.Core.Services.InstallationMapManager.LoadInstallationMapAsync(modConfig.InstallPath))?.FullMod;
            string? version = fullMod?.ModId == modConfig.Id
                              // Wartość z pliku trafia do nazwy manifestu - tylko format rrrr-m-d / rrrr.m.d.
                              && System.Text.RegularExpressions.Regex.IsMatch(fullMod.AmongVersion ?? "", @"^\d+([.-]\d+){2}$")
                ? fullMod.AmongVersion
                : modConfig.AmongVersion;
            return version?.Replace("-", ".") ?? string.Empty;
        }

        internal async Task<bool> PerformReinstallationSequence(ModConfiguration modConfig)
        {
            try
            {
                Write($"Rozpoczynam automatyczną reinstalację dla moda: {modConfig.ModName} (próba {_retryCount}/{MaxRetryAttempts})");

                string amongVersionFormatted = await ResolveInstalledAmongVersionAsync(modConfig);

                // Wykonaj sekwencję reinstalacji
                if (modConfig.Id != 0) // Dla modów (nie vanilla)
                {
                    Write("Pobieranie manifestu...");

                    // Bez manifestu nie wolno odinstalowywać gry - pobranie musi zakończyć się sukcesem.
                    if (!await DownloadManifestAsync(amongVersionFormatted))
                    {
                        Write("BŁĄD: nie udało się pobrać manifestu - reinstalacja przerwana.");
                        ReportEpicFailure(modConfig,
                            "BŁĄD: nie udało się pobrać manifestu - reinstalacja przerwana.");
                        return false;
                    }

                    // Odświeżenie base_urls przed destrukcyjnym uninstallem.
                    if (await EnsureLegendaryBaseUrlsAsync() == BaseUrlState.Uncertain)
                    {
                        Write("BŁĄD: odświeżanie base_urls przekroczyło limit czasu - reinstalacja przerwana.");
                        return false;
                    }
                }

                Write("Odinstalowywanie gry...");

                // Preflight przed destrukcyjnym uninstall: upewniamy się, że zarejestrowana
                // w legendary ścieżka instalacji to nasz katalog gry. Brak wpisu (świeża
                // instalacja) nie jest błędem - wtedy pomijamy uninstall i instalujemy.
                var registrationStatus = CheckRegisteredInstallPath(ResolveEpicBaseInstallDirectory(modConfig));
                if (registrationStatus == RegisteredInstallPathStatus.Unknown)
                {
                    Write("[Preflight] Nie udało się ustalić stanu instalacji w legendary - reinstalacja przerwana.");
                    ReportEpicFailure(modConfig,
                        "BŁĄD: nie udało się ustalić stanu instalacji w legendary - reinstalacja przerwana.");
                    return false;
                }

                if (registrationStatus == RegisteredInstallPathStatus.Mismatch)
                {
                    // Legendary trzyma jedną instalację gry - zarejestrowany jest inny zestaw.
                    // Zwalniamy wpis bez kasowania jego plików (jak przy zwykłym uruchomieniu),
                    // destrukcyjny uninstall nigdy nie dotyka obcego katalogu.
                    if (!await ReleaseForeignRegistrationAsync(modConfig))
                        return false;
                    registrationStatus = RegisteredInstallPathStatus.Missing;
                    // Każde polecenie install tej reinstalacji sprawdzi, że wpis nadal jest wolny.
                    _requireFreeRegistrationBeforeInstall = true;
                }

                // Destrukcyjny uninstall kasuje pliki gry i wpis z installed.json wraz z adresami CDN.
                // Bez pewnych adresów w metadanych gra nie da się odtworzyć - przerywamy (fail closed).
                if (registrationStatus == RegisteredInstallPathStatus.Matches && modConfig.Id != 0 && !HasRecoverableBaseUrls())
                {
                    Write("[BaseUrls] Brak adresów CDN w metadanych legendary - destrukcyjny uninstall przerwany.");
                    ReportEpicFailure(modConfig,
                        "BŁĄD: brak adresów CDN w metadanych legendary - reinstalacja przerwana.");
                    return false;
                }

                if (registrationStatus == RegisteredInstallPathStatus.Matches)
                {
                    await UninstallGameAsync();
                }
                else
                {
                    // Brak wpisu w legendary - nie ma czego kasować, przechodzimy do instalacji.
                    Write("[Preflight] Brak wpisu instalacji w legendary - pomijam uninstall i przechodzę do instalacji.");
                }

                Write("Instalowanie gry...");
                bool gameInstalled = await InstallGameAsync(modConfig, amongVersionFormatted);

                // Po zwolnieniu wpisu innego zestawu start jest dozwolony tylko dla naszej rejestracji:
                // launch idzie po identyfikatorze gry, więc inaczej uruchomiłby cudzy katalog
                // (dotyczy też vanilla, która toleruje nieudaną instalację).
                if (_requireFreeRegistrationBeforeInstall
                    && CheckRegisteredInstallPath(ResolveEpicBaseInstallDirectory(modConfig)) != RegisteredInstallPathStatus.Matches)
                {
                    Write("[Preflight] Po reinstalacji legendary nie wskazuje katalogu tego zestawu - uruchomienie przerwane.");
                    ReportEpicFailure(modConfig,
                        "BŁĄD: legendary nie zarejestrował katalogu tego zestawu - uruchomienie przerwane.");
                    return false;
                }
                if (!gameInstalled && modConfig.Id != 0)
                {
                    Write("BŁĄD: instalacja nie powiodła się - reinstalacja przerwana.");
                    ReportEpicFailure(modConfig, "BŁĄD: instalacja gry nie powiodła się - reinstalacja przerwana.");
                    return false;
                }

                // Weryfikuj czy instalacja się powiodła przed launchem
                string installDirectory;
                if (modConfig.Id == 0)
                {
                    installDirectory = ResolveEpicBaseInstallDirectory(modConfig);
                }
                else
                {
                    installDirectory = ResolveEpicBaseInstallDirectory(modConfig);
                }
                
                string gameExePath = ResolveEpicGameExePath(installDirectory);
                if (!File.Exists(gameExePath))
                {
                    Write($"BŁĄD: Instalacja nie powiodła się - brak pliku gry: {gameExePath}");
                    _hasLaunchError = true;
                    
                    // Jeśli przekroczyliśmy limit, zgłoś błąd
                    if (_retryCount >= MaxRetryAttempts)
                    {
                        string logContent = GetLegendaryLogContent();
                        EpicLaunchError?.Invoke(modConfig.ModName, logContent);
                    }
                    return false;
                }

                Write("Uruchamianie gry po reinstalacji...");
                // Resetuj flagę błędu przed ponowną próbą uruchomienia
                _hasLaunchError = false;
                await LaunchGameAsync();

                // Sprawdź czy tym razem uruchomienie się powiodło
                if (!_hasLaunchError)
                {
                    Write("Automatyczna reinstalacja zakończona pomyślnie!");
                    return true;
                }
                else
                {
                    Write("Automatyczna reinstalacja nie rozwiązała problemu.");
                    
                    // Jeśli to nie była ostatnia próba, spróbuj jeszcze raz
                    if (_retryCount < MaxRetryAttempts)
                    {
                        Write($"Ponawiam próbę... ({_retryCount + 1}/{MaxRetryAttempts})");
                        _retryCount++;
                        return await PerformReinstallationSequence(modConfig);
                    }
                    else
                    {
                        // Zgłoś błąd do frontu
                        string logContent = GetLegendaryLogContent();
                        EpicLaunchError?.Invoke(modConfig.ModName, logContent);
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                Write($"Błąd podczas automatycznej reinstalacji: {ex.Message}");
                
                // Jeśli przekroczyliśmy limit prób, zgłoś błąd
                if (_retryCount >= MaxRetryAttempts)
                {
                    string logContent = GetLegendaryLogContent();
                    EpicLaunchError?.Invoke(modConfig.ModName, logContent);
                }
                
                throw; // Przekaż wyjątek wyżej
            }
            finally
            {
                _requireFreeRegistrationBeforeInstall = false;
            }
        }

        /// <summary>
        /// Pobiera manifest gry do katalogu manifestów. Manifest trafia do unikalnego pliku
        /// tymczasowego w tym samym katalogu i jest przenoszony na ścieżkę docelową dopiero
        /// po pełnym, niepustym pobraniu. Przy niepowodzeniu nie zostaje ani plik częściowy,
        /// ani stary manifest (mógłby pochodzić z innej wersji gry).
        /// </summary>
        /// <returns>true gdy manifest został pobrany.</returns>
        protected internal virtual async Task<bool> DownloadManifestAsync(string amongVersionFormatted)
        {
            if (string.IsNullOrWhiteSpace(amongVersionFormatted))
            {
                Write("Niepoprawna wersja Among Us.");
                return false;
            }

            string manifestUrl = $"https://github.com/whichtwix/Data/raw/master/epic/manifests/{EpicAppId}_{amongVersionFormatted}.manifest";
            string manifestPath = Path.Combine(manifestDirectory, $"{EpicAppId}_{amongVersionFormatted}.manifest");
            string tempPath = manifestPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

            bool saved = false;
            try
            {
                if (!await DownloadFileAsync(manifestUrl, tempPath, _downloadContent))
                {
                    Write($"Nie udało się pobrać manifestu: {manifestUrl}");
                    return false;
                }

                var info = new FileInfo(tempPath);
                if (!info.Exists || info.Length == 0)
                {
                    Write("Pobrany manifest jest pusty - odrzucam go.");
                    return false;
                }

                File.Move(tempPath, manifestPath, overwrite: true);
                saved = true;
                return true;
            }
            catch (Exception ex)
            {
                Write($"Wystąpił błąd podczas pobierania manifestu: {ex.Message}.");
                return false;
            }
            finally
            {
                TryDeleteFile(tempPath);

                if (!saved)
                {
                    // Stary manifest może pochodzić z innej wersji gry - nie wolno go użyć
                    // przy instalacji, bo doprowadziłoby do błędnej wersji plików.
                    // Nie kasujemy go bez sprawdzenia: przy uszkodzonym dowiązaniu (reparse point) File.Delete
                    // usuwa cel poza katalogiem manifestów — taki wpis tylko pomijamy (instalacja i tak padnie,
                    // bo plik pozostaje lub jest dowiązaniem).
                    if (!RepairSessionCopyGuard.IsReparsePoint(manifestPath))
                        TryDeleteFile(manifestPath);
                }
            }
        }

        public async Task UninstallGameAsync()
        {
            // --skip-uninstaller: odinstalownik Epic Games może kasować pliki poza katalogiem
            // instalacji albo wymagać interakcji - usuwamy wyłącznie to, co zarejestrował legendary.
            string commandArguments = $"uninstall {EpicAppId} -y --skip-uninstaller";
            await RunLegendaryCommandAsync(commandArguments);
        }
    }
}
