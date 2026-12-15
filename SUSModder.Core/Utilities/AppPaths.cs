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

        public static string Roaming(params string[] parts) => Build(Environment.SpecialFolder.ApplicationData, parts);

        public static string Local(params string[] parts) => Build(Environment.SpecialFolder.LocalApplicationData, parts);

        /// <summary>%USERPROFILE%\AppData\LocalLow\Innersloth\Among Us (dane gry), opcjonalnie z dopisanymi segmentami.</summary>
        public static string AmongUsData(params string[] parts) =>
            Path.Combine(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), AmongUsLocalLowRelative), Path.Combine(parts));

        public const string AmongUsLocalLowRelative = @"AppData\LocalLow\Innersloth\Among Us";

        private static string Build(Environment.SpecialFolder root, string[] parts) =>
            Path.Combine(Path.Combine(Environment.GetFolderPath(root), AppFolderName), Path.Combine(parts));
    }
}
