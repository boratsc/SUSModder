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
        /// Manager naprawy Epica: izolowana instalacja przypiętej gry na <paramref name="legendaryConfigDirectory"/>.
        /// Sesja Epic jest tylko czytana z konfiguracji użytkownika i kopiowana do konfiguracji operacji (bez zapisu
        /// w miejscu użytkownika); bez sesji manager zatrzyma operację przed uruchomieniem legendary.
        /// </summary>
        /// <remarks>
        /// Kopiowanie idzie przez <see cref="RepairSessionCopyGuard"/>: katalog bez prywatnego ACL dostaje zero plików,
        /// a nieudana kopia (link, błąd) zatrzymuje operację — manager nie startuje legendary na niepełnej sesji.
        /// Błędy nie logują ścieżek ani treści sesji.
        /// </remarks>
        internal virtual IIsolatedEpicGameInstaller CreateIsolatedGameInstaller(
            string legendaryConfigDirectory,
            LegendaryCommandRunner commandRunner)
        {
            // Sesja użytkownika jest tylko czytana; niezapewniona kopia = manager bez zdolności instalacji gry.
            // Nieskopiowane pliki sesji same w sobie nie łamią instalacji (manager sprawdza pliki sesji przed startem),
            // więc decyduje wynik kopii: brak sesji/metadanych albo jakikolwiek błąd zatrzymuje operację wcześniej.
            var sessionCopied = CopyUserSessionReadOnly(legendaryConfigDirectory);
            return new IsolatedEpicVersionManager(
                _output, manifestDirectory,
                (executablePath, arguments, timeout, onOutput, configDirectory) =>
                    commandRunner(arguments, timeout, onOutput),
                legendaryConfigDirectory,
                sessionCopied ? null : DownloadVerificationCodes.IsolatedSessionMissing);
        }

        /// <summary>
        /// Manager izolowanej instalacji, którego polecenia legendary przechodzą przez runner APLIKACJI
        /// (ten sam, który obsługuje zwykłą instalację Epic): test podstawia w nim symulację, produkcja —
        /// prawdziwy proces aplikacji. Dodatkowo manager korzysta z transportu pobierania aplikacji, więc
        /// instalacja gry nie tworzy własnego klienta HTTP.
        /// </summary>
        internal IIsolatedEpicGameInstaller CreateIsolatedGameInstallerWithRunner(
            string legendaryConfigDirectory,
            LegendaryConfigCommandRunner configCommandRunner)
        {
            var sessionCopied = CopyUserSessionReadOnly(legendaryConfigDirectory);
            var isolated = new IsolatedEpicVersionManager(
                _output, manifestDirectory, configCommandRunner, legendaryConfigDirectory,
                sessionCopied ? null : DownloadVerificationCodes.IsolatedSessionMissing);
            isolated._downloadContent = _downloadContent;
            return isolated;
        }

        /// <summary>
        /// Faktyczny katalog przypiętych manifestów: gdy przekazana ścieżka jest względna (`"manifest.manifest"`), plik
        /// leży w katalogu narzędzia — tak liczy go instalacja i naprawa; pusty wpis to katalog aplikacji.
        /// </summary>
        private static string ResolveManifestDirectory(string? configured)
            => string.IsNullOrEmpty(configured)
                ? AppDomain.CurrentDomain.BaseDirectory
                : Path.IsPathRooted(configured)
                    ? configured!
                    : Path.GetFullPath(configured, AppDomain.CurrentDomain.BaseDirectory);

        /// <summary>
        /// Kopiuje do konfiguracji operacji dane użytkownika, które są tylko czytane: pliki sesji Epic oraz metadane gry
        /// z adresami CDN. Źródło pozostaje nietknięte; brak danych = brak zdolności instalacji gry (fail closed).
        /// Katalog docelowy jest już przygotowany, ale jego własny ACL jest tu ponownie potwierdzany przez guard: każde
        /// kopiowanie idzie przez <see cref="RepairSessionCopyGuard"/>, które odmawia linków i katalogów bez prywatnego ACL.
        /// </summary>
        /// <returns>true gdy każda wymagana kopia się powiodła.</returns>
        private bool CopyUserSessionReadOnly(string targetConfigDirectory)
        {
            var source = LegendaryBaseUrlState.ResolveConfigDirectory();
            if (PathsEqual(source, targetConfigDirectory))
                return true;

            if (!RepairSessionCopyGuard.IsPrivateDirectory(targetConfigDirectory))
            {
                _output.Write("[IsolatedEpic] Katalog operacji naprawy bez prywatnego ACL — sesja nie zostanie skopiowana.");
                return false;
            }

            var target = new DirectoryInfo(targetConfigDirectory);
            var copied = true;

            // Co najmniej jeden plik sesji jest wymagany: bez sesji legendary nie pobierze buildów.
            var anySession = false;
            foreach (var name in RepairSessionCopyGuard.SessionFiles)
            {
                var sourceFile = Path.Combine(source, name);
                if (!File.Exists(sourceFile))
                    continue;
                anySession = true;
                if (!RepairSessionCopyGuard.TryCopyRegularFile(
                        sourceFile, Path.Combine(target.FullName, name), target))
                {
                    copied = false;
                }
            }

            if (!anySession)
            {
                _output.Write("[IsolatedEpic] Brak sesji Epic do skopiowania — operacja zatrzymana.");
                return false;
            }

            // Metadane gry z base_urls (bez nich przypięty install nie pobierze buildów na świeżej konfiguracji).
            var metadataSource = Path.Combine(source, "metadata", $"{EpicAppId}.json");
            if (!File.Exists(metadataSource) || RepairSessionCopyGuard.IsReparsePoint(Path.Combine(source, "metadata")))
            {
                _output.Write("[IsolatedEpic] Brak metadanych gry do skopiowania — operacja zatrzymana.");
                return false;
            }

            var metadataTarget = RepairSessionCopyGuard.CreatePrivateDirectory(target.FullName, "metadata");
            if (metadataTarget == null ||
                !RepairSessionCopyGuard.TryCopyRegularFile(
                    metadataSource, Path.Combine(metadataTarget.FullName, $"{EpicAppId}.json"), metadataTarget))
            {
                copied = false;
            }

            if (!copied)
                _output.Write("[IsolatedEpic] Kopiowanie konfiguracji operacji nie powiodło się — operacja zatrzymana.");
            return copied;
        }

        private static bool PathsEqual(string left, string right)
            => InstallTargetBinding.Matches(left, right);

        /// <summary>
        /// Instaluje przypiętą wersję gry do wskazanego katalogu na osobnej konfiguracji legendary
        /// (LEGENDARY_CONFIG_PATH procesu), więc operacja nie może zmienić ani odwołać instalacji
        /// zarejestrowanej w konfiguracji użytkownika. Manifest nadal trafia do wspólnego katalogu.
        /// </summary>
        /// <returns>null w bazowym <see cref="EpicVersionManager"/> — izolację zapewnia override narzędzia.</returns>
        internal virtual Task<bool?> InstallIsolatedPinnedGameAsync(
            string amongVersion,
            string targetInstallPath,
            string isolatedConfigDirectory,
            CancellationToken ct = default)
            => Task.FromResult<bool?>(null);

        internal bool IsRegisteredInConfig(string configDirectory)
            => LegendaryBaseUrlState.IsRegistered(configDirectory, EpicAppId);
    }
}
