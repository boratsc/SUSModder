using System;
using System.IO;

namespace SUSModder.Core.Utilities
{
    /// <summary>
    /// Katalog aplikacji (appsettings.json, tools/): AppContext.BaseDirectory, poprawny też przy F5 / dotnet run.
    /// </summary>
    public static class ApplicationPaths
    {
        public static string GetApplicationDirectory()
        {
            return AppContext.BaseDirectory;
        }

        public static string AppSettingsPath =>
            Path.Combine(GetApplicationDirectory(), "appsettings.json");
    }
}
