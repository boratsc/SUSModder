using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SUSModder.Core.GameIntegration
{
    /// <summary>
    /// Wynik uruchomienia legendary.
    /// </summary>
    public sealed class LegendaryRunResult
    {
        public LegendaryRunResult(int exitCode, IReadOnlyList<string>? standardError = null, bool timedOut = false)
        {
            ExitCode = exitCode;
            StandardError = standardError ?? Array.Empty<string>();
            TimedOut = timedOut;
        }

        public int ExitCode { get; }

        /// <summary>Wynik zakończonego powodzeniem uruchomienia.</summary>
        public static LegendaryRunResult Success() => new(0);

        public IReadOnlyList<string> StandardError { get; }

        /// <summary>
        /// Proces przekroczył limit czasu. Drzewo procesów mogło nie zakończyć się,
        /// więc po takim timeoutcie nie wolno uruchamiać kolejnych operacji legendary.
        /// </summary>
        public bool TimedOut { get; }

        public bool ContainsError(string marker)
            => StandardError.Any(line => line.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Uruchomienie komendy legendary - punkt podmiany w testach (symulowany runner).
    /// </summary>
    public delegate Task<LegendaryRunResult> LegendaryCommandRunner(
        string arguments,
        TimeSpan? timeout,
        Action<string, bool>? onOutput);

    /// <summary>Jak <see cref="LegendaryCommandRunner"/>, ale z jawną ścieżką binarki i konfiguracją procesu.</summary>
    internal delegate Task<LegendaryRunResult> LegendaryConfigCommandRunner(
        string executablePath,
        string arguments,
        TimeSpan? timeout,
        Action<string, bool>? onOutput,
        string? configDirectory);
}
