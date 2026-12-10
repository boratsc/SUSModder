using System;
using System.Collections.Generic;
using System.Globalization;
using SUSModder.Core.Configuration;

namespace SUSModder.Core.GameIntegration
{
    public partial class EpicVersionManager
    {
        /// <summary>Zgłasza niepowodzenie operacji Epic do frontu (dialog błędu z logami legendary).</summary>
        private void ReportEpicFailure(ModConfiguration? modConfig, string message)
        {
            Write(message);
            EpicLaunchError?.Invoke(modConfig?.ModName ?? "Among Us", message + Environment.NewLine + Environment.NewLine + GetLegendaryLogContent());
        }

        private void ParseAndReportProgress(string logLine)
        {
            if (string.IsNullOrEmpty(logLine))
                return;

            try
            {
                bool shouldReport = false;

                // 1. Parse główny progress z lepszą obsługą błędów
                var progressMatch = System.Text.RegularExpressions.Regex.Match(
                    logLine, @"= Progress: (\d+\.?\d*)% \((\d+)/(\d+)\).*?ETA: (\d{2}:\d{2}:\d{2})");

                if (progressMatch.Success)
                {
                    var percentageStr = progressMatch.Groups[1].Value;

                    // Próbuj różne sposoby parsowania
                    double percentage = 0;
                    bool parsed = false;

                    // 1. Spróbuj InvariantCulture
                    if (double.TryParse(percentageStr, NumberStyles.Float, CultureInfo.InvariantCulture, out percentage))
                    {
                        parsed = true;
                    }
                    // 2. Spróbuj CurrentCulture
                    else if (double.TryParse(percentageStr, NumberStyles.Float, CultureInfo.CurrentCulture, out percentage))
                    {
                        parsed = true;
                    }
                    // 3. Spróbuj zamienić kropkę na przecinek
                    else if (double.TryParse(percentageStr.Replace('.', ','), out percentage))
                    {
                        parsed = true;
                    }

                    if (parsed)
                    {
                        _lastProgressPercentage = percentage;
                        shouldReport = true;
                    }
                    else
                    {
                        Write($"Failed to parse percentage: '{percentageStr}'");
                    }
                }

                // Reszta kodu bez zmian...
                var downloadedMatch = System.Text.RegularExpressions.Regex.Match(
                    logLine, @"Downloaded: ([\d.]+\s+\w+)");

                if (downloadedMatch.Success)
                {
                    _lastDownloaded = downloadedMatch.Groups[1].Value;
                }

                var speedMatch = System.Text.RegularExpressions.Regex.Match(
                    logLine, @"\+ Download\s+-\s+([\d.]+\s+\w+/s)");

                if (speedMatch.Success)
                {
                    _lastDownloadSpeed = speedMatch.Groups[1].Value;
                    SpeedChanged?.Invoke(_lastDownloadSpeed);
                    if (_lastProgressPercentage > 0)
                        shouldReport = true;
                }

                if (shouldReport && _lastProgressPercentage > 0)
                {
                    var messageParts = new List<string>
            {
                $"{_lastProgressPercentage:F1}%"
            };

                    if (!string.IsNullOrEmpty(_lastDownloadSpeed))
                        messageParts.Add($"Prędkość: {_lastDownloadSpeed}");


                    if (!string.IsNullOrEmpty(_lastDownloaded))
                        messageParts.Add($"Pobrano: {_lastDownloaded}");


                    var message = $"Pobieranie: {string.Join(" | ", messageParts)}";

                    ProgressChanged?.Invoke((int)_lastProgressPercentage, message);
                    return;
                }

                if (_lastProgressPercentage == 0)
                {
                    var phase = GetInstallationPhase(logLine);
                    if (!string.IsNullOrEmpty(phase))
                    {
                        var estimatedProgress = GetEstimatedProgress(phase);
                        ProgressChanged?.Invoke(estimatedProgress, phase);
                    }
                }
            }
            catch (Exception ex)
            {
                Write($"Error parsing progress: {ex.Message}");
                Write($"Problematic line: {logLine}");
            }
        }

        private string GetInstallationPhase(string logLine)
        {
            if (logLine.Contains("Preparing download"))
                return "Przygotowywanie pobierania...";
            if (logLine.Contains("Parsing game manifest"))
                return "Analizowanie manifestu gry...";
            if (logLine.Contains("Starting download workers"))
                return "Rozpoczynanie pobierania...";
            if (logLine.Contains("Starting file writing worker"))
                return "Przygotowywanie zapisu plików...";
            if (logLine.Contains("Waiting for installation to finish"))
                return "Finalizowanie instalacji...";
            if (logLine.Contains("Finished installation process"))
                return "Instalacja zakończona!";
            if (logLine.Contains("Launching") && !logLine.Contains("legendary.exe"))
                return "Uruchamianie gry...";
            if (logLine.Contains("Logging in"))
                return "Logowanie do Epic Games...";

            return string.Empty;
        }

        private int GetEstimatedProgress(string phase)
        {
            return phase switch
            {
                "Przygotowywanie pobierania..." => 5,
                "Analizowanie manifestu gry..." => 10,
                "Rozpoczynanie pobierania..." => 15,
                "Przygotowywanie zapisu plików..." => 20,
                "Finalizowanie instalacji..." => 95,
                "Instalacja zakończona!" => 100,
                "Logowanie do Epic Games..." => 5,
                "Uruchamianie gry..." => 100,
                _ => 0
            };
        }
    }
}
