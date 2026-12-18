using System;
using System.IO;

namespace SUSModder.Core.Utilities
{
    /// <summary>
    /// Katalogi danych aplikacji: %APPDATA%\SUSModder (Roaming) i %LOCALAPPDATA%\SUSModder (Local).
    /// Zwraca tę samą ścieżkę co dawne ręczne Path.Combine(GetFolderPath(...), "SUSModder", ...).
    /// </summary>
    public static class AppPaths
    {
        public const string AppFolderName = "SUSModder";

        /// <summary>
        /// Gdy ustawiona, Roaming i Local leżą w {wartość}\Roaming i {wartość}\Local zamiast w profilu użytkownika.
        /// Dla testów E2E UI, które uruchamiają prawdziwy exe bez dotykania danych konta (SUS-92).
        /// </summary>
        public const string DataRootVariable = "SUSMODDER_DATA_ROOT";

        public static string Roaming(params string[] parts) => Build(BaseFolder(Environment.SpecialFolder.ApplicationData), parts);

        public static string Local(params string[] parts) => Build(BaseFolder(Environment.SpecialFolder.LocalApplicationData), parts);

        /// <summary>Katalog Roaming bez "SUSModder" (zwykle %APPDATA%); pusty, gdy system go nie zna.</summary>
        public static string RoamingBase() => BaseFolder(Environment.SpecialFolder.ApplicationData);

        /// <summary>%USERPROFILE%\AppData\LocalLow\Innersloth\Among Us (dane gry), opcjonalnie z dopisanymi segmentami.</summary>
        public static string AmongUsData(params string[] parts) =>
            Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), AmongUsLocalLowRelative), Path.Combine(parts));

        public const string AmongUsLocalLowRelative = @"AppData\LocalLow\Innersloth\Among Us";

        internal static string BaseFolder(Environment.SpecialFolder folder, string? dataRoot = null)
        {
            dataRoot ??= Environment.GetEnvironmentVariable(DataRootVariable);
            if (string.IsNullOrWhiteSpace(dataRoot))
                return Environment.GetFolderPath(folder);
            return Path.Combine(dataRoot, folder == Environment.SpecialFolder.ApplicationData ? "Roaming" : "Local");
        }

        private static string Build(string baseFolder, string[] parts) =>
            Path.Combine(Path.Combine(baseFolder, AppFolderName), Path.Combine(parts));
    }
}
