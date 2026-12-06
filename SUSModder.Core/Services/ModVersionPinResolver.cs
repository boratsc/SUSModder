using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Services
{
    public sealed class ModVersionPinResolver
    {
        public enum AmongVersionSourceMode
        {
            NormalizeForInstall,
            StrictRawForRepair
        }
        private readonly IDiagnosticsOutput _log;
        private ModVersionService? _versionService;

        public ModVersionPinResolver(IDiagnosticsOutput log, ModVersionService? versionService = null)
        {
            _log = log;
            _versionService = versionService;
        }

        public async Task<(ModConfiguration? Config, string? Error)> ResolveAsync(
            ModConfiguration match, string? version, AmongVersionSourceMode mode, CancellationToken ct = default)
        {
            var config = CloneForInstall(match, version);
            if (IsLatestVersion(version))
                return (config, null);

            var (amongVersion, error) = await ResolveAmongVersionAsync(match, config.ModVersion, mode, ct);
            if (error != null)
                return (null, error);
            config.AmongVersion = amongVersion!;
            return (config, null);
        }

        /// <summary>
        /// Wersja gry dla pinu: katalog (current + releases), potem historia. Zwykła instalacja/aktualizacja bez zmian
        /// (kandydaci normalizowani i porównywani po znormalizowanej wartości). Naprawa porównuje surowo — odstające
        /// spacje albo nierozróżnialne warianty to błąd przed jakimkolwiek zgadywaniem.
        /// </summary>
        private async Task<(string? AmongVersion, string? Error)> ResolveAmongVersionAsync(
            ModConfiguration match,
            string requestedVersion,
            AmongVersionSourceMode mode,
            CancellationToken ct)
            => mode == AmongVersionSourceMode.NormalizeForInstall
                ? await ResolveAmongVersionNormalizedAsync(match, requestedVersion, ct)
                : await ResolveAmongVersionStrictRawAsync(match, requestedVersion, ct);

        private async Task<(string? AmongVersion, string? Error)> ResolveAmongVersionNormalizedAsync(
            ModConfiguration match,
            string requestedVersion,
            CancellationToken ct)
        {
            var catalogCandidates = DistinctAmongVersions((match.AvailableReleases?
                .Where(r => string.Equals(r.Version, requestedVersion, StringComparison.OrdinalIgnoreCase))
                .Select(r => r.AmongVersion) ?? Enumerable.Empty<string>())
                .Append(string.Equals(match.ModVersion, requestedVersion, StringComparison.OrdinalIgnoreCase)
                    ? match.AmongVersion
                    : null));

            if (catalogCandidates.Count == 1)
                return (catalogCandidates[0], null);

            if (catalogCandidates.Count > 1)
                return (null, "mod_pack_full_mod_among_version_unresolved");

            try
            {
                var versionService = _versionService ??= new ModVersionService(_log);
                var history = await versionService.GetVersionHistoryAsync(match.Id, ct);
                var historyCandidates = DistinctAmongVersions(history
                    .Where(v => string.Equals(v.ModVersion, requestedVersion, StringComparison.OrdinalIgnoreCase))
                    .Select(v => v.AmongVersion));

                if (historyCandidates.Count == 1)
                    return (historyCandidates[0], null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPackInstaller] Nie udało się pobrać historii wersji moda {match.Id}: {ex.Message}");
            }

            _log.Write($"[ModPackInstaller] Brak jednoznacznego AmongVersion dla moda {match.Id} w wersji '{requestedVersion}'.");
            return (null, "mod_pack_full_mod_among_version_unresolved");
        }

        /// <summary>
        /// Naprawa: źródłem jest SUROWA wartość katalogu/historii dla pinu (bez normalizacji kandydatów), więc odstające
        /// spacje i warianty, które normalizacja by skleiła, są rozstrzygane jawnie. Brak / kilkuwariantowość / wariant
        /// nie będący dokładną datą = fail-closed.
        /// </summary>
        private async Task<(string? AmongVersion, string? Error)> ResolveAmongVersionStrictRawAsync(
            ModConfiguration match,
            string requestedVersion,
            CancellationToken ct)
        {
            // Surowe źródła katalogu (current + releases): bez Trim, bez scalania wariantów zapisu.
            var catalogRaw = (match.AvailableReleases?
                    .Where(r => MatchesPinnedVersion(r.Version, requestedVersion))
                    .Select(r => r.AmongVersion) ?? Enumerable.Empty<string?>())
                .Append(MatchesPinnedVersion(match.ModVersion, requestedVersion) ? match.AmongVersion : null)
                .Where(v => v != null)
                .Select(v => v!)
                .ToList();

            // Wyłącznie BRAK kandydata pozwala pytać historię: obecny, ale nierozstrzygnięty katalog to błąd — wtedy
            // historia z poprawną datą nie może przykryć wadliwego źródła, które naprawa miałaby zainstalować.
            var catalog = SelectStrictRawCandidate(catalogRaw, $"katalogu moda {match.Id} w wersji '{requestedVersion}'");
            if (catalog.AmongVersion != null)
                return catalog;

            if (catalogRaw.Count > 0)
                return catalog;

            List<ModVersionHistory> history;
            try
            {
                var versionService = _versionService ??= new ModVersionService(_log);
                history = await versionService.GetVersionHistoryAsync(match.Id, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPackInstaller] Nie udało się pobrać historii wersji moda {match.Id}: {ex.Message}");
                return (null, "mod_pack_full_mod_among_version_unresolved");
            }

            var historyRaw = history
                .Where(v => MatchesPinnedVersion(v.ModVersion, requestedVersion))
                .Select(v => v.AmongVersion)
                .ToList();

            return SelectStrictRawCandidate(historyRaw, $"historii moda {match.Id} w wersji '{requestedVersion}'");
        }

        /// <summary>
        /// Wersja pinu dla HISTORII: porównywana po trimie i bez wielkości liter. Wystarcza w obu trybach, bo samą
        /// odstającą wartość AmongVersion (spacje/warianty) rozstrzyga dopiero <see cref="SelectStrictRawCandidate"/>
        /// w trybie naprawy — a pin z odstającymi spacjami po trimie i tak nie zgadza się z wersją wpisu.
        /// </summary>
        private static bool MatchesPinnedVersion(string? candidate, string requestedVersion)
            => string.Equals(candidate?.Trim(), requestedVersion, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Jeden surowy kandydat: obecny, dokładna data, bez odstających spacji i bez dwóch różnych wartości. Wszystko
        /// inne = błąd (fail-closed). Zwraca surowy string — bez normalizacji.
        /// </summary>
        private (string? AmongVersion, string? Error) SelectStrictRawCandidate(
            IEnumerable<string?> rawCandidates,
            string where)
        {
            var candidates = rawCandidates.ToList();

            // Odstająca spacja (np. " 2026-8-18") przechodziłaby normalizację; naprawa musi ją odrzucić, nie przyciąć.
            var spaced = candidates.FirstOrDefault(
                c => !string.IsNullOrWhiteSpace(c) && c != c!.Trim());
            if (spaced != null)
            {
                _log.Write($"[ModPackInstaller] Naprawa: odstające spacje w AmongVersion ({where}): '{spaced}'.");
                return (null, "mod_pack_full_mod_among_version_unresolved");
            }

            if (candidates.Any(c => !string.IsNullOrEmpty(c) && !ModPackInstaller.IsExactGameVersion(c)))
                return (null, "mod_pack_full_mod_among_version_unresolved");

            var valid = candidates
                .Where(c => !string.IsNullOrEmpty(c))
                .Select(c => c!)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            if (valid.Count == 1)
                return (valid[0], null);

            _log.Write(
                $"[ModPackInstaller] Naprawa: brak jednoznacznej dokładnej daty AmongVersion ({where}); " +
                $"kandydaci=[{string.Join(", ", candidates.Select(c => c ?? "<null>"))}].");
            return (null, "mod_pack_full_mod_among_version_unresolved");
        }

        private static List<string> DistinctAmongVersions(IEnumerable<string?> candidates) => candidates
            .Select(AmongUsVersionHelper.NormalizeAmongVersion)
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        internal static bool IsLatestVersion(string? version) =>
            string.IsNullOrWhiteSpace(version) ||
            string.Equals(version.Trim(), "latest", StringComparison.OrdinalIgnoreCase);

        internal static ModConfiguration CloneForInstall(ModConfiguration source, string? version)
        {
            var clone = new ModConfiguration
            {
                Id = source.Id,
                ModName = source.ModName,
                ModType = source.ModType,
                ModVersion = source.ModVersion,
                AmongVersion = source.AmongVersion,
                GitHubRepoOrLink = source.GitHubRepoOrLink,
                EpicGitHubRepoOrLink = source.EpicGitHubRepoOrLink,
                Description = source.Description,
                PngFileName = source.PngFileName,
                DllInstallPath = source.DllInstallPath,
                InstallPath = source.InstallPath
            };

            var requestedVersion = version?.Trim();
            if (!IsLatestVersion(requestedVersion))
            {
                clone.ModVersion = requestedVersion!;
            }

            return clone;
        }

    }
}
