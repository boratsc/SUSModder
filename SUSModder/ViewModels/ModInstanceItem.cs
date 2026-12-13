using System;
using System.Globalization;
using System.Linq;
using ReactiveUI;
using SUSModder.Core.Configuration;
using SUSModder.Core.Models;
using SUSModder.Core.Services.Localization;
using SUSModder.ViewModels.Helpers;

namespace SUSModder.ViewModels
{
    /// <summary>
    /// Prezentacja lokalnej instancji modpacka w UI (Moje zestawy).
    /// </summary>
    public class ModInstanceItem : ReactiveObject
    {
        // ── Statyczny dostęp do lokalizacji (jak w ModItem) ──
        private static ILocalizationService? _loc;

        public static void InitializeLocalization(ILocalizationService localizationService)
        {
            _loc = localizationService;
        }

        /// <summary>
        /// Etykiety wiersza. Fallback: własny serwis (czyta tłumaczenia ze zasobów) — statyczny serwis ustawia się
        /// dopiero przy starcie okna, a wiersz powstaje też przy budowie listy i w testach bez DI.
        /// </summary>
        private static ILocalizationService EffectiveLoc => _loc ??= new Services.Localization.LocalizationService();

        private bool _isBusy;
        private int _progress;
        private string _statusMessage = string.Empty;
        private bool _hasUpdateAvailable;
        private bool _isCheckedForBulk;
        private ModPackUpdateInfo? _packUpdateInfo;
        private ModPackRepairCheckResult? _repairCheck;
        private bool _isCheckingRepair;
        private bool _isRepairing;
        private bool _repairPaused;
        private bool _isRepairActionRunning;
        private string? _versionedIconKey;
        private readonly ModConfiguration? _catalogMod;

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

        public ModInstanceItem(
            ModInstance instance,
            string? pngFileName,
            int dllCount,
            bool hasTouConfig,
            ModConfiguration? catalogMod = null,
            string? sourcePackCode = null)
        {
            Instance = instance;
            _sourcePackCode = string.IsNullOrWhiteSpace(sourcePackCode) ? instance.SourcePackCode : sourcePackCode;
            PngFileName = pngFileName ?? string.Empty;
            DllCount = dllCount;
            HasTouConfig = hasTouConfig;
            _catalogMod = catalogMod;
        }

        public ModInstance Instance { get; }

        /// <summary>
        /// Kod paczki do odszukania po naprawie. Naprawa tworzy wpis od nowa (nowe InstanceId), więc UI pamięta
        /// kod paczki, którego sprawdzenie pokazało użytkownikowi.
        /// </summary>
        private string? _sourcePackCode;
        public string? SourcePackCode => _sourcePackCode ?? Instance.SourcePackCode;

        public string InstanceId => Instance.InstanceId;
        public string DisplayName => Instance.DisplayName;
        public string BaseModName => Instance.BaseModName;
        public string FullModVersion => Instance.FullModVersion;
        public string AmongVersion => Instance.AmongVersion;
        public string InstallPath => Instance.InstallPath;
        public string Origin => Instance.Origin;
        public int BaseModId => Instance.BaseModId;
        public string PngFileName { get; }
        public int DllCount { get; }
        public bool HasTouConfig { get; }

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

        /// <summary>
        /// Tylko do porównania: ta sama wersja gry zapisana kropkami albo myślnikami jest równa.
        /// Niejednoznaczny zapis traktujemy jako nieznany.
        /// </summary>
        private static string? NormalizeGameVersion(string? version)
        {
            var value = NormalizeVersion(version);
            if (value == null || value.Length > 50 ||
                value.IndexOfAny(['/', '\\', '?', '#']) >= 0 ||
                value.Any(char.IsControl))
                return null;

            var parts = value.Split(['.', '-'], StringSplitOptions.None);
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
                // Porównanie liczbowe: ta sama wersja gry zapisana kropkami i myślnikami jest równa.
                var parts = value.Split(['.', '-'], StringSplitOptions.None).Select(part =>
                {
                    var normalized = part.TrimStart('0');
                    return normalized.Length == 0 ? "0" : normalized;
                });
                return string.Join('.', parts);
            }

            return string.Equals(Canonical(normalizedLeft), Canonical(normalizedRight), StringComparison.Ordinal);
        }

        private bool IsPinned =>
            !Instance.AutoUpdateEnabled &&
            !string.IsNullOrWhiteSpace(Instance.PinnedVersion) &&
            !string.IsNullOrWhiteSpace(FullModVersion) &&
            SameVersion(FullModVersion, Instance.PinnedVersion);

        private bool HasPinnedVersionConflict =>
            !Instance.AutoUpdateEnabled &&
            !string.IsNullOrWhiteSpace(Instance.PinnedVersion) &&
            !string.IsNullOrWhiteSpace(FullModVersion) &&
            !SameVersion(FullModVersion, Instance.PinnedVersion);

        /// <summary>
        /// Wersja zapisana przy zestawie, ale tylko gdy nie koliduje z przypiętą wersją.
        /// Nie poprawiamy danych istniejącej instancji w UI.
        /// </summary>
        public string? DisplayVersion =>
            HasPinnedVersionConflict ? null : NormalizeVersion(FullModVersion);

        public bool HasDisplayVersion => DisplayVersion != null;
        public bool ShowPinnedVersionInfo => IsPinned;

        private ModRelease? CatalogRelease
        {
            get
            {
                var version = DisplayVersion;
                if (version == null || _catalogMod == null)
                    return null;

                var matches = _catalogMod.AvailableReleases
                    .Where(r => SameVersion(r.Version, version))
                    .ToList();
                return matches.Count == 1 ? matches[0] : null;
            }
        }

        public bool ShowBetaBadge => CatalogRelease?.IsBeta == true;
        public string BetaBadgeText => EffectiveLoc.Get("UI.Beta.Badge");

        public string? InstalledAmongVersion => NormalizeGameVersion(Instance.AmongVersion);

        public string? RequiredAmongVersion => NormalizeGameVersion(CatalogRelease?.AmongVersion);

        public bool HasGameVersionMismatch =>
            InstalledAmongVersion != null &&
            RequiredAmongVersion != null &&
            !SameGameVersion(InstalledAmongVersion, RequiredAmongVersion);

        public bool ShowInstalledGameVersionDetails => HasGameVersionMismatch;
        public bool ShowRequiredGameVersionDetails => HasGameVersionMismatch;

        /// <summary>
        /// Wersję gry pokazujemy tylko po rzeczywistym porównaniu z wydaniem o tej samej wersji moda.
        /// </summary>
        public string? DisplayAmongVersion =>
            RequiredAmongVersion != null && SameGameVersion(Instance.AmongVersion, RequiredAmongVersion)
                ? RequiredAmongVersion
                : null;

        public bool ShowGameVersionDetails => !string.IsNullOrWhiteSpace(DisplayAmongVersion);

        public string Subtitle =>
            DisplayVersion == null
                ? BaseModName
                : $"{BaseModName} · v{DisplayVersion.TrimStart('v', 'V')}";

        public string ContentsSummary =>
            HasTouConfig
                ? $"{DllCount} DLL · config ToU"
                : $"{DllCount} DLL";

        /// <summary>E4: alias dla AutomationProperties.Name wiersza listy (styl catalog-list).</summary>
        public string Name => DisplayName;

        /// <summary>
        /// E4: licznik zawartości „1 mod · N DLL" - instancja to zawsze 1 mod FULL + DLL-e.
        /// Presentation-only (wiersz listy, chip i tabela tech szczegółów).
        /// </summary>
        public string PackContentsCount =>
            EffectiveLoc.GetFormatted("UI.Packs.ContentsCountFormat", DllCount);

        /// <summary>E4: podtytuł wiersza zestawu - licznik zawartości + krótki opis (mod bazowy · wersja).</summary>
        public string PackRowSubtitle =>
            string.IsNullOrWhiteSpace(Subtitle) ? PackContentsCount : $"{PackContentsCount} · {Subtitle}";

        /// <summary>
        /// Wpis wstrzymany naprawą: stara instalacja jest już usunięta, a zestaw czeka na ponowienie
        /// (także po restarcie aplikacji). Nigdy nie pokazujemy go jako gotowego do gry.
        /// Stan bierzemy z zapisanego origin, żeby ponowienie działało od pierwszego pokazania listy.
        /// </summary>
        private bool IsRepairPausedCore =>
            string.Equals(Instance.Origin, ModInstanceOrigins.RepairInProgress, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Stan wstrzymany (zapisany origin albo bieżąca naprawa, która już usunęła pliki). Bierzemy go z UI,
        /// ponieważ nowy wpis po ponowieniu ma już nowe InstanceId, a lista odświeża się dopiero po zakończeniu.
        /// </summary>
        public bool IsRepairPaused
        {
            get => IsRepairPausedCore || _repairPaused;
            set
            {
                if (_repairPaused == value)
                    return;

                _repairPaused = value;
                NotifyRepairPausedChanged();
            }
        }

        internal void NotifyRepairPausedChanged()
        {
            this.RaisePropertyChanged(nameof(IsRepairPaused));
            this.RaisePropertyChanged(nameof(ShowLaunchPack));
            this.RaisePropertyChanged(nameof(ShowUpdatePack));
            this.RaisePropertyChanged(nameof(IsLaunchAvailable));
            this.RaisePropertyChanged(nameof(CanSaveTouConfig));
            this.RaisePropertyChanged(nameof(CanStartRepair));
            this.RaisePropertyChanged(nameof(CanRecheckRepair));
            this.RaisePropertyChanged(nameof(ShowRepairStartAction));
            this.RaisePropertyChanged(nameof(ShowRepairResumeAction));
            this.RaisePropertyChanged(nameof(RepairActionLabel));
            this.RaisePropertyChanged(nameof(RepairPausedMessage));
            this.RaisePropertyChanged(nameof(IsRepairPausedCheckFailed));
            this.RaisePropertyChanged(nameof(PackStatusBadge));
            this.RaisePropertyChanged(nameof(ShowStatusInstalled));
            this.RaisePropertyChanged(nameof(IsBulkEligible));
        }

        /// <summary>
        /// Zestaw jest gotowy do uruchomienia po naprawie (sprawdzenie potwierdziło wersję gry).
        /// Wcześniejsze ostrzeżenie o wersji gry nie ma wtedy zastosowania — niesie je już wynik sprawdzenia w Core.
        /// </summary>
        internal void MarkRepairVerified() => IsRepairPaused = false;

        // Wstrzymanego zestawu nie da się uruchomić (nie ma go na dysku) ani zwykle zaktualizować.
        public bool ShowLaunchPack => !ShowStatusUpdate && !IsRepairPaused;
        public bool ShowUpdatePack => ShowStatusUpdate && !IsRepairPaused;
        public bool IsLaunchAvailable => !IsRepairPaused;

        // Zapis configu ToU zmieniłby wpis/snapshot w trakcie naprawy — naprawa przenosi go na nowy wpis.
        public bool CanSaveTouConfig => !IsRepairPaused && !IsRepairing && !IsRepairActionRunning;

        // Po niepełnym sprawdzeniu zestawu przycisk naprawy nie działa w ciszy - pokazuje powód i pozwala sprawdzić ponownie.
        public bool CanRecheckRepair =>
            (ShowRepairRequired && !CanStartRepairCore) ||
            (_repairCheck?.ErrorCode != null && _repairCheck.ErrorCode != "mod_pack_repair_in_progress");

        public bool CanStartRepair => CanStartRepairCore;

        /// <summary>E4: badge wiersza - „Zapisany" albo stan aktualizacji (istniejący stan).</summary>
        public string PackStatusBadge =>
            IsRepairPaused
                ? EffectiveLoc.Get("UI.Packs.Repair.PausedBadge")
                : IsRepairing
                ? EffectiveLoc.Get("UI.Packs.Repair.InProgress")
                : ShowStatusUpdate
                    ? EffectiveLoc.Get("UI.ModStatus.UpdateAvailable")
                    : _repairCheck?.NeedsRepair == true && !IsRepairPaused
                        ? EffectiveLoc.Get("UI.EnvironmentCheck.Status.Error")
                        : EffectiveLoc.Get("UI.Packs.SavedBadge");

        /// <summary>E4: licznik pozycji rozwijanej „Zawartość zestawu" (DLL-e + config ToU).</summary>
        public int PackContentsItemCount => DllCount + (HasTouConfig ? 1 : 0);

        /// <summary>E4: data ostatniej aktualizacji do tabeli tech (dd.MM.yyyy).</summary>
        public string LastUpdatedText =>
            DateTime.TryParse(Instance.UpdatedAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var updated)
                ? updated.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)
                : "—";

        private bool CanCheckCompatibility =>
            !IsBusy &&
            !ShowStatusUpdate &&
            PackUpdateInfo?.CheckSucceeded != false;

        /// <summary>
        /// Zgodność jest uznana za sprawdzoną tylko po porównaniu zapisanej wersji gry
        /// z wydaniem katalogowym o dokładnie tej samej wersji moda.
        /// </summary>
        public bool PackCompatIsReady =>
            CanCheckCompatibility &&
            !HasGameVersionMismatch &&
            _repairCheck?.NeedsRepair != true &&
            _repairCheck?.ErrorCode == null &&
            CatalogRelease != null &&
            SameGameVersion(Instance.AmongVersion, CatalogRelease.AmongVersion);

        public bool PackCompatHasMismatch =>
            !IsBusy &&
            (_repairCheck?.NeedsRepair == true || (CanCheckCompatibility && HasGameVersionMismatch));

        public bool ShowPackCompatNotChecked =>
            !IsBusy &&
            !ShowStatusUpdate &&
            !PackCompatIsReady &&
            !PackCompatHasMismatch;

        /// <summary>Sprawdzenie aktualizacji się nie udało - nie to samo co „jeszcze nie sprawdzono".</summary>
        public bool PackCompatCheckFailed => PackUpdateInfo?.CheckSucceeded == false;

        /// <summary>Nieudane sprawdzenie ma pierwszeństwo nad neutralnym „Nie sprawdzono".</summary>
        public bool ShowPackCompatCheckFailed => PackCompatCheckFailed && ShowPackCompatNotChecked;

        public bool ShowPackCompatUnknown => ShowPackCompatNotChecked && !PackCompatCheckFailed;

        internal ModPackRepairCheckResult? RepairCheck => _repairCheck;

        /// <summary>
        /// Trwa akcja naprawy/ponownego sprawdzenia tego wpisu (dymek potwierdzenia, naprawa). Blokujemy tylko ten
        /// wiersz: inne zestawy można dalej zaktualizować i uruchomić.
        /// </summary>
        public bool IsRepairActionRunning
        {
            get => _isRepairActionRunning;
            set
            {
                if (_isRepairActionRunning == value)
                    return;

                _isRepairActionRunning = value;
                this.RaisePropertyChanged(nameof(IsRepairActionRunning));
                this.RaisePropertyChanged(nameof(IsRepairActionAllowed));
                this.RaisePropertyChanged(nameof(CanSaveTouConfig));
            }
        }

        /// <summary>Przyciski naprawy tego wpisu działają, dopóki nie trwa jego własna akcja naprawy.</summary>
        public bool IsRepairActionAllowed => !IsRepairActionRunning;

        public string? RepairInstalledVersion => NormalizeGameVersion(_repairCheck?.InstalledAmongVersion);
        public string? RepairRequiredVersion => NormalizeGameVersion(_repairCheck?.RequiredAmongVersion);

        public bool ShowRepairRequired => _repairCheck?.NeedsRepair == true;
        public bool ShowRepairUnavailable => ShowRepairRequired && !_repairCheck!.CanRepair && !IsBusy;

        // Dwie akcje naprawy: „Napraw zestaw" (uszkodzony zestaw na dysku) i „Ponów naprawę" (wstrzymany wpis).
        public bool ShowRepairStartAction => CanStartRepair && !IsRepairPaused;
        public bool ShowRepairResumeAction => CanStartRepair && IsRepairPaused;
        public string RepairActionLabel =>
            EffectiveLoc.Get(IsRepairPaused ? "UI.Packs.Repair.ResumeAction" : "UI.Packs.Repair.Action");

        private bool CanStartRepairCore =>
            ShowRepairRequired &&
            _repairCheck!.CanRepair &&
            !string.IsNullOrWhiteSpace(_repairCheck.CheckToken) &&
            !IsBusy &&
            !IsCheckingRepair;
        public bool ShowRepairChecking => IsCheckingRepair && !ShowRepairRequired && !ShowRepairCheckError;
        public bool ShowRepairProgress => IsRepairing;
        public bool ShowRepairCheckError =>
            _repairCheck?.ErrorCode != null && !_repairCheck.NeedsRepair && !IsBusy;

        /// <summary>
        /// Wstrzymany wpis, którego nie dało się przed chwilą sprawdzić (np. brak sieci po awarii). Naprawa nadal
        /// jest nieukończona — wiersz trzyma ten stan i pokazuje „Sprawdź zestaw ponownie" zamiast mowy o usuniętym folderze.
        /// </summary>
        public bool IsRepairPausedCheckFailed => IsRepairPaused && _repairCheck?.ErrorCode != null;

        public string RepairPausedMessage =>
            EffectiveLoc.Get(IsRepairPausedCheckFailed
                ? "UI.Packs.Repair.PausedCheckFailed"
                : "UI.Packs.Repair.PausedMessage");

        public string RepairSummary =>
            _repairCheck != null
                ? ModPackRepairMessages.Required(EffectiveLoc, _repairCheck)
                : string.Empty;

        public string RepairReason =>
            _repairCheck?.ErrorCode != null && !ShowRepairEpicOnlyReason
                ? ModPackRepairMessages.Error(EffectiveLoc, _repairCheck.ErrorCode)
                : string.Empty;

        /// <summary>
        /// Naprawa może tylko dociągnąć grę z konta Epic, więc na Steamie (i modpackach bez instalatora Epic)
        /// mówimy wprost, co zrobić - bez technicznego powodu. To jedyny komunikat wtedy: ogólny błąd
        /// mówiłby „mogły zostać zmienione”, choć naprawa nie ruszyła.
        /// </summary>
        public bool ShowRepairEpicOnlyReason =>
            ShowRepairUnavailable &&
            string.Equals(_repairCheck?.ErrorCode, "mod_pack_repair_epic_vanilla_unavailable", StringComparison.Ordinal);

        public string RepairEpicOnlyReason =>
            EffectiveLoc.Get("UI.Packs.Repair.Errors.EpicGameOnly");

        public bool IsCheckingRepair
        {
            get => _isCheckingRepair;
            internal set
            {
                this.RaiseAndSetIfChanged(ref _isCheckingRepair, value);
                this.RaisePropertyChanged(nameof(ShowRepairChecking));
                this.RaisePropertyChanged(nameof(CanStartRepair));
                this.RaisePropertyChanged(nameof(CanRecheckRepair));
                this.RaisePropertyChanged(nameof(ShowRepairStartAction));
                this.RaisePropertyChanged(nameof(ShowRepairResumeAction));
            }
        }

        public bool IsRepairing
        {
            get => _isRepairing;
            internal set
            {
                this.RaiseAndSetIfChanged(ref _isRepairing, value);
                this.RaisePropertyChanged(nameof(CanSaveTouConfig));
                this.RaisePropertyChanged(nameof(ShowRepairProgress));
                this.RaisePropertyChanged(nameof(CanStartRepair));
                this.RaisePropertyChanged(nameof(CanRecheckRepair));
                this.RaisePropertyChanged(nameof(ShowRepairStartAction));
                this.RaisePropertyChanged(nameof(ShowRepairResumeAction));
                this.RaisePropertyChanged(nameof(PackStatusBadge));
            }
        }

        internal void ApplyRepairCheck(ModPackRepairCheckResult check)
        {
            _repairCheck = check;
            this.RaisePropertyChanged(nameof(RepairCheck));
            this.RaisePropertyChanged(nameof(RepairInstalledVersion));
            this.RaisePropertyChanged(nameof(RepairRequiredVersion));
            this.RaisePropertyChanged(nameof(ShowRepairRequired));
            this.RaisePropertyChanged(nameof(ShowRepairUnavailable));
            this.RaisePropertyChanged(nameof(CanStartRepair));
            this.RaisePropertyChanged(nameof(CanRecheckRepair));
            this.RaisePropertyChanged(nameof(ShowRepairStartAction));
            this.RaisePropertyChanged(nameof(ShowRepairResumeAction));
            this.RaisePropertyChanged(nameof(ShowRepairCheckError));
            this.RaisePropertyChanged(nameof(IsRepairPausedCheckFailed));
            this.RaisePropertyChanged(nameof(RepairPausedMessage));
            this.RaisePropertyChanged(nameof(RepairSummary));
            this.RaisePropertyChanged(nameof(RepairReason));
            this.RaisePropertyChanged(nameof(ShowRepairEpicOnlyReason));
            this.RaisePropertyChanged(nameof(RepairEpicOnlyReason));
            this.RaisePropertyChanged(nameof(PackCompatIsReady));
            this.RaisePropertyChanged(nameof(PackCompatHasMismatch));
            this.RaisePropertyChanged(nameof(ShowPackCompatNotChecked));
            this.RaisePropertyChanged(nameof(PackCompatCheckFailed));
            this.RaisePropertyChanged(nameof(ShowPackCompatCheckFailed));
            this.RaisePropertyChanged(nameof(ShowPackCompatUnknown));
            this.RaisePropertyChanged(nameof(PackStatusBadge));
        }

        public bool IsBusy
        {
            get => _isBusy;
            set
            {
                this.RaiseAndSetIfChanged(ref _isBusy, value);
                this.RaisePropertyChanged(nameof(ShowStatusBusy));
                this.RaisePropertyChanged(nameof(ShowStatusInstalled));
                this.RaisePropertyChanged(nameof(ShowStatusUpdate));
                this.RaisePropertyChanged(nameof(PackCompatIsReady));
                this.RaisePropertyChanged(nameof(PackCompatHasMismatch));
                this.RaisePropertyChanged(nameof(ShowPackCompatNotChecked));
            this.RaisePropertyChanged(nameof(PackCompatCheckFailed));
            this.RaisePropertyChanged(nameof(ShowPackCompatCheckFailed));
            this.RaisePropertyChanged(nameof(ShowPackCompatUnknown));
                this.RaisePropertyChanged(nameof(ShowRepairUnavailable));
                this.RaisePropertyChanged(nameof(CanStartRepair));
                this.RaisePropertyChanged(nameof(CanRecheckRepair));
                this.RaisePropertyChanged(nameof(ShowRepairStartAction));
                this.RaisePropertyChanged(nameof(ShowRepairResumeAction));
                this.RaisePropertyChanged(nameof(ShowRepairCheckError));
                this.RaisePropertyChanged(nameof(IsLaunchAvailable));
            }
        }

        public int Progress
        {
            get => _progress;
            set => this.RaiseAndSetIfChanged(ref _progress, value);
        }

        public string StatusMessage
        {
            get => _statusMessage;
            set => this.RaiseAndSetIfChanged(ref _statusMessage, value);
        }

        public bool HasUpdateAvailable
        {
            get => _hasUpdateAvailable;
            set
            {
                this.RaiseAndSetIfChanged(ref _hasUpdateAvailable, value);
                this.RaisePropertyChanged(nameof(ShowStatusUpdate));
                this.RaisePropertyChanged(nameof(ShowLaunchPack));
                this.RaisePropertyChanged(nameof(ShowUpdatePack));
                this.RaisePropertyChanged(nameof(ShowStatusInstalled));
                this.RaisePropertyChanged(nameof(PackStatusBadge));
                this.RaisePropertyChanged(nameof(PackCompatIsReady));
                this.RaisePropertyChanged(nameof(PackCompatHasMismatch));
                this.RaisePropertyChanged(nameof(ShowPackCompatNotChecked));
            this.RaisePropertyChanged(nameof(PackCompatCheckFailed));
            this.RaisePropertyChanged(nameof(ShowPackCompatCheckFailed));
            this.RaisePropertyChanged(nameof(ShowPackCompatUnknown));
            }
        }

        private string _packUpdateChangesText = string.Empty;

        /// <summary>
        /// Szczegóły aktualizacji paczki (jeśli HasUpdateAvailable = true).
        /// </summary>
        public ModPackUpdateInfo? PackUpdateInfo
        {
            get => _packUpdateInfo;
            set
            {
                this.RaiseAndSetIfChanged(ref _packUpdateInfo, value);
                this.RaisePropertyChanged(nameof(PackUpdateChangesText));
                this.RaisePropertyChanged(nameof(HasManifestPackUpdate));
                this.RaisePropertyChanged(nameof(ShowStatusInstalled));
                this.RaisePropertyChanged(nameof(ShowStatusUpdate));
                this.RaisePropertyChanged(nameof(ShowLaunchPack));
                this.RaisePropertyChanged(nameof(ShowUpdatePack));
                this.RaisePropertyChanged(nameof(PackStatusBadge));
                this.RaisePropertyChanged(nameof(PackCompatIsReady));
                this.RaisePropertyChanged(nameof(PackCompatHasMismatch));
                this.RaisePropertyChanged(nameof(ShowPackCompatNotChecked));
            this.RaisePropertyChanged(nameof(PackCompatCheckFailed));
            this.RaisePropertyChanged(nameof(ShowPackCompatCheckFailed));
            this.RaisePropertyChanged(nameof(ShowPackCompatUnknown));
            }
        }

        /// <summary>
        /// W2: aktualizacja potwierdzona manifestem paczki (PackUpdateInfo) - źródło badge w Discordach
        /// i gate'a aktualizacji. Sticky HasUpdateAvailable (katalog) nie wystarcza: katalog często
        /// wyprzedza pin instancji (normalny stan) i dawałby aktualizację-widmo z pustą listą zmian.
        /// </summary>
        public bool HasManifestPackUpdate => PackUpdateInfo?.HasUpdate == true;

        /// <summary>
        /// Sformatowana lista zmian z ostatniego sprawdzenia aktualizacji paczki (do UI).
        /// </summary>
        public string PackUpdateChangesText
        {
            get => _packUpdateChangesText;
            set => this.RaiseAndSetIfChanged(ref _packUpdateChangesText, value);
        }

        public bool ShowStatusBusy => IsBusy;
        public bool ShowStatusInstalled => !IsBusy && !ShowStatusUpdate && !IsRepairPaused;
        public bool ShowStatusNotInstalled => false;
        // Stan wstrzymany ma własną akcję (Ponów naprawę); aktualizacja nie jest dla niego prawdziwym stanem.
        public bool ShowStatusUpdate => (HasUpdateAvailable || HasManifestPackUpdate) && !IsBusy && !IsRepairPaused;
        public bool IsInstalled => true;

        // Wstrzymany zestaw nie jest gotowy do gry - zbiorcze uruchamianie i aktualizacja go pomijają.
        public bool IsBulkEligible => !IsBusy && !IsRepairPaused;

        public bool IsCheckedForBulk
        {
            get => _isCheckedForBulk;
            set => this.RaiseAndSetIfChanged(ref _isCheckedForBulk, value);
        }
    }
}
