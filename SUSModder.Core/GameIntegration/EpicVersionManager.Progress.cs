using System;
using System.Collections.Generic;
using System.Globalization;
using SUSModder.Core.Configuration;
using SUSModder.Core.Services.Localization;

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

        internal void ParseAndReportProgress(string logLine)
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
                        messageParts.Add(CoreText.GetFormatted("GameLaunch.Epic.Progress.Speed", _lastDownloadSpeed));


                    if (!string.IsNullOrEmpty(_lastDownloaded))
                        messageParts.Add(CoreText.GetFormatted("GameLaunch.Epic.Progress.Downloaded", _lastDownloaded));


                    var message = CoreText.GetFormatted("GameLaunch.Epic.Progress.DownloadSummary", string.Join(" | ", messageParts));

                    ProgressChanged?.Invoke((int)_lastProgressPercentage, message);
                    return;
                }

                if (_lastProgressPercentage == 0)
                {
                    var phaseKey = GetInstallationPhase(logLine);
                    if (!string.IsNullOrEmpty(phaseKey))
                    {
                        var estimatedProgress = GetEstimatedProgress(phaseKey);
                        ProgressChanged?.Invoke(estimatedProgress, CoreText.Get(phaseKey));
                    }
                }
            }
            catch (Exception ex)
            {
                Write($"Error parsing progress: {ex.Message}");
                Write($"Problematic line: {logLine}");
            }
        }

        // Zwraca klucz lokalizacji, nie tekst: procent postępu zależy od klucza, więc nie rozjeżdża się przy zmianie języka.
        internal static string GetInstallationPhase(string logLine)
        {
            if (logLine.Contains("Preparing download"))
                return "GameLaunch.Epic.Progress.PreparingDownload";
            if (logLine.Contains("Parsing game manifest"))
                return "GameLaunch.Epic.Progress.ParsingManifest";
            if (logLine.Contains("Starting download workers"))
                return "GameLaunch.Epic.Progress.StartingDownload";
            if (logLine.Contains("Starting file writing worker"))
                return "GameLaunch.Epic.Progress.PreparingWrite";
            if (logLine.Contains("Waiting for installation to finish"))
                return "GameLaunch.Epic.Progress.Finalizing";
            if (logLine.Contains("Finished installation process"))
                return "GameLaunch.Epic.Progress.Finished";
            if (logLine.Contains("Launching") && !logLine.Contains("legendary.exe"))
                return "GameLaunch.Epic.Progress.LaunchingGame";
            if (logLine.Contains("Logging in"))
                return "GameLaunch.Epic.Progress.LoggingIn";

            return string.Empty;
        }

        internal static int GetEstimatedProgress(string phaseKey)
        {
            return phaseKey switch
            {
                "GameLaunch.Epic.Progress.PreparingDownload" => 5,
                "GameLaunch.Epic.Progress.ParsingManifest" => 10,
                "GameLaunch.Epic.Progress.StartingDownload" => 15,
                "GameLaunch.Epic.Progress.PreparingWrite" => 20,
                "GameLaunch.Epic.Progress.Finalizing" => 95,
                "GameLaunch.Epic.Progress.Finished" => 100,
                "GameLaunch.Epic.Progress.LoggingIn" => 5,
                "GameLaunch.Epic.Progress.LaunchingGame" => 100,
                _ => 0
            };
        }
    }
}
