using System;
using System.Collections.Generic;
using System.Linq;
using ReactiveUI;
using SUSModder.Core.Models;
using SUSModder.Core.Services.Localization;
using Velopack;

namespace SUSModder.ViewModels
{
    public class ModItem : ReactiveObject
    {
        // ── Statyczny dostęp do lokalizacji (ustawiany raz przez ModItem.InitializeLocalization) ──
        private static ILocalizationService? _loc;

        /// <summary>
        /// Wywołaj raz przy starcie aplikacji z referencją do serwisu lokalizacji.
        /// </summary>
        public static void InitializeLocalization(ILocalizationService localizationService)
        {
            _loc = localizationService;
        }

        private static ILocalizationService? Loc => _loc;
        private int _id;
        private string _name = string.Empty;
        private string _description = string.Empty;
        private string _pngFileName = string.Empty;
        private string _modVersion = string.Empty;
        private string _amongVersion = string.Empty;
        private string? _installPath;
        private string _gitHubRepoOrLink = string.Empty;
        private string? _epicGitHubRepoOrLink;
        private string _modType = string.Empty;
        private string _dllInstallPath = string.Empty;
        private DateTime? _lastUpdated;
        private bool? _hasRoles;
        private string? _pinnedInstallVersion;
        private bool _disableAutoUpdatePrompt;
        private bool _autoUpdateEnabled;

        // Nowe właściwości dla instalacji
        private bool _isInstalling = false;
        private int _installProgress = 0;
        private string _installStatusMessage = string.Empty;
        private string? _downloadSpeed;
        private bool _showProgress = false;
        private bool _isCheckedForBulk;
        private bool _hasUpdateAvailable;
        private string? _targetInstanceId;
        private string _installedInSummary = string.Empty;
        private int _installedInCount;
        private bool _isFavorite;
        private string _directorySizeText = string.Empty;
        private string? _versionedIconKey;
        private string? _latestStableVersion;
        private string? _latestBetaVersion;
        private bool _isInstalledBeta;
        private FullModInstallation? _cardInstallation;
        private List<ModRelease> _availableReleases = new();

        /// <summary>
        /// Wydania katalogowe tego moda (3.1-11). Pusta lista = brak danych/legacy.
        /// Presentation-only kopia; nie jest zapisywana przez adapter.
        /// </summary>
        public List<ModRelease> AvailableReleases
        {
            get => _availableReleases;
            set
            {
                this.RaiseAndSetIfChanged(ref _availableReleases, value);
                RaiseVersionPresentationChanged();
                this.RaisePropertyChanged(nameof(ShowBetaInstall));
                this.RaisePropertyChanged(nameof(ShowNormalInstall));
            }
        }

        public FullModInstallation? CardInstallation
        {
            get => _cardInstallation;
            set
            {
                this.RaiseAndSetIfChanged(ref _cardInstallation, value);
                RaiseVersionPresentationChanged();
                this.RaisePropertyChanged(nameof(IsPinnedVersionInstall));
                this.RaisePropertyChanged(nameof(ShowBetaInstalledBadge));
            }
        }

        /// <summary>Najnowsze stabilne wydanie z katalogu (null = brak danych).</summary>
        public string? LatestStableVersion
        {
            get => _latestStableVersion;
            set
            {
                this.RaiseAndSetIfChanged(ref _latestStableVersion, value);
                RaiseVersionPresentationChanged();
                this.RaisePropertyChanged(nameof(ShowNewerBetaOnCard));
                this.RaisePropertyChanged(nameof(ShowInstallationSubtitle));
                this.RaisePropertyChanged(nameof(ShowBetaInstall));
                this.RaisePropertyChanged(nameof(ShowNormalInstall));
            }
        }

        /// <summary>Najnowsze wydanie beta z katalogu (null = brak bety lub tryb legacy).</summary>
        public string? LatestBetaVersion
        {
            get => _latestBetaVersion;
            set
            {
                this.RaiseAndSetIfChanged(ref _latestBetaVersion, value);
                RaiseVersionPresentationChanged();
                this.RaisePropertyChanged(nameof(HasAvailableBeta));
                this.RaisePropertyChanged(nameof(AvailableBetaText));
                this.RaisePropertyChanged(nameof(ShowNewerBetaOnCard));
                this.RaisePropertyChanged(nameof(ShowInstallationSubtitle));
                this.RaisePropertyChanged(nameof(ShowBetaInstall));
                this.RaisePropertyChanged(nameof(ShowNormalInstall));
            }
        }

        /// <summary>True, gdy świadomie zainstalowano wydanie beta.</summary>
        public bool IsInstalledBeta
        {
            get => _isInstalledBeta;
            set
            {
                this.RaiseAndSetIfChanged(ref _isInstalledBeta, value);
                RaiseVersionPresentationChanged();
                this.RaisePropertyChanged(nameof(ShowBetaInstalledBadge));
            }
        }

        /// <summary>
        /// Beta jest dostępna i nie jest aktualnie zainstalowaną wersją.
        /// Nie pokazujemy jej dla Vanilla ani bez danych z katalogu.
        /// </summary>
        public bool HasAvailableBeta =>
            !IsVanilla &&
            !string.IsNullOrWhiteSpace(LatestBetaVersion) &&
            !string.Equals(ModVersion, LatestBetaVersion, StringComparison.OrdinalIgnoreCase);

        public bool ShowNewerBetaOnCard =>
            !IsVanilla &&
            SemanticVersion.TryParse(LatestStableVersion?.Trim().TrimStart('v', 'V'), out var stable) &&
            SemanticVersion.TryParse(LatestBetaVersion?.Trim().TrimStart('v', 'V'), out var beta) &&
            beta > stable;

        public bool ShowInstallationSubtitle => IsInstalled || !ShowNewerBetaOnCard;
        public bool ShowBetaInstall => CanInstall && IsFullMod && ShowNewerBetaOnCard &&
            AvailableReleases.Any(r => r.IsBeta && string.Equals(r.Version, LatestBetaVersion, StringComparison.OrdinalIgnoreCase));
        public bool ShowNormalInstall => CanInstall && !ShowBetaInstall;

        /// <summary>Zlinearyzowany tekst „Dostępna beta: X” (PL/EN z lokalizacji).</summary>
        public string AvailableBetaText =>
            string.IsNullOrWhiteSpace(LatestBetaVersion)
                ? string.Empty
                : Loc?.GetFormatted("UI.Beta.Available", LatestBetaVersion)
                  ?? $"Beta available: {LatestBetaVersion}";

        /// <summary>Plakietka BETA przy zainstalowanej wersji beta.</summary>
        public bool ShowBetaInstalledBadge => IsInstalled && (IsInstalledBeta || CardInstallation?.IsBeta == true);

        public string BetaBadgeText => Loc?.Get("UI.Beta.Badge") ?? "BETA";

        // Presentation-only assignment; never written back through ModItemAdapter to game/catalog data.
        public string? VersionedIconKey
        {
            get => _versionedIconKey;
            set
            {
                this.RaiseAndSetIfChanged(ref _versionedIconKey, value);
                this.RaisePropertyChanged(nameof(IconSourceKey));
            }
        }

        public string IconSourceKey => VersionedIconKey is { } key ? "susmodder-icon:" + key : PngFileName;

        public bool IsFavorite
        {
            get => _isFavorite;
            set => this.RaiseAndSetIfChanged(ref _isFavorite, value);
        }

        public bool CanFavorite => Id > 0;

        public string DirectorySizeText
        {
            get => _directorySizeText;
            set
            {
                this.RaiseAndSetIfChanged(ref _directorySizeText, value);
                this.RaisePropertyChanged(nameof(HasDirectorySize));
            }
        }

        public bool HasDirectorySize => !string.IsNullOrEmpty(DirectorySizeText);

        /// <summary>
        /// Gdy ustawione — instalacja DLL dotyczy lokalnej instancji modpacka (Moje zestawy).
        /// </summary>
        public string? TargetInstanceId
        {
            get => _targetInstanceId;
            set => this.RaiseAndSetIfChanged(ref _targetInstanceId, value);
        }

        // ── DLL Auto-Update properties ──
        private bool _dllAutoUpdateEnabled;
        private bool _dllAutoUpdateIsMixed;
        private bool _dllAutoUpdateNotInstalled;
        private int _dllInstallationCount;

        /// <summary>
        /// Auto-aktualizacja DLL włączona (globalnie dla wszystkich lokalizacji).
        /// </summary>
        public bool DllAutoUpdateEnabled
        {
            get => _dllAutoUpdateEnabled;
            set
            {
                this.RaiseAndSetIfChanged(ref _dllAutoUpdateEnabled, value);
                this.RaisePropertyChanged(nameof(DllAutoUpdateLabel));
                this.RaisePropertyChanged(nameof(DllAutoUpdateTooltip));
            }
        }

        /// <summary>
        /// Część lokalizacji ma ON, część OFF (mixed state).
        /// </summary>
        public bool DllAutoUpdateIsMixed
        {
            get => _dllAutoUpdateIsMixed;
            set
            {
                this.RaiseAndSetIfChanged(ref _dllAutoUpdateIsMixed, value);
                this.RaisePropertyChanged(nameof(DllAutoUpdateLabel));
                this.RaisePropertyChanged(nameof(DllAutoUpdateTooltip));
            }
        }

        /// <summary>
        /// DLL nie jest nigdzie zainstalowany.
        /// </summary>
        public bool DllAutoUpdateNotInstalled
        {
            get => _dllAutoUpdateNotInstalled;
            set
            {
                this.RaiseAndSetIfChanged(ref _dllAutoUpdateNotInstalled, value);
                this.RaisePropertyChanged(nameof(DllAutoUpdateLabel));
                this.RaisePropertyChanged(nameof(DllAutoUpdateTooltip));
            }
        }

        /// <summary>
        /// Liczba modów FULL w których zainstalowany jest DLL.
        /// </summary>
        public int DllInstallationCount
        {
            get => _dllInstallationCount;
            set => this.RaiseAndSetIfChanged(ref _dllInstallationCount, value);
        }

        /// <summary>
        /// Etykieta stanu auto-update dla DLL (ON/OFF/MIXED/Nie zainstalowano).
        /// Używa kluczy i18n: UI.DllManager.AutoUpdateEnabled/Disabled/Mixed/NotInstalled.
        /// </summary>
        public string DllAutoUpdateLabel
        {
            get
            {
                if (DllAutoUpdateNotInstalled) return "—";
                if (DllAutoUpdateIsMixed) return Loc?.Get("UI.DllManager.AutoUpdateMixed") ?? "⚠ MIXED";
                return DllAutoUpdateEnabled
                    ? Loc?.Get("UI.DllManager.AutoUpdateEnabled") ?? "✓ ON"
                    : Loc?.Get("UI.DllManager.AutoUpdateDisabled") ?? "OFF";
            }
        }

        /// <summary>
        /// Tooltip dla toggla auto-update DLL.
        /// Używa kluczy i18n: UI.DllManager.AutoUpdateNotInstalled, UI.DllManager.AutoUpdateMixed,
        /// UI.DllManager.AutoUpdateEnabled, UI.DllManager.AutoUpdateDisabled.
        /// </summary>
        public string DllAutoUpdateTooltip
        {
            get
            {
                if (DllAutoUpdateNotInstalled)
                    return Loc?.Get("UI.DllManager.AutoUpdateNotInstalled") ?? "Zainstaluj DLL, aby włączyć auto-update";
                if (DllAutoUpdateIsMixed)
                    return Loc?.Get("UI.DllManager.AutoUpdateMixed") ?? "Niektóre lokalizacje mają różne ustawienia. Kliknij, aby ujednolicić.";
                return DllAutoUpdateEnabled
                    ? Loc?.Get("UI.DllManager.AutoUpdateEnabled") ?? "Auto-update włączone dla wszystkich lokalizacji"
                    : Loc?.Get("UI.DllManager.AutoUpdateDisabled") ?? "Kliknij, aby włączyć auto-update";
            }
        }

        public int Id
        {
            get => _id;
            set
            {
                this.RaiseAndSetIfChanged(ref _id, value);
                this.RaisePropertyChanged(nameof(CanFavorite));
            }
        }

        public string Name
        {
            get => _name;
            set => this.RaiseAndSetIfChanged(ref _name, value);
        }

        public string Description
        {
            get => _description;
            set
            {
                this.RaiseAndSetIfChanged(ref _description, value);
                this.RaisePropertyChanged(nameof(CatalogRowSubtitle));
            }
        }

        public string PngFileName
        {
            get => _pngFileName;
            set
            {
                this.RaiseAndSetIfChanged(ref _pngFileName, value);
                this.RaisePropertyChanged(nameof(IconPath));
                this.RaisePropertyChanged(nameof(IconSourceKey));
            }
        }

        public string ModVersion
        {
            get => _modVersion;
            set
            {
                this.RaiseAndSetIfChanged(ref _modVersion, value);
                RaiseVersionPresentationChanged();
                this.RaisePropertyChanged(nameof(IsPinnedVersionInstall));
                this.RaisePropertyChanged(nameof(IsAutoUpdateToggleVisible));
                this.RaisePropertyChanged(nameof(HasAvailableBeta));
            }
        }

        public string AmongVersion
        {
            get => _amongVersion;
            set
            {
                this.RaiseAndSetIfChanged(ref _amongVersion, value);
                RaiseVersionPresentationChanged();
            }
        }

        public string? InstallPath
        {
            get => _installPath;
            set
            {
                if (!string.Equals(_installPath, value, StringComparison.OrdinalIgnoreCase))
                    CardInstallation = null;
                this.RaiseAndSetIfChanged(ref _installPath, value);
                this.RaisePropertyChanged(nameof(IsInstalled));
                RaiseVersionPresentationChanged();
                this.RaisePropertyChanged(nameof(ShowInstallationSubtitle));
                this.RaisePropertyChanged(nameof(ShowBetaInstall));
                this.RaisePropertyChanged(nameof(ShowNormalInstall));
                this.RaisePropertyChanged(nameof(CanInstall));
                this.RaisePropertyChanged(nameof(CanUninstall));
                this.RaisePropertyChanged(nameof(IsPinnedVersionInstall));
                this.RaisePropertyChanged(nameof(IsAutoUpdateToggleVisible));
                this.RaisePropertyChanged(nameof(ShowStatusInstalled));
                this.RaisePropertyChanged(nameof(ShowStatusNotInstalled));
                this.RaisePropertyChanged(nameof(ShowBetaInstalledBadge));
            }
        }

        public string? PinnedInstallVersion
        {
            get => _pinnedInstallVersion;
            set
            {
                this.RaiseAndSetIfChanged(ref _pinnedInstallVersion, value);
                RaiseVersionPresentationChanged();
                this.RaisePropertyChanged(nameof(IsPinnedVersionInstall));
                this.RaisePropertyChanged(nameof(IsAutoUpdateToggleVisible));
            }
        }

        public bool DisableAutoUpdatePrompt
        {
            get => _disableAutoUpdatePrompt;
            set
            {
                this.RaiseAndSetIfChanged(ref _disableAutoUpdatePrompt, value);
                RaiseVersionPresentationChanged();
                this.RaisePropertyChanged(nameof(IsPinnedVersionInstall));
                this.RaisePropertyChanged(nameof(IsAutoUpdateToggleVisible));
            }
        }

        /// <summary>
        /// Gdy true, aktualizacje tego moda są instalowane automatycznie
        /// (bez wyświetlania dialogu potwierdzenia).
        /// </summary>
        public bool AutoUpdateEnabled
        {
            get => _autoUpdateEnabled;
            set
            {
                this.RaiseAndSetIfChanged(ref _autoUpdateEnabled, value);
            }
        }

        /// <summary>
        /// Czy przełącznik auto-aktualizacji powinien być widoczny.
        /// Tylko dla zainstalowanych modów (nie Vanilla, nie przypiętych wersji).
        /// </summary>
        public bool IsAutoUpdateToggleVisible =>
            IsInstalled && !IsVanilla && !IsPinnedVersionInstall;

        public string GitHubRepoOrLink
        {
            get => _gitHubRepoOrLink;
            set
            {
                this.RaiseAndSetIfChanged(ref _gitHubRepoOrLink, value);
                this.RaisePropertyChanged(nameof(RepositoryDetails));
                this.RaisePropertyChanged(nameof(ShowRepositoryDetails));
            }
        }

        public string? EpicGitHubRepoOrLink
        {
            get => _epicGitHubRepoOrLink;
            set => this.RaiseAndSetIfChanged(ref _epicGitHubRepoOrLink, value);
        }

        public string ModType
        {
            get => _modType;
            set
            {
                this.RaiseAndSetIfChanged(ref _modType, value);
                this.RaisePropertyChanged(nameof(IsVanilla));
                RaiseVersionPresentationChanged();
                this.RaisePropertyChanged(nameof(IsAutoUpdateToggleVisible));
                this.RaisePropertyChanged(nameof(HasAvailableBeta));
                this.RaisePropertyChanged(nameof(ShowNewerBetaOnCard));
                this.RaisePropertyChanged(nameof(ShowInstallationSubtitle));
                this.RaisePropertyChanged(nameof(ShowBetaInstall));
                this.RaisePropertyChanged(nameof(ShowNormalInstall));
            }
        }

        public string DllInstallPath
        {
            get => _dllInstallPath;
            set => this.RaiseAndSetIfChanged(ref _dllInstallPath, value);
        }

        public DateTime? LastUpdated
        {
            get => _lastUpdated;
            set
            {
                this.RaiseAndSetIfChanged(ref _lastUpdated, value);
                this.RaisePropertyChanged(nameof(DetailLastUpdated));
                this.RaisePropertyChanged(nameof(ShowLastUpdatedDetails));
            }
        }

        public bool? HasRoles
        {
            get => _hasRoles;
            set => this.RaiseAndSetIfChanged(ref _hasRoles, value);
        }

        // Nowe właściwości dla instalacji
        public bool IsInstalling
        {
            get => _isInstalling;
            set
            {
                this.RaiseAndSetIfChanged(ref _isInstalling, value);
                this.RaisePropertyChanged(nameof(CanInstall));
                this.RaisePropertyChanged(nameof(ShowBetaInstall));
                this.RaisePropertyChanged(nameof(ShowNormalInstall));
                this.RaisePropertyChanged(nameof(CanUninstall));
                this.RaisePropertyChanged(nameof(ShowStatusBusy));
            }
        }

        public bool IsCheckedForBulk
        {
            get => _isCheckedForBulk;
            set => this.RaiseAndSetIfChanged(ref _isCheckedForBulk, value);
        }

        public bool HasUpdateAvailable
        {
            get => _hasUpdateAvailable;
            set
            {
                this.RaiseAndSetIfChanged(ref _hasUpdateAvailable, value);
                this.RaisePropertyChanged(nameof(ShowStatusUpdate));
            }
        }

        public bool ShowStatusBusy => IsInstalling;
        public bool ShowStatusUpdate => HasUpdateAvailable && !IsInstalling;
        public bool ShowStatusInstalled => IsInstalled && !ShowStatusBusy && !ShowStatusUpdate;
        public bool ShowStatusNotInstalled => !IsInstalled && !ShowStatusBusy;
        public bool IsBulkEligible => !IsVanilla && IsFullMod;

        public bool IsDllBulkEligible => IsDllMod;

        public int InstalledInCount
        {
            get => _installedInCount;
            set
            {
                this.RaiseAndSetIfChanged(ref _installedInCount, value);
                this.RaisePropertyChanged(nameof(InstalledInSummary));
            }
        }

        public string InstalledInSummary
        {
            get => _installedInSummary;
            set => this.RaiseAndSetIfChanged(ref _installedInSummary, value);
        }

        private static string? NormalizeVersion(string? version)
        {
            if (string.IsNullOrWhiteSpace(version))
                return null;

            var value = version.Trim();
            return value.Equals("unknown", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("nieznana", StringComparison.OrdinalIgnoreCase) ||
                   value.Equals("latest", StringComparison.OrdinalIgnoreCase)
                ? null
                : value;
        }

        private static bool SameVersion(string? left, string? right)
        {
            var normalizedLeft = NormalizeVersion(left)?.TrimStart('v', 'V');
            var normalizedRight = NormalizeVersion(right)?.TrimStart('v', 'V');
            return normalizedLeft != null && normalizedRight != null &&
                   string.Equals(normalizedLeft, normalizedRight, StringComparison.OrdinalIgnoreCase);
        }

        private static string? NormalizeGameVersion(string? version)
        {
            var value = NormalizeVersion(version);
            if (value == null || value.Length > 50 ||
                value.IndexOfAny(['/', '\\', '?', '#']) >= 0 ||
                value.Any(char.IsControl))
                return null;

            var separator = value.Contains('.') ? '.' : '-';
            if ((separator == '.' && value.Contains('-')) || (separator == '-' && value.Contains('.')))
                return null;

            var parts = value.Split(separator, StringSplitOptions.None);
            if (parts.Length is < 2 or > 4 ||
                parts[0].Length != 4 ||
                parts.Any(part => part.Length == 0 || part.Any(character => !char.IsAsciiDigit(character))) ||
                !int.TryParse(parts[0], out var year) || year is < 1 or > 9999 ||
                !int.TryParse(parts[1], out var month) || month is < 1 or > 12)
                return null;

            if (parts.Length >= 3 &&
                (!int.TryParse(parts[2], out var day) || day is < 1 || day > DateTime.DaysInMonth(year, month)))
                return null;

            return value;
        }

        private static bool SameGameVersion(string? left, string? right)
        {
            var normalizedLeft = NormalizeGameVersion(left);
            var normalizedRight = NormalizeGameVersion(right);
            if (normalizedLeft == null || normalizedRight == null)
                return false;

            static string Canonical(string value)
            {
                var parts = value.Split(['.', '-'], StringSplitOptions.None).Select(part =>
                {
                    var normalized = part.TrimStart('0');
                    return normalized.Length == 0 ? "0" : normalized;
                });
                return string.Join('.', parts);
            }

            return string.Equals(Canonical(normalizedLeft), Canonical(normalizedRight), StringComparison.Ordinal);
        }

        /// <summary>
        /// Wersja prezentowana w UI. Nie zmienia ModVersion, który jest źródłem instalacji/katalogu.
        /// Dla niezainstalowanego moda wybieramy stabilne wydanie katalogowe; dla zainstalowanego
        /// źródłem jest mapa instalacji albo świadomie przypięta wersja.
        /// </summary>
        public string? DisplayVersion
        {
            get
            {
                if (!IsFullMod)
                    return NormalizeVersion(ModVersion);

                if (IsInstalled)
                {
                    if (CardInstallation != null)
                        return NormalizeVersion(CardInstallation.ModVersion);

                    if (DisableAutoUpdatePrompt && !string.IsNullOrWhiteSpace(PinnedInstallVersion))
                        return SameVersion(ModVersion, PinnedInstallVersion)
                            ? NormalizeVersion(PinnedInstallVersion)
                            : null;

                    // Bez mapy instalacji surowe ModVersion może wskazywać bieżącą betę katalogu.
                    if (SameVersion(ModVersion, LatestBetaVersion))
                        return null;
                }

                return NormalizeVersion(IsInstalled || string.IsNullOrWhiteSpace(LatestStableVersion)
                    ? ModVersion
                    : LatestStableVersion);
            }
        }

        public bool HasDisplayVersion => DisplayVersion != null;

        private ModRelease? DisplayRelease
        {
            get
            {
                var version = DisplayVersion;
                if (!IsFullMod || version == null)
                    return null;

                var matches = AvailableReleases
                    .Where(r => SameVersion(r.Version, version))
                    .ToList();

                if (IsInstalled)
                {
                    var installedIsBeta = CardInstallation?.IsBeta ?? IsInstalledBeta;
                    var channelMatches = matches.Where(r => r.IsBeta == installedIsBeta).ToList();
                    return channelMatches.Count == 1 ? channelMatches[0] : null;
                }

                // Numer stabilny znany, ale katalog ma tylko betę o tym numerze: nie zgadujemy
                // numeru gry bety dla wersji stabilnej (brak danych = null).
                if (SameVersion(version, LatestStableVersion))
                {
                    var stableMatches = matches.Where(r => !r.IsBeta).ToList();
                    return stableMatches.Count == 1 ? stableMatches[0] : null;
                }

                var currentMatches = matches.Where(r => r.IsCurrent).ToList();
                if (currentMatches.Count == 1)
                    return currentMatches[0];

                return matches.Count == 1 ? matches[0] : null;
            }
        }

        public string? InstalledAmongVersion =>
            IsInstalled ? NormalizeGameVersion(CardInstallation?.AmongVersion) : null;

        public string? RequiredAmongVersion =>
            IsFullMod ? NormalizeGameVersion(DisplayRelease?.AmongVersion) : null;

        public bool HasGameVersionMismatch =>
            IsInstalled &&
            IsFullMod &&
            InstalledAmongVersion != null &&
            RequiredAmongVersion != null &&
            !SameGameVersion(InstalledAmongVersion, RequiredAmongVersion);

        public bool ShowInstalledGameVersionDetails => HasGameVersionMismatch;
        public bool ShowRequiredGameVersionDetails => HasGameVersionMismatch;

        /// <summary>Wersja gry powiązana z prezentowanym wydaniem; brak danych = null.</summary>
        public string? DisplayAmongVersion
        {
            get
            {
                var version = DisplayVersion;
                if (version == null)
                    return null;

                if (!IsFullMod)
                    return NormalizeGameVersion(AmongVersion);

                if (IsInstalled && CardInstallation != null)
                {
                    var required = RequiredAmongVersion;
                    return required != null && SameGameVersion(CardInstallation.AmongVersion, required)
                        ? required
                        : null;
                }

                var release = DisplayRelease;
                if (release != null)
                    return NormalizeGameVersion(release.AmongVersion);

                var hasCatalogVersionData = AvailableReleases.Count > 0 ||
                                            !string.IsNullOrWhiteSpace(LatestStableVersion) ||
                                            !string.IsNullOrWhiteSpace(LatestBetaVersion);
                return !hasCatalogVersionData && SameVersion(version, ModVersion)
                    ? NormalizeGameVersion(AmongVersion)
                    : null;
            }
        }

        public bool ShowGameVersionDetails => !string.IsNullOrWhiteSpace(DisplayAmongVersion);

        private static bool UrlMatchesVersion(string? url, string? version)
        {
            if (version == null || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
                return false;

            return uri.AbsolutePath
                .Split('/', StringSplitOptions.RemoveEmptyEntries)
                .Any(segment => SameVersion(Uri.UnescapeDataString(segment), version));
        }

        /// <summary>
        /// Źródło pobrania powiązane z prezentowaną wersją. Niepokazujemy bieżącego adresu bety
        /// obok starszej wersji stabilnej; przy braku pewności wiersz jest ukryty.
        /// </summary>
        public string? RepositoryDetails
        {
            get
            {
                if (!IsFullMod)
                    return string.IsNullOrWhiteSpace(GitHubRepoOrLink) ? null : GitHubRepoOrLink;

                var version = DisplayVersion;
                if (version == null)
                    return null;

                if (IsInstalled)
                    return CardInstallation != null && UrlMatchesVersion(CardInstallation.InstalledFrom, version)
                        ? CardInstallation.InstalledFrom
                        : null;

                return UrlMatchesVersion(GitHubRepoOrLink, version) ? GitHubRepoOrLink : null;
            }
        }

        public bool ShowRepositoryDetails => !string.IsNullOrWhiteSpace(RepositoryDetails);

        /// <summary>Data powiązana z prezentowaną wersją lub mapą instalacji.</summary>
        public DateTime? DetailLastUpdated
        {
            get
            {
                if (IsInstalled && CardInstallation != null)
                    return CardInstallation.LastUpdated == default ? null : CardInstallation.LastUpdated;

                if (!IsFullMod)
                    return LastUpdated;

                var version = DisplayVersion;
                if (version == null || !SameVersion(version, ModVersion) || SameVersion(ModVersion, LatestBetaVersion))
                    return null;

                return LastUpdated;
            }
        }

        public bool ShowLastUpdatedDetails => DetailLastUpdated.HasValue;

        private void RaiseVersionPresentationChanged()
        {
            this.RaisePropertyChanged(nameof(DisplayVersion));
            this.RaisePropertyChanged(nameof(HasDisplayVersion));
            this.RaisePropertyChanged(nameof(InstalledAmongVersion));
            this.RaisePropertyChanged(nameof(RequiredAmongVersion));
            this.RaisePropertyChanged(nameof(HasGameVersionMismatch));
            this.RaisePropertyChanged(nameof(ShowInstalledGameVersionDetails));
            this.RaisePropertyChanged(nameof(ShowRequiredGameVersionDetails));
            this.RaisePropertyChanged(nameof(DisplayAmongVersion));
            this.RaisePropertyChanged(nameof(ShowGameVersionDetails));
            this.RaisePropertyChanged(nameof(RepositoryDetails));
            this.RaisePropertyChanged(nameof(ShowRepositoryDetails));
            this.RaisePropertyChanged(nameof(DetailLastUpdated));
            this.RaisePropertyChanged(nameof(ShowLastUpdatedDetails));
            this.RaisePropertyChanged(nameof(CatalogTypeBadge));
            this.RaisePropertyChanged(nameof(BrowserSubtitle));
            this.RaisePropertyChanged(nameof(CatalogRowSubtitle));
        }

        public string BrowserSubtitle
        {
            get
            {
                var version = DisplayVersion;
                var among = DisplayAmongVersion;
                return version == null
                    ? among ?? string.Empty
                    : $"v{version.TrimStart('v', 'V')}" +
                      (string.IsNullOrWhiteSpace(among) ? string.Empty : $" · {among}");
            }
        }

        public string TypeBadge => IsDllMod ? "DLL" : IsFullMod ? "FULL" : ModType;

        /// <summary>
        /// Etykieta typu dla wiersza katalogu 4.0 (Gra / Pełny mod / BETA / DLL) —
        /// presentation-only, na bazie istniejących stanów typu i bety.
        /// </summary>
        public string CatalogTypeBadge =>
            IsVanilla ? Loc?.Get("ModTypes.Game") ?? "Gra"
            : IsDllMod ? "DLL"
            : DisplayRelease?.IsBeta == true ||
              (DisplayRelease == null && (IsInstalledBeta || CardInstallation?.IsBeta == true))
                ? Loc?.Get("UI.Beta.Badge") ?? "BETA"
            : IsFullMod ? Loc?.Get("ModTypes.Full") ?? "Pełny mod"
            : TypeBadge;

        /// <summary>Podtytuł wiersza katalogu: wersja (z grą) + krótki opis, jedna linia.</summary>
        public string CatalogRowSubtitle =>
            string.IsNullOrWhiteSpace(Description)
                ? BrowserSubtitle
                : string.IsNullOrWhiteSpace(BrowserSubtitle)
                    ? Description
                    : $"{BrowserSubtitle} · {Description}";

        public int InstallProgress
        {
            get => _installProgress;
            set => this.RaiseAndSetIfChanged(ref _installProgress, value);
        }

        public string InstallStatusMessage
        {
            get => _installStatusMessage;
            set => this.RaiseAndSetIfChanged(ref _installStatusMessage, value);
        }

        public string? DownloadSpeed
        {
            get => _downloadSpeed;
            set => this.RaiseAndSetIfChanged(ref _downloadSpeed, value);
        }

        public bool ShowProgress
        {
            get => _showProgress;
            set => this.RaiseAndSetIfChanged(ref _showProgress, value);
        }

        // Właściwość do bindowania ścieżki do ikony
        public string IconPath => $"avares://SUSModder/Assets/{PngFileName}";

        // Pomocnicze właściwości
        public bool IsInstalled => !string.IsNullOrEmpty(InstallPath);
        public bool IsFullMod => ModType.Equals("full", StringComparison.OrdinalIgnoreCase);
        public bool IsDllMod => ModType.Equals("dll", StringComparison.OrdinalIgnoreCase);
        // Lobby Board
        private string? _lobbyRegionBaseUrl;

        public string? LobbyRegionBaseUrl
        {
            get => _lobbyRegionBaseUrl;
            set => this.RaiseAndSetIfChanged(ref _lobbyRegionBaseUrl, value);
        }

        private bool _supportsLobbySharing;

        public bool SupportsLobbySharing
        {
            get => _supportsLobbySharing;
            set => this.RaiseAndSetIfChanged(ref _supportsLobbySharing, value);
        }

        public bool IsVanilla => ModType.Equals("Vanilla", StringComparison.OrdinalIgnoreCase);

        // ── K2: sortowanie katalogu i separator „Niezainstalowane" ──
        private int _popularity30d;
        private bool _showNotInstalledSeparator;
        private bool _showRowSeparator = true;

        /// <summary>Popularność z katalogu (30 dni). 0 = brak danych — sortowanie wg nazwy.</summary>
        public int Popularity30d
        {
            get => _popularity30d;
            set => this.RaiseAndSetIfChanged(ref _popularity30d, value);
        }

        /// <summary>Nagłówek grupy „Niezainstalowane" nad tym wierszem (tylko pierwszy wiersz grupy).</summary>
        public bool ShowNotInstalledSeparator
        {
            get => _showNotInstalledSeparator;
            set => this.RaiseAndSetIfChanged(ref _showNotInstalledSeparator, value);
        }

        /// <summary>Dolna linia oddzielająca wiersze; ukryta tuż przed nagłówkiem „Niezainstalowane",
        /// żeby nie dublowała jego linii (podwójna linia).</summary>
        public bool ShowRowSeparator
        {
            get => _showRowSeparator;
            set => this.RaiseAndSetIfChanged(ref _showRowSeparator, value);
        }

        public bool IsPinnedVersionInstall =>
            IsInstalled &&
            DisableAutoUpdatePrompt &&
            !string.IsNullOrWhiteSpace(PinnedInstallVersion) &&
            SameVersion(CardInstallation?.ModVersion ?? ModVersion, PinnedInstallVersion);

        // Nowe właściwości dla kontroli przycisków
        public bool CanInstall => !IsInstalled && !IsInstalling;
        public bool CanUninstall => IsInstalled && !IsInstalling;

        // ── VirusTotal / Security Scan (z configu / DB) ──
        private string? _vtScanStatus;
        private string? _vtPermalink;
        private string? _vtLastCheckedAt;
        private string? _vtStats;
        private string? _vtAiReviewStatus;
        private string? _vtAiReviewSummary;

        public string? VtScanStatus
        {
            get => _vtScanStatus;
            set
            {
                this.RaiseAndSetIfChanged(ref _vtScanStatus, value);
                this.RaisePropertyChanged(nameof(VtStatusEmoji));
                this.RaisePropertyChanged(nameof(VtTooltip));
                this.RaisePropertyChanged(nameof(IsVtClean));
                this.RaisePropertyChanged(nameof(IsVtRisky));
            }
        }

        public string? VtPermalink
        {
            get => _vtPermalink;
            set => this.RaiseAndSetIfChanged(ref _vtPermalink, value);
        }

        public string? VtLastCheckedAt
        {
            get => _vtLastCheckedAt;
            set => this.RaiseAndSetIfChanged(ref _vtLastCheckedAt, value);
        }

        public string? VtStats
        {
            get => _vtStats;
            set
            {
                this.RaiseAndSetIfChanged(ref _vtStats, value);
                this.RaisePropertyChanged(nameof(VtTooltip));
            }
        }

        public string? VtAiReviewStatus
        {
            get => _vtAiReviewStatus;
            set
            {
                this.RaiseAndSetIfChanged(ref _vtAiReviewStatus, value);
                this.RaisePropertyChanged(nameof(VtTooltip));
            }
        }

        public string? VtAiReviewSummary
        {
            get => _vtAiReviewSummary;
            set
            {
                this.RaiseAndSetIfChanged(ref _vtAiReviewSummary, value);
                this.RaisePropertyChanged(nameof(VtTooltip));
            }
        }

        // ── Właściwości pochodne dla UI ──

        /// <summary>Czy mamy jakikolwiek raport VT (status != null).</summary>
        public bool HasVtReport => !string.IsNullOrWhiteSpace(VtScanStatus);

        /// <summary>Czy status to clean.</summary>
        public bool IsVtClean => string.Equals(VtScanStatus, "clean", StringComparison.OrdinalIgnoreCase);

        /// <summary>Czy status to suspicious lub malicious.</summary>
        public bool IsVtRisky =>
            string.Equals(VtScanStatus, "suspicious", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(VtScanStatus, "malicious", StringComparison.OrdinalIgnoreCase);

        /// <summary>Czy mamy permalink.</summary>
        public bool HasVtPermalink => !string.IsNullOrWhiteSpace(VtPermalink);

        /// <summary>Emotka statusu VT do wyświetlenia na karcie.</summary>
        public string VtStatusEmoji => VtScanStatus?.ToLowerInvariant() switch
        {
            "clean" => "\u2705",       // ✅
            "suspicious" => "\u26a0\ufe0f", // ⚠️
            "malicious" => "\u274c",   // ❌
            _ => "\u2754"              // ❔
        };

        /// <summary>Tooltip z wyjaśnieniem statusu VT – używa lokalizacji PL/EN.</summary>
        public string VtTooltip
        {
            get
            {
                var l = Loc;
                if (l == null)
                    return "VirusTotal: no data";

                if (!HasVtReport)
                    return l.Get("SecurityScan.Tooltip.NoData");

                var stats = ParseVtStats();
                var totalEngines = stats.TotalEngines;
                var detected = Math.Max(stats.Malicious, stats.Suspicious);

                string explanation;

                if (IsVtClean)
                {
                    explanation = totalEngines > 0
                        ? l.GetFormatted("SecurityScan.Tooltip.Clean", totalEngines)
                        : l.Get("SecurityScan.Tooltip.CleanNoCount");
                }
                else if (detected <= 2 && totalEngines > 50)
                {
                    explanation = l.GetFormatted("SecurityScan.Tooltip.LowDetection", detected, totalEngines);
                }
                else if (detected <= 5)
                {
                    explanation = l.GetFormatted("SecurityScan.Tooltip.ModerateDetection", detected, totalEngines);
                }
                else
                {
                    explanation = l.GetFormatted("SecurityScan.Tooltip.HighDetection", detected, totalEngines);
                }

                // Dodaj AI review jeśli dostępne
                var aiNote = VtAiReviewStatus switch
                {
                    "ai_review_false_positive_likely" => l.Get("SecurityScan.Tooltip.AiFalsePositive"),
                    "ai_review_risk_confirmed" => l.Get("SecurityScan.Tooltip.AiRiskConfirmed"),
                    "ai_review_inconclusive" => l.Get("SecurityScan.Tooltip.AiInconclusive"),
                    "ai_review_pending" => l.Get("SecurityScan.Tooltip.AiPending"),
                    _ => null
                };

                if (!string.IsNullOrWhiteSpace(aiNote))
                    explanation += $"\n{aiNote}";

                // Data sprawdzenia
                if (!string.IsNullOrWhiteSpace(VtLastCheckedAt))
                {
                    explanation += $"\n{l.Get("SecurityScan.LastChecked")}: {VtLastCheckedAt}";
                }

                // Link
                if (HasVtPermalink)
                {
                    explanation += $"\n{l.Get("SecurityScan.Tooltip.ClickToOpen")}";
                }

                return explanation;
            }
        }

        /// <summary>Parsuje VtStats JSON na liczby.</summary>
        private (int Malicious, int Suspicious, int Undetected, int Harmless, int Timeout, int TotalEngines) ParseVtStats()
        {
            if (string.IsNullOrWhiteSpace(VtStats))
                return (0, 0, 0, 0, 0, 0);

            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(VtStats);
                var root = doc.RootElement;

                int malicious = TryGetInt(root, "malicious");
                int suspicious = TryGetInt(root, "suspicious");
                int undetected = TryGetInt(root, "undetected");
                int harmless = TryGetInt(root, "harmless");
                int timeout = TryGetInt(root, "timeout");
                int total = malicious + suspicious + undetected + harmless + timeout;

                return (malicious, suspicious, undetected, harmless, timeout, total);
            }
            catch
            {
                return (0, 0, 0, 0, 0, 0);
            }
        }

        private static int TryGetInt(System.Text.Json.JsonElement element, string property)
        {
            if (element.TryGetProperty(property, out var prop) && prop.ValueKind == System.Text.Json.JsonValueKind.Number)
                return prop.GetInt32();
            return 0;
        }
    }
}
