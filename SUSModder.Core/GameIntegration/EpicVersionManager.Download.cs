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
        /// Upewnia się, że legendary.exe istnieje – pobiera go jeśli nie ma.
        /// </summary>
        /// <remarks>
        /// Gdy pliku brak, pobranie jest blokujące (potrzebne przed sprawdzeniem sesji Epic).
        /// Gdy plik istnieje, weryfikacja SHA-256 i ewentualna podmiana idą w tle —
        /// nie blokują startu aplikacji. Serwis respektuje ręczny wybór wydania:
        /// przypięta wersja nigdy nie nadpisuje ręcznie wybranego.
        /// </remarks>
        public async Task EnsureLegendaryExistsAsync()
        {
            var provider = _versionProvider ??= CreateDefaultVersionProvider();
            if (provider == null)
            {
                if (!File.Exists(legendaryPath))
                {
                    Write("Pobieranie legendary.exe...");
                    await DownloadLegendaryAsync();
                }

                return;
            }

            if (File.Exists(legendaryPath))
            {
                // Plik istnieje — wymiana w tle jest zadaniem aplikacji (po potwierdzeniu trybu Epic),
                // więc tutaj niczego nie planujemy. Dzięki temu nie ma podwójnych harmonogramów.
                return;
            }

            // Bez binarki nie ma sesji — pobranie musi zakończyć się przed startem.
            var missing = await provider.EnsureInstalledAsync();
            if (missing.Success)
            {
                Write($"[Legendary] legendary.exe pobrany ({missing.Installed?.DisplayName}).");
                return;
            }

            LastFailureCode = DownloadVerificationCodes.ToolDownloadFailed;
            Write($"[Legendary] Nie udało się pobrać legendary.exe ({missing.ErrorCode}).");
        }

        /// <summary>
        /// Uzupełnia <c>base_urls</c> w metadanych legendary.
        /// Odświeżenie wykonuje <c>legendary import</c> do PUSTEGO katalogu: legendary pobiera wtedy
        /// manifest z CDN i zapisuje świeże adresy, ale nie znajduje plików gry, więc nie rejestruje
        /// instalacji ani nie zmienia plików użytkownika. Sam import blokowany jest lockiem
        /// <c>installed.json</c>, więc nie ma wyścigu z inną instancją legendary.
        /// </summary>
        /// <remarks>
        /// Ograniczenie: dla zarejestrowanej gry z <c>egl_guid</c> legendary może wykonać synchronizację
        /// EGL już w <c>is_installed</c> - dlatego przy istniejącym (lub nieznanym) wpisie wstępu odświeżania
        /// w ogóle nie uruchamiamy. Sprawdzenie nie gwarantuje bezpieczeństwa (między nim a startem procesu
        /// może dojść do zmiany stanu), dlatego kod wyjścia traktujemy tylko wskazówką - decyduje
        /// faktyczny stan metadanych odczytany po wyjściu procesu.
        /// </remarks>
        private async Task<BaseUrlState> EnsureLegendaryBaseUrlsAsync(bool forceRefresh = false)
        {
            if (!forceRefresh && HasLegendaryBaseUrls())
                return BaseUrlState.Ready;

            if (LegendaryBaseUrlState.IsRegistered(legendaryConfigDirectory, EpicAppId))
            {
                Write("[BaseUrls] Pomijam odświeżanie base_urls - gra jest zarejestrowana w legendary " +
                      "(import nie odświeży metadanych, a odświeżanie mogłoby zmodyfikować istniejącą instalację).");
                return HasLegendaryBaseUrls() ? BaseUrlState.Ready : BaseUrlState.Unavailable;
            }

            Write("[BaseUrls] Uzupełnianie brakujących base_urls w metadanych legendary...");

            string warmupDirectory;
            try
            {
                // Pusty, jednorazowy katalog - legendary wymaga istniejącej ścieżki dla importu.
                warmupDirectory = Directory.CreateTempSubdirectory("susmodder-legendary-").FullName;
            }
            catch (Exception ex)
            {
                Write($"[BaseUrls] Nie udało się przygotować katalogu pomocniczego: {ex.Message}");
                return BaseUrlState.Unavailable;
            }

            bool timedOut = false;
            try
            {
                string warmupArguments =
                    $"import {EpicAppId} \"{warmupDirectory}\" -y --skip-dlcs";

                // Kod wyjścia bywa 0 mimo błędu (np. "Game is already installed!") - decyduje stan metadanych.
                var result = await RunLegendaryCommandCoreAsync(warmupArguments, TimeSpan.FromMinutes(2));
                timedOut = result.TimedOut;
                LogToFile($"[BaseUrls] Odświeżenie metadanych z CDN zakończone kodem {result.ExitCode}");
            }
            catch (Exception ex)
            {
                // Wyjątek oznacza niepewny stan procesu (mógł przeżyć) - nie kontynuujemy i nie usuwamy katalogu.
                timedOut = true;
                LogToFile($"[BaseUrls] Nie udało się odświeżyć metadanych: {ex.Message}");
            }
            finally
            {
                // Po timeoutcie drzewo procesów mogło działać dalej - katalogu nie usuwamy.
                if (timedOut)
                    Write($"[BaseUrls] Katalog pomocniczy pozostawiam (proces mógł przeżyć): {warmupDirectory}");
                else
                    TryDeleteEmptyDirectory(warmupDirectory);
            }

            if (timedOut)
            {
                Write("[BaseUrls] Przekroczony limit czasu odświeżania - przerywam operację.");
                return BaseUrlState.Uncertain;
            }

            bool hasBaseUrls = HasLegendaryBaseUrls();
            if (hasBaseUrls)
                Write("[BaseUrls] base_urls w metadanych legendary są dostępne.");
            else
                Write("OSTRZEŻENIE: Nie udało się uzupełnić base_urls - próbuję instalacji z przypiętym manifestem.");

            return hasBaseUrls ? BaseUrlState.Ready : BaseUrlState.Unavailable;
        }

        private bool HasLegendaryBaseUrls()
            => LegendaryBaseUrlState.HasBaseUrls(legendaryConfigDirectory, EpicAppId);

        /// <summary>Przekazuje wyjście procesu legendary do logu, UI i parsera postępu.</summary>
        private void ForwardLegendaryOutput(string line, bool isError)
        {
            ParseAndReportProgress(line);

            if (isError)
            {
                var errorLine = "[ERR] " + line;
                LegendaryOutput?.Invoke(errorLine);
                AppendLegendaryLog(errorLine);
            }
            else
            {
                LegendaryOutput?.Invoke(line);
                AppendLegendaryLog(line);
            }
        }

        // Pinned legendary — wydanie zdefiniowane w LegendaryVersionService (upstream 0.21.1).
        // URL i SHA-256 trzymamy w jednym miejscu, żeby pobieranie i podmiana nie rozjechały się.
        private async Task DownloadLegendaryAsync()
        {
            string url = LegendaryVersionService.PinnedDownloadUrl;
            string expectedSha256 = LegendaryVersionService.PinnedSha256;
            string tmpPath = $"{legendaryPath}.tmp.{Guid.NewGuid():N}";

            try
            {
                Write($"[Legendary] Pobieram {url}...");
                if (!await DownloadFileAsync(url, tmpPath))
                {
                    LastFailureCode = DownloadVerificationCodes.ToolDownloadFailed;
                    throw new InvalidOperationException(DownloadVerificationCodes.ToolDownloadFailed);
                }

                if (!File.Exists(tmpPath))
                {
                    LastFailureCode = DownloadVerificationCodes.ToolDownloadFailed;
                    throw new InvalidOperationException(DownloadVerificationCodes.ToolDownloadFailed);
                }

                var actualHash = await Sha256Verifier.ComputeFileHexAsync(tmpPath);
                if (!string.Equals(actualHash, expectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(tmpPath); } catch { /* best effort */ }
                    LastFailureCode = DownloadVerificationCodes.ToolHashMismatch;
                    Write($"[Legendary] SHA256 mismatch: expected {expectedSha256}, got {actualHash}");
                    throw new InvalidOperationException(DownloadVerificationCodes.ToolHashMismatch);
                }

                File.Move(tmpPath, legendaryPath, overwrite: true);
                Write($"[Legendary] Downloaded and verified ({LegendaryVersionService.PinnedTag}).");
            }
            finally
            {
                if (File.Exists(tmpPath))
                {
                    try { File.Delete(tmpPath); } catch { /* best effort */ }
                }
            }
        }

        /// <summary>
        /// Pobiera plik do podanej ścieżki. Plik jest najpierw zapisywany w unikalnym pliku
        /// tymczasowym obok ścieżki docelowej i przenoszony dopiero po pełnym pobraniu -
        /// na ścieżce docelowej nigdy nie zostaje plik częściowy.
        /// </summary>
        /// <returns>true gdy plik został pobrany, false przy 404 lub błędzie pobierania.</returns>
        private async Task<bool> DownloadFileAsync(string url, string filePath, Func<string, Task<Stream>>? contentFetcher = null)
        {
            using var client = contentFetcher == null ? new HttpClient() : null;
            string tempPath = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";

            try
            {
                ProgressChanged?.Invoke(15, "Łączenie z serwerem...");

                long totalBytes = -1L;
                Stream? contentStream = null;
                if (contentFetcher == null)
                {
                    var response = await client!.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                    if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                    {
                        Write($"Nie znaleziono zasobu dla URL: {url}.");
                        return false;
                    }
                    response.EnsureSuccessStatusCode();

                    totalBytes = response.Content.Headers.ContentLength ?? -1L;
                    contentStream = await response.Content.ReadAsStreamAsync();
                }
                else
                {
                    contentStream = await contentFetcher(url);
                }
                if (contentStream == null)
                    return false;

                var canReportProgress = totalBytes != -1L;

                using (contentStream)
                using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 8192, true))
                {
                    var buffer = new byte[8192];
                    long totalBytesRead = 0L;
                    int bytesRead;
                    var lastProgressReport = DateTime.Now;

                    ProgressChanged?.Invoke(20, "Pobieranie pliku...");

                    while ((bytesRead = await contentStream.ReadAsync(buffer, 0, buffer.Length)) != 0)
                    {
                        await fs.WriteAsync(buffer, 0, bytesRead);
                        totalBytesRead += bytesRead;

                        // Reportuj progress co 500ms
                        if (canReportProgress && DateTime.Now - lastProgressReport > TimeSpan.FromMilliseconds(500))
                        {
                            var progressPercentage = (int)((totalBytesRead * 100L) / totalBytes);
                            // Mapuj na zakres 20-35% (pobieranie to część całego procesu)
                            var mappedProgress = 20 + (progressPercentage * 15 / 100);

                            var downloadedMB = totalBytesRead / (1024.0 * 1024.0);
                            var totalMB = totalBytes / (1024.0 * 1024.0);

                            ProgressChanged?.Invoke(mappedProgress, $"Pobieranie: {downloadedMB:F1} MB / {totalMB:F1} MB");
                            lastProgressReport = DateTime.Now;
                        }
                    }
                }

                if (canReportProgress)
                {
                    ProgressChanged?.Invoke(35, "Pobieranie zakończone");
                }

                File.Move(tempPath, filePath, overwrite: true);
                return true;
            }
            catch (HttpRequestException ex)
            {
                Write($"Błąd HTTP: {ex.Message} dla URL: {url}.");
                return false;
            }
            catch (Exception ex)
            {
                Write($"Wystąpił błąd podczas pobierania pliku: {ex.Message}.");
                return false;
            }
            finally
            {
                // Plik tymczasowy nigdy nie zostaje - w przypadku błędu na ścieżce docelowej
                // nie ma ani pliku częściowego, ani starej zawartości.
                TryDeleteFile(tempPath);
            }
        }
    }
}
