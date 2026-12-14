using SUSModder.Core.Diagnostics;
using System.Diagnostics;
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace SUSModder.Core.GameIntegration
{
    public partial class EpicVersionManager
    {
        /// <summary>
        /// Czy ścieżka wskazuje na właściwe narzędzie legendary.exe.
        /// </summary>
        private bool IsLegendaryToolPath(string executablePath) =>
            string.Equals(executablePath, legendaryPath, StringComparison.OrdinalIgnoreCase);

        private async Task<TrackedLegendaryProcess?> StartTrackedLegendaryAsync(ProcessStartInfo startInfo)
        {
            using var gate = await LegendaryOperationGate.AcquireAsync(CancellationToken.None);
            if (IsLegendaryBlocked() || !await EnsureToolIsRunnableAsync())
                return null;

            // Blokada mogła zostać ustawiona po sprawdzeniu powyżej (inny proces przekroczył limit) - decyduje start pod zamkiem.
            Process? process = null;
            if (!LegendaryProcessGuard.TryStart(() => (process = Process.Start(startInfo)) != null))
                return null;

            LegendaryOperationGate.RegisterOperationStart();
            return new TrackedLegendaryProcess(process!);
        }

        internal static async Task<(int ExitCode, string Stdout, string Stderr, bool TimedOut)> ReadLegendaryProcessAsync(
            Process process, TimeSpan timeout)
        {
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeout);
            try
            {
                await process.WaitForExitAsync(cts.Token);
                return (process.ExitCode, await stdout.WaitAsync(cts.Token), await stderr.WaitAsync(cts.Token), false);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                LegendaryProcessGuard.MarkUnfinished();
                await TerminateLegendaryProcessAsync(process);
                return (-1, string.Empty, string.Empty, true);
            }
            catch
            {
                LegendaryProcessGuard.MarkUnfinished();
                await TerminateLegendaryProcessAsync(process);
                throw;
            }
        }

        /// <summary>Weryfikuje zaufanie przed startem; naprawę planuje aplikacja po wyborze trybu Epic.</summary>
        private async Task<bool> EnsureToolIsRunnableAsync(CancellationToken ct = default)
        {
            if (!File.Exists(legendaryPath))
            {
                Write("[Legendary] Brak legendary.exe — nie uruchamiam.");
                return false;
            }

            var provider = _versionProvider ??= CreateDefaultVersionProvider();
            if (provider == null)
            {
                // Brak serwisa wersji — nie mamy jak ocenić zaufania, więc nie uruchamiamy.
                Write("[Legendary] Brak serwisa wersji narzędzia — nie uruchamiam legendary.exe.");
                return false;
            }

            var inspection = await provider.InspectInstalledAsync(ct);

            switch (inspection.Trust)
            {
                case LegendaryToolTrust.Trusted:
                    return true;

                case LegendaryToolTrust.TrustedButNotSelected:
                    // Binarka SUSModder, ale inna niż wybrana — uruchomić można,
                    // wymiana na właściwą wersję nastąpi w tle (planowana przez aplikację).
                    Write("[Legendary] Zainstalowana wersja to inna niż wybrana — uruchamiam.");
                    return true;

                default:
                    // Nieznana suma albo brak pliku — nie uruchamiamy obcego pliku.
                    Write("[Legendary] Zainstalowany plik nie jest zaufany — nie uruchamiam go.");
                    return false;
            }
        }

        /// <summary>
        /// Domyślny serwis wersji narzędzia (z ustawieniami aplikacji).
        /// </summary>
        private static ILegendaryVersionProvider? CreateDefaultVersionProvider()
        {
            try
            {
                return new LegendaryVersionService();
            }
            catch (Exception ex)
            {
                AppDiagnostics.Write($"[Legendary] Nie udało się utworzyć serwisa wersji: {ex.Message}");
                return null;
            }
        }
    }
}
