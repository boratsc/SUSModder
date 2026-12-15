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
        /// Katalog z appsettings / artefaktami aplikacji — nigdy Program Files\dotnet.
        /// </summary>
        private static string ResolveWritableAppDirectory()
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            if (IsUsableAppDirectory(baseDir))
                return baseDir;

            var appContextDir = AppContext.BaseDirectory;
            if (IsUsableAppDirectory(appContextDir))
                return appContextDir;

            return AppPaths.Roaming();
        }

        private static string ResolveWritableLogsDirectory(string appDir)
        {
            // Preferuj %APPDATA%\SUSModder\logs — zawsze zapisywalne (także przy instalacji w Program Files).
            var appDataLogs = AppPaths.Roaming("logs");

            try
            {
                Directory.CreateDirectory(appDataLogs);
                return appDataLogs;
            }
            catch
            {
                // Fallback: obok aplikacji, jeśli się da
                try
                {
                    Directory.CreateDirectory(appDir);
                    return appDir;
                }
                catch
                {
                    return Path.GetTempPath();
                }
            }
        }

        private static bool IsUsableAppDirectory(string? directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
                return false;

            try
            {
                var full = Path.GetFullPath(directory);
                // `dotnet run` → ProcessPath/BaseDir potrafi wskazać instalację SDK
                if (full.Contains($"{Path.DirectorySeparatorChar}dotnet{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                    || full.EndsWith($"{Path.DirectorySeparatorChar}dotnet", StringComparison.OrdinalIgnoreCase))
                    return false;

                return Directory.Exists(full);
            }
            catch
            {
                return false;
            }
        }

        private void AppendLegendaryLog(string line)
        {
            try
            {
                lock (_fileLock)
                    File.AppendAllText(legendaryLogFilePath, line + Environment.NewLine);
            }
            catch
            {
                // Log never blocks / crashes launch
            }
        }

        private void LogToFile(string message)
        {
            try
            {
                string timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                string logEntry = $"[{timestamp}] {message}{Environment.NewLine}";
                File.AppendAllText(logFilePath, logEntry);
            }
            catch
            {
                // don't throw on logging failure
            }
        }

        private void Write(string line)
        {
            _output?.Write(line);
            LogToFile(line);
        }

        /// <summary>Wspólne kroki instalacji (FullModArchive) piszą przez <see cref="Write"/>, więc trafiają też do epic.log.txt.</summary>
        private sealed class EpicLogOutput(EpicVersionManager owner) : IDiagnosticsOutput
        {
            public void Write(string line) => owner.Write(line);
        }
    }
}
