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
        /// Czy wpis instalacji zniknął z <c>installed.json</c> (po uninstall --keep-files).
        /// </summary>
        /// <summary>
        /// Zwalnia wpis legendary wskazujący na katalog innego zestawu: <c>uninstall --keep-files</c>
        /// (pliki tamtego zestawu zostają), po wcześniejszym zabezpieczeniu adresów CDN, które
        /// istnieją tylko w installed.json. False = stan niepewny, operację trzeba przerwać.
        /// </summary>
        private async Task<bool> ReleaseForeignRegistrationAsync(ModConfiguration modConfig)
        {
            Write("[Preflight] Legendary ma zarejestrowany inny zestaw - zwalniam wpis bez usuwania jego plików.");

            // Adresy zwalnianego wpisu chronimy zawsze: potrzebuje ich zestaw, który go zajmował,
            // niezależnie od tego, czy przejmuje go mod czy vanilla.
            if (LegendaryBaseUrlState.HasBaseUrlsOnlyInInstalledJson(legendaryConfigDirectory, EpicAppId)
                && !LegendaryBaseUrlState.PreserveInstalledBaseUrls(legendaryConfigDirectory, EpicAppId))
            {
                Write("[BaseUrls] Adresy CDN istnieją tylko w installed.json, który uninstall usunie - reinstalacja przerwana.");
                ReportEpicFailure(modConfig,
                    "BŁĄD: adresy CDN istnieją tylko w installed.json - reinstalacja przerwana przed zwolnieniem wpisu.");
                return false;
            }

            await RunLegendaryCommandAsync($"uninstall {EpicAppId} --keep-files -y");

            if (!IsRegistrationRemoved())
            {
                ReportEpicFailure(modConfig,
                    "BŁĄD: wpis instalacji w legendary nie zniknął po uninstall --keep-files - reinstalacja przerwana.");
                return false;
            }

            return true;
        }

        private bool IsRegistrationRemoved()
        {
            var state = LegendaryBaseUrlState.GetRegisteredInstallPath(legendaryConfigDirectory, EpicAppId, out _);
            if (state == LegendaryInstallPathState.Missing)
                return true;

            Write($"[Preflight] Wpis instalacji w legendary nadal istnieje (stan: {state}) - operacja przerwana.");
            return false;
        }

        /// <summary>
        /// Porównuje zarejestrowaną w legendary ścieżkę instalacji z oczekiwanym katalogiem gry.
        /// Katalogi porównujemy po normalizacji (pełna ścieżka, bez rozróżniania wielkości liter).
        /// Dopuszczamy też ścieżkę wskazującą podkatalog "AmongUs".
        /// </summary>
        /// <remarks>
        /// Fail-closed: nieczytelny plik i uszkodzony JSON zwracają <see cref="RegisteredInstallPathStatus.Unknown"/>,
        /// a obca ścieżka <see cref="RegisteredInstallPathStatus.Mismatch"/> - destrukcyjny uninstall
        /// kasuje pliki w katalogu rejestracji, więc w tych stanach nie wolno kasować.
        /// </remarks>
        private RegisteredInstallPathStatus CheckRegisteredInstallPath(string expectedDirectory)
        {
            var state = LegendaryBaseUrlState.GetRegisteredInstallPath(
                legendaryConfigDirectory,
                EpicAppId,
                out string? registeredPath);

            switch (state)
            {
                case LegendaryInstallPathState.Missing:
                    return RegisteredInstallPathStatus.Missing;

                case LegendaryInstallPathState.Unknown:
                    return RegisteredInstallPathStatus.Unknown;

                default:
                    return AreSameGameDirectory(registeredPath, expectedDirectory)
                        ? RegisteredInstallPathStatus.Matches
                        : RegisteredInstallPathStatus.Mismatch;
            }
        }

        /// <summary>
        /// Czy adresy CDN przetrwają destrukcyjny uninstall - uninstall usuwa wpis z
        /// <c>installed.json</c> wraz z zapisanymi tam adresami, więc odtworzyć instalację
        /// można tylko wtedy, gdy adresy są w metadanych gry.
        /// </summary>
        private bool HasRecoverableBaseUrls()
            => LegendaryBaseUrlState.HasBaseUrlsInMetadata(legendaryConfigDirectory, EpicAppId);

        private static bool AreSameGameDirectory(string? registeredPath, string? expectedDirectory)
        {
            if (string.IsNullOrWhiteSpace(registeredPath) || string.IsNullOrWhiteSpace(expectedDirectory))
                return false;

            string left = NormalizeDirectoryPath(registeredPath);
            string right = NormalizeDirectoryPath(expectedDirectory);

            if (string.Equals(left, right, StringComparison.OrdinalIgnoreCase))
                return true;

            // legendary rejestruje katalog gry - dopuszczamy ścieżkę wskazującą podkatalog "AmongUs".
            return string.Equals(left, Path.Combine(right, "AmongUs"), StringComparison.OrdinalIgnoreCase)
                || string.Equals(Path.Combine(left, "AmongUs"), right, StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeDirectoryPath(string path)
        {
            string full;
            try
            {
                full = Path.GetFullPath(path);
            }
            catch (Exception)
            {
                full = path;
            }

            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static string ResolveEpicBaseInstallDirectory(ModConfiguration modConfig)
        {
            return EpicInstallPathResolver.GetBaseInstallDirectory(modConfig.InstallPath, PathSettings.ModsInstallPath, modConfig.ModName);
        }

        internal static string ResolveEpicGameExePath(string baseInstallDirectory)
        {
            var epicExePath = EpicInstallPathResolver.GetExpectedGameExePath(baseInstallDirectory);
            if (File.Exists(epicExePath))
                return epicExePath;

            return Path.Combine(baseInstallDirectory, "Among Us.exe");
        }

        internal void EnsureEpicPayloadInsideGameDirectory(string baseInstallDirectory)
        {
            var gameDirectory = Path.Combine(baseInstallDirectory, "AmongUs");
            if (!Directory.Exists(gameDirectory))
                return;

            foreach (var directory in Directory.GetDirectories(baseInstallDirectory))
            {
                var name = Path.GetFileName(directory);
                if (string.Equals(name, "AmongUs", StringComparison.OrdinalIgnoreCase))
                    continue;

                // Kopia zapasowa transakcji (.backup-/.recovery-) jest ostatnim śladem poprzedniej wersji
                // i czeka na decyzję użytkownika. Wchłonięta do katalogu gry zostałaby usunięta razem z nim
                // przy następnej instalacji, choć UI obiecało „zachowaj ten folder" (SUS-58).
                if (ModInstallTransaction.IsTransactionLeftover(directory))
                    continue;

                MoveDirectoryContent(directory, Path.Combine(gameDirectory, name));
                TryDeleteEmptyDirectory(directory);
            }

            foreach (var file in Directory.GetFiles(baseInstallDirectory))
            {
                var name = Path.GetFileName(file);
                if (string.Equals(name, ".susmodder-install.json", StringComparison.OrdinalIgnoreCase))
                    continue;

                var destination = Path.Combine(gameDirectory, name);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination, overwrite: true);
                TryDeleteFile(file);
            }
        }

        private static void MoveDirectoryContent(string sourceDirectory, string destinationDirectory)
        {
            Directory.CreateDirectory(destinationDirectory);

            foreach (var file in Directory.GetFiles(sourceDirectory))
            {
                var destination = Path.Combine(destinationDirectory, Path.GetFileName(file));
                File.Copy(file, destination, overwrite: true);
                TryDeleteFile(file);
            }

            foreach (var directory in Directory.GetDirectories(sourceDirectory))
            {
                MoveDirectoryContent(directory, Path.Combine(destinationDirectory, Path.GetFileName(directory)));
                TryDeleteEmptyDirectory(directory);
            }
        }

        private static void TryDeleteFile(string file)
        {
            try { File.Delete(file); }
            catch { /* best effort cleanup */ }
        }

        private static void TryDeleteEmptyDirectory(string directory)
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(directory).Any())
                    Directory.Delete(directory);
            }
            catch { /* best effort cleanup */ }
        }
    }
}
