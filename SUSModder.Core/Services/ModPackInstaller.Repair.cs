using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Storage;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Services;

public sealed partial class ModPackInstaller
{
    private static readonly ConcurrentDictionary<string, byte> ActiveRepairs = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Ostatni stabilny kod porażki instalacji gry (Epic) w bieżącej naprawie.</summary>
    private string? LastEpicFailureCode;

    /// <summary>
    /// Katalog tymczasowy operacji naprawy Epic. Aplikacja nie ustawia go (używa katalogu tymczasowego systemu);
    /// testy wstrzykują katalog sandboxu, żeby operacja nie mogła trafić w konfigurację użytkownika.
    /// </summary>
    private string? _repairTempDirectory;

    /// <summary>
    /// Sprawdza wyłącznie dokładnie zainstalowaną wersję moda: inna wymagana wersja Among Us = naprawa.
    /// Nowsza (albo "latest") wersja paczki nigdy nie jest traktowana jako naprawa.
    /// </summary>
    public Task<ModPackRepairCheckResult> CheckRepairAsync(
        string instanceId,
        ModPack pack,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(instanceId))
        {
            return Task.FromResult(new ModPackRepairCheckResult
            {
                InstanceId = instanceId,
                ErrorCode = "mod_instance_not_found"
            });
        }

        if (_instanceInstaller == null || _instanceRepository == null)
        {
            return Task.FromResult(new ModPackRepairCheckResult
            {
                InstanceId = instanceId,
                ErrorCode = "mod_instance_installer_unavailable"
            });
        }

        return CreateRepairPreparationAsync(instanceId, pack, ct);
    }

    /// <summary>
    /// Po jawnej zgodzie użytkownika odinstalowuje uszkodzony zestaw (folder + wpis) i instaluje tę samą paczkę
    /// od nowa nową instalacją. Token związuje zgodę z celem i manifestem, które pokazało UI.
    /// <paramref name="seedIsolatedConfig"/> to opcjonalny stary hook przygotowania konfiguracji legendary dla Epic;
    /// naprawa Epic nie wymaga już zewnętrznego seeda — sesję i metadane użytkownika czytająco kopiuje manager na
    /// osobną konfigurację operacji. Bez managera naprawa Epic kończy się przed skasowaniem czegokolwiek.
    /// Po nieudanej instalacji UI ponawia naprawę, gdy wpis z tym samym packCode jest w stanie uszkodzonym; żaden
    /// krok nie może zgłosić sukcesu, jeśli gra albo jakikolwiek element manifestu nie powstały.
    /// </summary>
    public async Task<ModPackInstallResult> RepairAsync(
        string instanceId,
        ModPack pack,
        string checkToken,
        bool userConsented,
        IProgress<(int percent, string message)>? progress = null,
        ModManagerUserCallbacks? modManagerCallbacks = null,
        CancellationToken ct = default,
        Action<string>? seedIsolatedConfig = null)
    {
        var result = new ModPackInstallResult { InstanceId = instanceId };

        if (string.IsNullOrWhiteSpace(instanceId))
        {
            result.ErrorMessage = "mod_instance_not_found";
            return result;
        }

        // Nieukończona naprawa to wpis z zablokowanym originem — ponowienie najpierw dokańcza usuwanie starych
        // i częściowych plików, a potem instaluje ponownie ten sam zestaw.
        if (!userConsented)
        {
            result.ErrorMessage = "mod_pack_repair_consent_required";
            return result;
        }

        if (string.IsNullOrWhiteSpace(checkToken))
        {
            result.ErrorMessage = "mod_pack_repair_check_required";
            return result;
        }

        if (_instanceInstaller == null || _instanceRepository == null)
        {
            result.ErrorMessage = "mod_instance_installer_unavailable";
            return result;
        }

        if (!ActiveRepairs.TryAdd(instanceId, 0))
        {
            result.ErrorMessage = "mod_pack_repair_in_progress";
            return result;
        }

        try
        {
            ct.ThrowIfCancellationRequested();
            var preparation = await BuildRepairPreparationAsync(instanceId, pack, ct);
            var check = preparation.Check;
            var plan = preparation.Plan;
            if (plan == null || !check.NeedsRepair || !check.CanRepair)
            {
                result.ErrorMessage = check.ErrorCode ?? "mod_pack_repair_unavailable";
                return result;
            }

            if (!string.Equals(check.CheckToken, checkToken, StringComparison.Ordinal))
            {
                result.ErrorMessage = "mod_pack_repair_target_changed";
                return result;
            }

            // Naprawa nie dotyka globalnego pliku ToU gry: snapshot configu zestawu zapisuje wyłącznie w bazie.
            return await ExecuteRepairAsync(plan, progress, modManagerCallbacks, ct, seedIsolatedConfig);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            result.ErrorMessage = "mod_pack_repair_cancelled";
            return result;
        }
        catch (Exception ex)
        {
            _log.Write($"[ModPackInstaller] Naprawa nie powiodła się: {ex.Message}");
            result.ErrorMessage = "mod_pack_repair_failed";
            return result;
        }
        finally
        {
            ActiveRepairs.TryRemove(instanceId, out _);
        }
    }

    private async Task<ModPackRepairCheckResult> CreateRepairPreparationAsync(
        string instanceId,
        ModPack? pack,
        CancellationToken ct)
        => (await BuildRepairPreparationAsync(instanceId, pack, ct)).Check;

    private async Task<RepairPreparation> BuildRepairPreparationAsync(
        string instanceId,
        ModPack? pack,
        CancellationToken ct)
    {
        var installedAmong = string.Empty;
        var requiredAmong = string.Empty;
        var fullVersion = string.Empty;
        var needsRepair = false;

        ModPackRepairCheckResult Fail(string code) => new()
        {
            InstanceId = instanceId,
            NeedsRepair = needsRepair,
            CanRepair = false,
            ErrorCode = code,
            FullModVersion = fullVersion,
            InstalledAmongVersion = installedAmong,
            RequiredAmongVersion = requiredAmong
        };

        RepairPreparation FailAsPreparation(string code) => new() { Check = Fail(code) };

        if (pack == null)
            return FailAsPreparation("mod_pack_repair_pack_required");

        var instance = _instanceRepository!.GetInstance(instanceId);
        if (instance == null)
            return FailAsPreparation("mod_instance_not_found");

        fullVersion = instance.FullModVersion ?? string.Empty;
        installedAmong = AmongUsVersionHelper.NormalizeAmongVersion(instance.AmongVersion);

        // Wpis wstrzymany naprawą: stara instalacja jest usunięta albo częściowo wyczyszczona, więc wersja Among
        // w DB nie dowodzi niczego o plikach na dysku. Ponowienie buduje zestaw z zawartości paczki.
        var isRepairInProgress = ModInstanceOrigins.IsRepairInProgress(instance.Origin);
        needsRepair = isRepairInProgress;

        // Źródło: wstrzymany wpis ma już origin stanu naprawy, więc wystarczy zgodność kodu paczki; zwykły wpis
        // dodatkowo musi być zestawem użytkownika.
        if ((!isRepairInProgress && !ModInstanceOrigins.IsUserPack(instance.Origin)) ||
            string.IsNullOrWhiteSpace(instance.SourcePackCode) ||
            string.IsNullOrWhiteSpace(pack.PackCode) ||
            !string.Equals(instance.SourcePackCode, pack.PackCode, StringComparison.OrdinalIgnoreCase))
        {
            return FailAsPreparation("mod_pack_repair_pack_mismatch");
        }

        // Zapisany origin nie mówi, czy to zestaw z własnym modem głównym: rozstrzyga shape paczki użytkownika.
        // Wpis sprzed rozróżnienia (brak zapisanego origin) przechodzi — brak informacji to nie zmiana paczki.
        if (isRepairInProgress &&
            instance.RepairPausedOrigin != null &&
            !string.Equals(
                instance.RepairPausedOrigin,
                pack.HasCustomFullMod ? ModInstanceOrigins.SharedPackCustomFull : ModInstanceOrigins.SharedPack,
                StringComparison.OrdinalIgnoreCase))
        {
            return FailAsPreparation("mod_pack_repair_pack_mismatch");
        }

        // Full mod nowej instalacji musi być tym, co jest zainstalowane: ta sama wersja i ten sam wariant
        // (katalogowy albo custom), inaczej "naprawa" po cichu podmieniłaby mod.
        ModConfiguration fullConfig;
        if (pack.HasCustomFullMod)
        {
            var customFull = pack.CustomFullMod!;
            if (instance.BaseModId != 0)
                return FailAsPreparation("mod_pack_repair_pack_mismatch");
            if (IsLatestVersion(customFull.Version))
                return FailAsPreparation("mod_pack_repair_full_version_unknown");
            if (!string.Equals(customFull.Version?.Trim(), instance.FullModVersion?.Trim(), StringComparison.OrdinalIgnoreCase))
                return FailAsPreparation("mod_pack_repair_full_version_changed");
            // Naprawa bierze SUROWĄ wersję gry (artefakt, potem metadata — bez Trim/normalizacji); odczyt przycinający
            // spacje metadata nie może ukryć odstającej wartości, bo installer Epic wpisze ją do nazwy manifestu.
            if (!TryBuildCustomFullModConfigStrictRaw(pack, customFull, out var customConfig, out var customError))
                return FailAsPreparation(customError ?? "custom_full_among_version_missing");
            fullConfig = customConfig!;
        }
        else
        {
            if (pack.FullMod == null)
                return FailAsPreparation("mod_pack_missing_full_mod");
            if (pack.FullMod.Id != instance.BaseModId)
                return FailAsPreparation("mod_pack_repair_pack_mismatch");
            if (IsLatestVersion(pack.FullMod.Version))
                return FailAsPreparation("mod_pack_repair_full_version_unknown");
            if (!string.Equals(pack.FullMod.Version?.Trim(), instance.FullModVersion?.Trim(), StringComparison.OrdinalIgnoreCase))
                return FailAsPreparation("mod_pack_repair_full_version_changed");

            var resolved = await TryResolveFullModConfigAsync(pack, ct, ModVersionPinResolver.AmongVersionSourceMode.StrictRawForRepair);
            if (resolved.Config == null)
                return FailAsPreparation(resolved.Error ?? "mod_pack_full_mod_among_version_unresolved");
            fullConfig = resolved.Config;
        }

        var catalog = _configService.LoadConfig();
        // Normalizacja zwraca dowolny string bez zmian, a scalanie `20260818` / `2026--8--18` / `2026-8-18..` w datę
        // zgadywałoby wersję gry. Instalator Epic wpisuje ją do nazwy manifestu (ścieżki, separatory, nierealna
        // data), więc surowe dane są sprawdzane przy granicy naprawy, zanim cokolwiek zostanie zapisane.
        if (IsExactGameVersion(fullConfig.AmongVersion))
            requiredAmong = AmongUsVersionHelper.NormalizeAmongVersion(fullConfig.AmongVersion);
        if (string.IsNullOrWhiteSpace(requiredAmong))
            return FailAsPreparation("mod_pack_full_mod_among_version_unresolved");

        // Plan instalacji bierze dokładnie to, co sprawdzenie uznało za wymagane — zapis, mapa i weryfikacja po
        // instalacji nie mogą mierzyć innej wartości niż ta, którą token unieważnił.
        fullConfig.AmongVersion = requiredAmong;

        // Wersje już zgodne — nic do zrobienia (także po zakończonej naprawie). Wstrzymany wpis nie ma żadnej
        // instalacji na dysku, więc jego wersja z DB niczego tu nie dowodzi.
        if (!isRepairInProgress &&
            !string.IsNullOrWhiteSpace(installedAmong) &&
            string.Equals(installedAmong, requiredAmong, StringComparison.OrdinalIgnoreCase))
        {
            return new RepairPreparation
            {
                Check = new ModPackRepairCheckResult
                {
                    InstanceId = instanceId,
                    FullModVersion = fullVersion,
                    InstalledAmongVersion = installedAmong,
                    RequiredAmongVersion = requiredAmong
                }
            };
        }

        needsRepair = true;

        // Instalacja po usunięciu idzie zwykłą ścieżką produkcji, więc blokujemy tylko to, co ona. Epic dostaje
        // wariant FULL przez instalator instancji i przypiętą grę osobną ścieżką — fail-closed, gdy jej brak.
        if (!string.Equals(instance.Platform, "steam", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(instance.Platform, "epic", StringComparison.OrdinalIgnoreCase))
            return FailAsPreparation("mod_pack_repair_platform_unsupported");
        if (pack.IsBlockedOrNonCleanPack)
            return FailAsPreparation("mod_pack_repair_pack_blocked");
        if (!IsHttpDownloadUrl(ModDownloadUrlBuilder.Build(fullConfig, instance.Platform)))
            return FailAsPreparation("mod_pack_repair_full_download_missing");
        if (string.Equals(instance.Platform, "epic", StringComparison.OrdinalIgnoreCase) && !EpicRepairVanillaPossible())
            return FailAsPreparation("mod_pack_repair_epic_vanilla_unavailable");

        var target = await ValidateRepairTargetAsync(instance, ct: ct);
        if (target.ErrorCode != null)
            return FailAsPreparation(target.ErrorCode);

        var dllError = ValidateRepairDlls(instance, pack, catalog);
        if (dllError != null)
            return FailAsPreparation(dllError);

        // Wersja Among wpisu wstrzymanego niczego nie dowodzi (folder jest częściowo zbudowany), więc do tokenu
        // wchodzi stały znacznik: kolejne ponowienie ma dokładnie ten sam cel i nie gubi zgody użytkownika.
        if (isRepairInProgress)
        {
            installedAmong = "repair_in_progress";
            // Sprawdzenie nie może odzwierciedlać niepełnego folderu; ponowienie ma mieć zawsze ten sam cel.
            instance.AmongVersion = requiredAmong;
            _instanceRepository!.UpdateInstance(instance);
        }

        // Jeden komplet danych: manifest zwalidowany tutaj jest tym, który wykona naprawa (nawet po odświeżeniu).
        return new RepairPreparation
        {
            Check = new ModPackRepairCheckResult
            {
                InstanceId = instanceId,
                NeedsRepair = true,
                CanRepair = true,
                FullModVersion = fullVersion,
                InstalledAmongVersion = installedAmong,
                RequiredAmongVersion = requiredAmong,
                CheckToken = ComputeCheckToken(
                    instanceId,
                    target.InstallPath!,
                    pack.PackCode,
                    fullVersion,
                    installedAmong,
                    requiredAmong,
                    ComputeFingerprint(pack))
            },
            Plan = new RepairPlan
            {
                InstanceId = instanceId,
                DisplayName = instance.DisplayName,
                PackCode = pack.PackCode,
                // Origin wstrzymanego wpisu to stan naprawy, nie źródło zestawu — odbudowany zestaw wraca do zapisanego źródła.
                Origin = isRepairInProgress
                    ? (instance.RepairPausedOrigin ?? ModInstanceOrigins.SharedPack)
                    : instance.Origin,
                Platform = instance.Platform,
                InstallPath = target.InstallPath!,
                FullMod = fullConfig,
                Pack = pack,
                Catalog = catalog,
                ResumeFromInProgress = isRepairInProgress
            }
        };
    }

    /// <summary>
    /// Ziel naprawy = katalog instancji, który wolno usunąć istniejącym mechanizmem odinstalowania:
    /// ściśle pod biblioteką modów, bez reparse pointów i z mapą należącą do tej instancji.
    /// </summary>
    private async Task<RepairTarget> ValidateRepairTargetAsync(
        ModInstance instance,
        Action<string>? mapError = null,
        CancellationToken ct = default)
    {
        RepairTarget Fail(string code)
        {
            mapError?.Invoke(code);
            return new RepairTarget { ErrorCode = code };
        }

        var rootValidation = ModsInstallPathGuard.Validate(PathSettings.ModsInstallPath, probeWriteAccess: false);
        if (!rootValidation.IsValid)
            return Fail("mod_pack_repair_unsafe_path");

        string root;
        string installPath;
        try
        {
            if (!Path.IsPathRooted(instance.InstallPath))
                return Fail("mod_pack_repair_unsafe_path");
            root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootValidation.Message));
            installPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(instance.InstallPath));
        }
        catch
        {
            return Fail("mod_pack_repair_unsafe_path");
        }

        if (string.Equals(root, installPath, StringComparison.OrdinalIgnoreCase) ||
            !IsSameOrChildPath(installPath, root) ||
            StorageLinkBoundary.IsLinkPath(root, root, out _) ||
            StorageLinkBoundary.IsLinkPath(installPath, root, out _))
        {
            return Fail("mod_pack_repair_unsafe_path");
        }

        if (File.Exists(installPath) && !Directory.Exists(installPath))
            return Fail("mod_pack_repair_unsafe_path");

        if (!Directory.Exists(installPath))
            return new RepairTarget { InstallPath = installPath };

        // Istniejący folder musi mieć czytelną mapę z InstanceId tego wpisu. Brak mapy, puste InstanceId albo plik
        // nieczytelny = nie wiemy, czyj to folder, więc go nie usuwamy (kod mówi o tym wprost).
        var mapPath = Path.Combine(installPath, ".susmodder-install.json");
        if (StorageLinkBoundary.IsLinkPath(mapPath, root, out _))
            return Fail("mod_pack_repair_path_is_link");

        if (CheckRepairTreeHasNoLinks(installPath) != null)
            return Fail("mod_pack_repair_path_is_link");

        InstallationMap? map;
        try
        {
            map = await InstallationMapManager.LoadInstallationMapAsync(installPath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Write($"[ModPackInstaller] Nieczytelna mapa instalacji naprawy: {ex.Message}");
            return Fail("mod_pack_repair_map_unreadable");
        }

        // LoadInstallationMapAsync zwraca null również dla uszkodzonego pliku — brak lub pusty InstanceId = nie nasz folder.
        if (map == null)
            return Fail(File.Exists(mapPath) ? "mod_pack_repair_map_unreadable" : "mod_pack_repair_map_missing");
        if (!MapOwnedBy(map, instance.InstanceId))
            return Fail(string.IsNullOrWhiteSpace(map.InstanceId)
                ? "mod_pack_repair_map_missing"
                : "mod_pack_repair_map_mismatch");

        ct.ThrowIfCancellationRequested();
        return new RepairTarget { InstallPath = installPath };
    }

    /// <summary>
    /// Wersja gry wymagana przez zestaw — z paczki, nie z tego, co zapisał mod główny. Inaczej porównanie
    /// „po instalacji" mierzyłoby zapis zamiast manifestu i po poprawnym ponowieniu gasiło fałszywym błędem.
    /// Zestaw z własnym modem głównym: surowa wartość artefaktu, potem metadata paczki — bez normalizacji.
    /// </summary>
    private static ModConfiguration? WithExactGameVersion(
        ModConfiguration fullConfig,
        ModPack pack,
        bool bypassTrimmedMetadata)
    {
        if (!pack.HasCustomFullMod)
            return fullConfig;

        // Naprawa nie ufa kopii z metadata: parse wypełnia nią artefakt przyciętą wartością, co ukryłoby odstającą
        // spację. Surową wartość bierzemy z artefaktu tylko, gdy przysłał ją sam API; w przeciwnym razie z Metadata.
        string? raw;
        if (pack.CustomFullMod!.AmongVersionFromMetadata || string.IsNullOrWhiteSpace(pack.CustomFullMod.AmongVersion))
            raw = TryReadRawAmongVersionFromMetadata(pack.Metadata, bypassTrimmedMetadata, out var fromMeta) ? fromMeta : null;
        else
            raw = pack.CustomFullMod.AmongVersion;
        // Naprawa: wybrane SUROWE źródło (artefakt albo metadata bez Trim) musi być dokładną datą. Przycięty odczyt
        // metadata nie może ukryć odstającej spacji, a artefakt z wadliwą wartością nie może ustąpić poprawnej metadata.
        if (bypassTrimmedMetadata && !string.IsNullOrWhiteSpace(raw) && !IsExactGameVersion(raw))
            return null;
        fullConfig.AmongVersion = raw ?? string.Empty;
        return fullConfig;
    }

    /// <summary>
    /// Naprawa zestawu z własnym modem głównym: buduje config z SUROWĄ wersją gry (artefakt, potem metadata bez Trim).
    /// Odczyt metadata przycinający spacje (<see cref="ModPackService.TryReadAmongVersionFromMetadata"/>) nie może
    /// ukryć odstającej wartości, bo nazwa manifestu Epic pochodzi właśnie stąd. Wartość jest potem walidowana surowo.
    /// </summary>
    internal static bool TryBuildCustomFullModConfigStrictRaw(
        ModPack pack,
        ModPackCustomArtifact customFull,
        out ModConfiguration? config,
        out string? errorMessage)
    {
        if (!TryBuildCustomFullModConfig(pack, customFull, out config, out errorMessage))
            return false;

        var strict = WithExactGameVersion(config, pack, bypassTrimmedMetadata: true);
        if (strict == null)
        {
            // Fail-closed: nie zostawiajmy przyciętego configu z pierwszego kroku, bo wywołujący mógłby go użyć.
            config = null;
            return false;
        }

        config!.AmongVersion = strict.AmongVersion;
        return true;
    }

    /// <summary>
    /// Surowa AmongVersion z metadata paczki (<c>amongVersion</c> / <c>among_version</c>). Domyślnie tak jak odczyt
    /// produkcyjny (po Trim); <paramref name="raw"/> zwraca wartość bez przycinania, żeby naprawa mogła odrzucić
    /// odstające spacje zamiast je ukryć.
    /// </summary>
    private static bool TryReadRawAmongVersionFromMetadata(JsonElement? metadata, bool raw, out string amongVersion)
    {
        if (!raw)
            return ModPackService.TryReadAmongVersionFromMetadata(metadata, out amongVersion);

        amongVersion = string.Empty;
        if (metadata is not { ValueKind: JsonValueKind.Object } meta)
            return false;

        foreach (var name in new[] { "amongVersion", "among_version" })
        {
            if (!meta.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String)
                continue;
            var value = prop.GetString();
            if (string.IsNullOrWhiteSpace(value))
                return false;
            amongVersion = value!;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Wszystkie DLL manifestu muszą dać się zainstalować do nowej instancji: katalogowe istnieją w katalogu
    /// z dokładną wersją, external są czyste, mają hash i bezpieczną ścieżkę. Nic tu nie instalujemy.
    /// </summary>
    private string? ValidateRepairDlls(
        ModInstance instance,
        ModPack pack,
        IReadOnlyList<ModConfiguration> catalog)
    {
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var catalogIds = new HashSet<int>();
        var installPath = Path.GetFullPath(instance.InstallPath);
        var gamePath = ResolveRepairGamePath(installPath, instance.Platform);
        foreach (var entry in pack.DllMods)
        {
            if (!catalogIds.Add(entry.DllModId))
                return "mod_pack_repair_duplicate_dll";
            if (IsLatestVersion(entry.DllModVersion))
                return "mod_pack_repair_dll_version_unknown";

            var match = catalog.FirstOrDefault(c => c.Id == entry.DllModId);
            if (match == null || !string.Equals(match.ModType, "dll", StringComparison.OrdinalIgnoreCase))
                return "mod_pack_repair_dll_not_in_catalog";
            var fileName = ModDownloadUrlBuilder.GetDllFileName(CloneForInstall(match, entry.DllModVersion), instance.Platform);
            if (!TryResolveSafeDllDirectory(gamePath, match.DllInstallPath, out var directory) ||
                !TryResolveSafeDllPath(directory, fileName, out var path) ||
                !destinations.Add(path))
            {
                return "mod_pack_repair_unsafe_dll_path";
            }
        }

        foreach (var external in EnumerateExternalDlls(pack))
        {
            if (!string.Equals(external.VtStatus, "clean", StringComparison.OrdinalIgnoreCase))
                return "mod_pack_repair_external_dll_not_clean";
            if (!Sha256Verifier.IsWellFormedHash(external.Sha256))
                return "mod_pack_repair_external_dll_hash_missing";
            if (!IsHttpDownloadUrl(GetExternalDllDownloadUrl(pack.PackCode, external)))
                return "mod_pack_repair_external_dll_download_missing";
            if (!TryResolveSafeDllDirectory(gamePath, external.DllInstallPath, out var directory) ||
                !TryResolveSafeDllPath(directory, external.FileName, out var path) ||
                !destinations.Add(path))
            {
                return "mod_pack_repair_unsafe_dll_path";
            }
        }

        return null;
    }

    private async Task<ModPackInstallResult> ExecuteRepairAsync(
        RepairPlan plan,
        IProgress<(int percent, string message)>? progress,
        ModManagerUserCallbacks? modManagerCallbacks,
        CancellationToken ct,
        Action<string>? seedIsolatedConfig)
    {
        var result = new ModPackInstallResult { InstanceId = plan.InstanceId };
        var diag = new SimpleDiagnostics(_log);
        var callbacks = modManagerCallbacks ?? new ModManagerUserCallbacks();
        var previous = _instanceRepository!.GetInstance(plan.InstanceId);
        ModInstance? installed = null;
        // Wpis nowej instalacji: zablokowany (origin naprawy) do pełnego sukcesu albo do bezpiecznego usunięcia.
        ModInstance? blocked = null;
        bool installStartedWithoutMap = false;
        bool cleanupPartialMap = false;
        bool keepPausedInstallation = false;
        string? vanillaPath = null;
        string repairRoot = string.Empty;

        try
        {
            if (previous == null)
            {
                result.ErrorMessage = "mod_instance_not_found";
                return result;
            }

            var rootValidation = ModsInstallPathGuard.Validate(PathSettings.ModsInstallPath, probeWriteAccess: false);
            if (!rootValidation.IsValid)
            {
                result.ErrorMessage = "mod_pack_repair_unsafe_path";
                return result;
            }
            repairRoot = rootValidation.Message;

            // Ponowne sprawdzenie tuż przed jakąkolwiek zmianą: między zgodą a teraz celem mógł stać się link lub obcy folder.
            // Przy ponowieniu istniejący folder częściowy też musi mieć mapę tego samego wpisu.
            var mapError = string.Empty;
            if (!plan.ResumeFromInProgress && Directory.Exists(previous.InstallPath))
            {
                // LoadInstallationMapAsync składa brak i uszkodzenie w null — komunikat rozstrzyga sama obecność pliku.
                var target = await ValidateRepairTargetAsync(previous, mapError: code => mapError = code, ct);
                if (target.ErrorCode != null)
                {
                    result.ErrorMessage = target.ErrorCode;
                    return result;
                }
            }

            // Epic: overlay zestawu (doorstop/winhttp) instaluje zwykły instalator instancji, a przypiętą grę dokładamy
            // osobną ścieżką produkcyjną. Brak zdolnej instalacji gry = stop przed usunięciem czegokolwiek.
            if (string.Equals(plan.Platform, "epic", StringComparison.OrdinalIgnoreCase) && !EpicRepairVanillaPossible())
            {
                result.ErrorMessage = "mod_pack_repair_epic_vanilla_unavailable";
                return result;
            }

            // Epic: overlay zestawu (doorstop/winhttp) instaluje zwykły instalator instancji, a przypiętą grę dokładamy
            // osobną ścieżką produkcyjną. Brak zdolnej instalacji gry = stop przed usunięciem czegokolwiek.
            if (string.Equals(plan.Platform, "epic", StringComparison.OrdinalIgnoreCase))
            {
                vanillaPath = Path.Combine(
                    _repairTempDirectory ?? Path.GetTempPath(), "susmodder-repair-vanilla-" + Guid.NewGuid().ToString("N"));
                ReportRepairProgress(progress, 2, "vanilla");
                if (!await InstallRepairVanillaAsync(plan, vanillaPath, seedIsolatedConfig, ct))
                {
                    result.ErrorMessage = LastEpicFailureCode ?? "mod_pack_repair_vanilla_missing";
                    result.FailedMods.Add("vanilla");
                    return result;
                }
            }

            ReportRepairProgress(progress, 25, "removing");
            if (!plan.ResumeFromInProgress)
            {
                // Wpis przechodzi w stan „wstrzymany naprawą" ZANIM cokolwiek zniknie: po każdej awarii (także po
                // restarcie aplikacji) ten sam przycisk ma co ponowić, a wpis nie udaje gotowego zestawu.
                previous.RepairPausedOrigin = previous.Origin;
                previous.Origin = ModInstanceOrigins.RepairInProgress;
                _instanceRepository.UpdateInstance(previous);
            }

            // Ponowienie też zaczyna od czystego folderu: poprzednia próba mogła zatrzymać się w połowie usuwania.
            // Wpis i configy zostają, a mapa nadal musi potwierdzać, że katalog należy do tego samego zestawu.
            if (!await TryDeleteRepairFilesAsync(previous, repairRoot))
            {
                result.ErrorMessage = string.IsNullOrWhiteSpace(mapError)
                    ? "mod_pack_repair_map_mismatch"
                    : mapError;
                return result;
            }

            ReportRepairProgress(progress, 30, plan.FullMod.ModName ?? "full mod");
            ct.ThrowIfCancellationRequested();
            // Folder był właśnie wyczyszczony jako cel planu. Jeśli instalator rzuci przed zwrotem wpisu,
            // ta sama ścieżka musi wrócić do stanu pustego, inaczej ponowienie zablokuje się na braku mapy.
            blocked = previous;
            installStartedWithoutMap = true;
            string targetPath;
            if (plan.ResumeFromInProgress)
            {
                // Ponowienie dokańcza zablokowany wpis w JEGO folderze (z tym, co już się udało), zamiast tworzyć drugi zestaw.
                targetPath = previous.InstallPath;
                Directory.CreateDirectory(targetPath);
                installed = await _instanceInstaller!.InstallFullModIntoExistingAsync(
                    plan.FullMod, previous, targetPath, new TupleProgressReporter(progress, 30, 55), diag, callbacks);
            }
            else
            {
                installed = await _instanceInstaller!.InstallFullModInstanceAsync(
                    plan.FullMod,
                    plan.DisplayName,
                    plan.Platform,
                    new TupleProgressReporter(progress, 30, 55),
                    diag,
                    callbacks,
                    origin: ModInstanceOrigins.RepairInProgress,
                    sourcePackCode: plan.PackCode,
                    requestedInstallPath: plan.InstallPath);
                blocked = installed;
                installStartedWithoutMap = false;
                installed.RepairPausedOrigin = plan.Origin;
                _instanceRepository.UpdateInstance(installed);
                targetPath = installed.InstallPath;
            }

            installStartedWithoutMap = false;
            result.InstanceId = installed.InstanceId;
            result.InstalledMods.Add(plan.FullMod.ModName ?? "full mod");
            if (vanillaPath != null)
            {
                var copyError = CopyRepairVanillaIntoInstance(targetPath, vanillaPath);
                if (copyError != null)
                {
                    result.ErrorMessage = copyError;
                    result.FailedMods.Add("vanilla");
                    return result;
                }
            }

            // Wersję gry potwierdza sprawdzenie po naprawie — porównanie tutaj zawiodłoby dla pełnego moda katalogowego.
            var id = installed.InstanceId;

            // Notatki i snapshoty configu (ToU) przechodzą na nowe InstanceId, zanim cokolwiek może się nie udać.
            // Ponowienie dokańcza ten sam wpis — ma je już u siebie, więc nic nie kopiujemy.
            if (!string.Equals(previous.Notes, installed.Notes, StringComparison.Ordinal))
                installed.Notes = previous.Notes;

            // Decyzje o wersji (przypięcie, auto-aktualizacja) zostają przy zestawie także wtedy, gdy coś przerwało
            // naprawę po powstaniu nowego wpisu. Zapis musi zachować origin naprawy — wpis jest jeszcze zablokowany.
            var pausedOrigin = installed.Origin;
            var pausedOriginBefore = installed.RepairPausedOrigin;
            if (!string.Equals(previous.PinnedVersion, installed.PinnedVersion, StringComparison.Ordinal) ||
                previous.AutoUpdateEnabled != installed.AutoUpdateEnabled)
            {
                installed.PinnedVersion = previous.PinnedVersion;
                installed.AutoUpdateEnabled = previous.AutoUpdateEnabled;
                installed.Origin = pausedOrigin;
                installed.RepairPausedOrigin = pausedOriginBefore;
                _instanceRepository.UpdateInstance(installed);
            }

            // Configi (snapshoty ToU) przechodzą na nowy wpis dopiero przy finalizacji — jedną transakcją z origin,
            // żeby udana instalacja nie zostawiła dwóch kopii, a nieudana żadnej.
            // DLL manifestu (katalogowe i external) — ten sam pełny manifest co zwykła instalacja paczki.
            foreach (var dllEntry in plan.Pack.DllMods)
            {
                var dllMod = plan.Catalog.FirstOrDefault(c => c.Id == dllEntry.DllModId)
                    ?? _configService.LoadConfig().FirstOrDefault(c => c.Id == dllEntry.DllModId);
                if (dllMod == null)
                {
                    result.FailedMods.Add($"DLL#{dllEntry.DllModId}");
                    continue;
                }

                var pinned = CloneForInstall(dllMod, dllEntry.DllModVersion);
                var name = pinned.ModName ?? $"DLL#{dllEntry.DllModId}";
                ReportRepairProgress(progress, 55, name);
                // Wiersz w bazie nie dowodzi pliku: naprawa czyściła folder zestawu, więc DLL instalujemy, gdy wiersza albo
                // pliku nie ma na dysku (ponowienie po usunięciu folderu odtwarza DLL).
                var isInstalledAtVersion = _instanceRepository!.GetDlls(id).Any(d =>
                    d.DllModId == dllEntry.DllModId &&
                    string.Equals(d.DllVersion, pinned.ModVersion, StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(d.InstalledPath) &&
                    File.Exists(Path.Combine(installed.InstallPath, d.InstalledPath)));
                if (!isInstalledAtVersion)
                    await _instanceInstaller!.InstallDllToInstanceAsync(pinned, id, plan.Platform, diag);
                result.InstalledMods.Add(name);
            }

            foreach (var ext in EnumerateExternalDlls(plan.Pack))
            {
                ct.ThrowIfCancellationRequested();
                if (!string.Equals(ext.VtStatus, "clean", StringComparison.OrdinalIgnoreCase))
                {
                    result.FailedMods.Add(ext.FileName);
                    continue;
                }

                ReportRepairProgress(progress, 78, ext.FileName);
                var targetMod = TargetModFromInstance(installed, plan.FullMod);
                if (await InstallExternalDllAsync(plan.PackCode, ext, targetMod, ct))
                    result.InstalledMods.Add(ext.FileName);
                else
                    result.FailedMods.Add(ext.FileName);
            }

            // Sukces tylko przy komplecie: brak któregokolwiek DLL/manifestu nie może wyglądać jak naprawa.
            if (result.FailedMods.Count > 0)
            {
                result.ErrorMessage = "mod_pack_repair_incomplete";
                return result;
            }

            // Config ToU zestawu zapisujemy WYŁĄCZNIE jako snapshot w bazie, razem z finalizacją wpisu (jedna
            // transakcja końcowa). Naprawa nie czyta ani nie pisze globalnego pliku gry, więc nie nadpisuje
            // ustawień użytkownika; zwykła instalacja/aktualizacja stosuje config do pliku gry jak dotąd.
            var touConfig = plan.Pack.TouConfig is { } packTou && packTou.ValueKind == JsonValueKind.Object
                ? packTou
                : (JsonElement?)null;
            string? touJson = null;
            if (touConfig.HasValue)
            {
                ReportRepairProgress(progress, 90, "tou_config");
                touJson = touConfig.Value.GetRawText();
            }

            var versionError = VerifyRepairGameVersion(plan, installed);
            if (versionError != null)
            {
                result.ErrorMessage = versionError;
                if (versionError == "mod_pack_repair_installed_version_unknown")
                {
                    // Nieznany odczyt nie potwierdza awarii instalacji: pliki i stan przechodzą na jeden wpis wstrzymany.
                    await CommitRepairEntryAsync(plan, previous, installed, id, touJson, _ => { }, keepPaused: true);
                    keepPausedInstallation = true;
                }
                return result;
            }

            await CommitRepairEntryAsync(plan, previous, installed, id, touJson, value => blocked = value);
            if (touJson != null)
                result.InstalledMods.Add("ToU config");

            ReportRepairProgress(progress, 100, "done");
            result.Success = true;
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            result.ErrorMessage = "mod_pack_repair_cancelled";
            return result;
        }
        catch (Exception ex)
        {
            if (ex is ModInstanceInstaller.RepairInstallationMapSaveException mapEx &&
                installStartedWithoutMap && PathsEqual(mapEx.Instance.InstallPath, plan.InstallPath))
            {
                // Ta próba zaczęła w dokładnie pustym katalogu i zapis mapy padł po utworzeniu ID wpisu.
                // Czynność mapy mogła zostawić częściowy plik, ale poprawna mapa innego właściciela nadal blokuje cleanup.
                blocked = mapEx.Instance;
                cleanupPartialMap = true;
            }
            _log.Write($"[ModPackInstaller] Naprawa modpacka nie powiodła się: {ex.Message}");
            result.ErrorMessage = ex.Message;
            return result;
        }
        finally
        {
            // Nieudana naprawa czyści tylko pliki, które stworzyła ta próba. Wpis wstrzymany i jego configy zostają,
            // zwłaszcza przy ponowieniu, gdzie blocked ma ten sam InstanceId co jedyny wpis naprawy.
            if (!result.Success && blocked != null && !keepPausedInstallation)
            {
                var filesRemoved = !string.IsNullOrEmpty(repairRoot) &&
                    await TryDeleteRepairFilesAsync(
                        blocked,
                        repairRoot,
                        allowMissingMap: installStartedWithoutMap,
                        allowPartialMap: cleanupPartialMap);
                var keepPausedEntry = string.Equals(blocked.InstanceId, plan.InstanceId, StringComparison.OrdinalIgnoreCase);
                if (!keepPausedEntry && filesRemoved && _instanceRepository.GetInstance(blocked.InstanceId) != null)
                    _instanceRepository.DeleteInstance(blocked.InstanceId);
                else if (!filesRemoved)
                    _log.Write("[ModPackInstaller] Nie usuwam wpisu nieukończonej naprawy: folder nie jest bezpieczny do wyczyszczenia.");
            }

            // Naprawa nie czyta ani nie pisze globalnego pliku ToU, więc nie ma czego przywracać: ustawienia gry
            // zostają nietknięte. Snapshot bazy jedzie osobno w CommitRepairEntryAsync.
            if (vanillaPath != null)
                TryDeleteRepairPath(vanillaPath);
        }
    }

    /// <summary>
    /// Przenosi stan naprawy na nowy wpis, zapisuje snapshot ToU i po potwierdzonej wersji odblokowuje go.
    /// Stary wpis jest usuwany razem ze swoimi configami dopiero po ich skopiowaniu w jednej transakcji.
    /// </summary>
    private async Task CommitRepairEntryAsync(
        RepairPlan plan,
        ModInstance previous,
        ModInstance installed,
        string installedInstanceId,
        string? touJson,
        Action<ModInstance?> clearBlocked,
        bool keepPaused = false)
    {
        // Origin, RepairPausedOrigin, przypięcie i notatki w jednym zapisie: czytelny ponów zamiast wpisu z origin
        // zablokowania na zawsze, a decyzje użytkownika o wersji zostają przy zestawie.
        installed.Origin = keepPaused ? ModInstanceOrigins.RepairInProgress : plan.Origin;
        installed.RepairPausedOrigin = keepPaused ? plan.Origin : null;
        installed.PinnedVersion = previous.PinnedVersion;
        installed.AutoUpdateEnabled = previous.AutoUpdateEnabled;
        installed.Notes = previous.Notes;
        // Wpis jedzie pod ID utworzonym przez instalację: trzymany obiekt nie dowodzi tożsamości, a snapshot musi
        // trafić w ten sam wpis, który naprawa właśnie potwierdziła.
        installed.InstanceId = installedInstanceId;

        // Origin i przeniesienie configów (snapshoty ToU) jednym zapisem: brak połowy wpisu przy awarii bazy.
        // Ponowienie dokańcza ten sam wpis, więc nic nie przenosimy. Istniejący snapshot zostaje (nie dublujemy go).
        // Odczyt configów dzieje się w TEJ SAMEJ transakcji co zapis: równoległy zapis snapshotu nie wślizguje się
        // między odczyt a przeniesienie.
        _instanceRepository!.RunInTransaction(() =>
        {
            var moving = string.Equals(plan.InstanceId, installed.InstanceId, StringComparison.OrdinalIgnoreCase)
                ? new List<ModInstanceConfig>()
                : _instanceRepository.GetConfigs(plan.InstanceId).ToList();
            _instanceRepository.UpdateInstance(installed);
            var configsToMove = moving
                .Where(c => !_instanceRepository.GetConfigs(installed.InstanceId)
                    .Any(existing => string.Equals(existing.ConfigType, c.ConfigType, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            foreach (var config in configsToMove)
            {
                _instanceRepository.AddConfig(new ModInstanceConfig
                {
                    InstanceId = installed.InstanceId,
                    ConfigType = config.ConfigType,
                    ConfigName = config.ConfigName,
                    ConfigJson = config.ConfigJson,
                    CreatedAt = config.CreatedAt,
                    UpdatedAt = config.UpdatedAt
                });
            }
            // Snapshot ToU w TEJ SAMEJ transakcji co wpis: porażka wycofuje oba, więc snapshot starej wstrzymanej
            // instancji nie zostaje podmieniony, a pliki i stan nie rozjeżdżają się.
            if (touJson != null)
            {
                var now = DateTime.UtcNow.ToString("O");
                foreach (var existing in _instanceRepository.GetConfigs(installed.InstanceId)
                             .Where(c => string.Equals(c.ConfigType, ModInstanceTouConfigService.ConfigType, StringComparison.OrdinalIgnoreCase))
                             .ToList())
                {
                    _instanceRepository.DeleteConfig(existing.Id);
                }

                _instanceRepository.AddConfig(new ModInstanceConfig
                {
                    InstanceId = installed.InstanceId,
                    ConfigType = ModInstanceTouConfigService.ConfigType,
                    ConfigName = ModInstanceTouConfigService.DefaultConfigName,
                    ConfigJson = touJson,
                    CreatedAt = now,
                    UpdatedAt = now
                });
            }
            return true;
        });
        // Blokada zdejmowana jest dopiero po pełnej weryfikacji; nieznana wersja pozostaje do ponowienia.
        if (!keepPaused)
            clearBlocked(null);

        // Zwykłe ponowienie (ten sam wpis) ma już wszystko w jednym zapisie — nic więcej nie trzeba.
        if (string.Equals(plan.InstanceId, installed.InstanceId, StringComparison.OrdinalIgnoreCase))
            return;

        try
        {
            // Ponowienie zablokowanego wpisu odbudowuje zestaw pod tym samym folderem: nowa mapa jest właścicielem,
            // a stary wpis jest już bez plików.
            if (Directory.Exists(previous.InstallPath) &&
                !MapOwnedBy(await InstallationMapManager.LoadInstallationMapAsync(previous.InstallPath), installed.InstanceId))
            {
                // Pliki starego zestawu nie zniknęły: stary wpis zostaje razem z nimi, żeby nikt ich nie zgubił.
                _log.Write("[ModPackInstaller] Stary folder zestawu nadal istnieje — zostawiam jego wpis.");
                return;
            }

            foreach (var moved in _instanceRepository.GetConfigs(plan.InstanceId).ToList())
                _instanceRepository.DeleteConfig(moved.Id);
            _instanceRepository.DeleteInstance(plan.InstanceId);
        }
        catch (Exception ex)
        {
            _log.Write($"[ModPackInstaller] Nie udało się usunąć wstrzymanego wpisu po naprawie: {ex.Message}");
        }
    }

    private static bool MapOwnedBy(InstallationMap? map, string instanceId)
        => map != null &&
           !string.IsNullOrWhiteSpace(map.InstanceId) &&
           string.Equals(map.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Pliki uszkodzonego zestawu: tylko gdy mapa instalacji potwierdza, że folder należy do tego wpisu.
    /// Brak mapy, inny właściciel, link albo nieczytelna mapa = plików nie ruszamy. Wyjątek dotyczy folderu
    /// wyczyszczonego przez ten plan tuż przed instalacją: brak mapy po awarii instalatora albo częściowa mapa
    /// po wyjątku jej zapisu, z ID tej próby nawet gdy częściowy JSON nie zawiera jeszcze właściciela.
    /// Poprawna mapa innego właściciela zawsze blokuje.
    /// </summary>
    private async Task<bool> TryDeleteRepairFilesAsync(
        ModInstance instance,
        string root,
        bool allowMissingMap = false,
        bool allowPartialMap = false)
    {
        if (!Directory.Exists(instance.InstallPath))
            return true;

        try
        {
            if (!Path.IsPathRooted(instance.InstallPath) || File.Exists(instance.InstallPath))
                return false;
            var installPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(instance.InstallPath));
            var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if (string.Equals(installPath, normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
                !IsSameOrChildPath(installPath, normalizedRoot))
                return false;
            if (StorageLinkBoundary.IsLinkPath(installPath, normalizedRoot, out _) ||
                CheckRepairTreeHasNoLinks(installPath) != null)
                return false;

            var mapPath = Path.Combine(installPath, ".susmodder-install.json");
            var mapExists = File.Exists(mapPath);
            var map = await InstallationMapManager.LoadInstallationMapAsync(installPath);
            if (map == null && mapExists && !allowPartialMap)
                return false;
            if (map == null && !mapExists && !allowMissingMap)
                return false;
            if (map != null && !MapOwnedBy(map, instance.InstanceId) &&
                !(allowPartialMap && string.IsNullOrWhiteSpace(map.InstanceId)))
                return false;

            // Mapa instalacji znika OSTATNIA: po częściowym błędzie (np. plik gry zajęty przez uruchomioną grę)
            // folder nadal musi być rozpoznawalny jako ten wpis, inaczej ponowienie blokuje się na braku mapy.
            DeleteRepairTree(installPath, mapPath, normalizedRoot);
            if (File.Exists(mapPath))
                DeleteRepairFile(mapPath, normalizedRoot);
            DeleteRepairDirectory(installPath, normalizedRoot);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Write($"[ModPackInstaller] Nie udało się usunąć plików zestawu do naprawy: {ex.Message}");
            return false;
        }
    }

    private static void DeleteRepairTree(string directory, string? keepFile, string root)
    {
        EnsureRepairEntryIsNotLink(directory, root);
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            if (string.Equals(entry, keepFile, StringComparison.OrdinalIgnoreCase))
                continue;
            if (File.GetAttributes(entry).HasFlag(FileAttributes.Directory))
            {
                DeleteRepairTree(entry, keepFile, root);
                DeleteRepairDirectory(entry, root);
            }
            else
            {
                DeleteRepairFile(entry, root);
            }
        }
    }

    private static void DeleteRepairFile(string path, string root)
    {
        EnsureRepairEntryIsNotLink(path, root);
        File.Delete(path);
    }

    private static void DeleteRepairDirectory(string path, string root)
    {
        EnsureRepairEntryIsNotLink(path, root);
        Directory.Delete(path, recursive: false);
    }

    private static void EnsureRepairEntryIsNotLink(string path, string root)
    {
        if (StorageLinkBoundary.IsLinkPath(path, root, out _))
            throw new IOException("mod_pack_repair_path_is_link");

        // Ostatni odczyt przed kasowaniem: wcześniejszy skan drzewa nie wystarcza przy podmianie junctiona.
        // shortcut: odczyt atrybutów i delete nie są atomowe; pełne zamknięcie TOCTOU wymaga operacji na uchwytach Windows.
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("mod_pack_repair_path_is_link");
    }

    private void ReportRepairProgress(IProgress<(int percent, string message)>? progress, int percent, string message)
    {
        try
        {
            progress?.Report((percent, message));
        }
        catch (Exception ex)
        {
            _log.Write($"[ModPackInstaller] Błąd raportowania postępu naprawy: {ex.Message}");
        }
    }

    private static string ResolveRepairGamePath(string installPath, string platform)
    {
        if (!string.Equals(platform, "epic", StringComparison.OrdinalIgnoreCase))
            return installPath;

        var trimmed = Path.TrimEndingDirectorySeparator(installPath);
        return string.Equals(Path.GetFileName(trimmed), "AmongUs", StringComparison.OrdinalIgnoreCase)
            ? trimmed
            : Path.Combine(trimmed, "AmongUs");
    }

    /// <summary>
    /// Potwierdza rzeczywistą wersję gry tym samym readerem co Vanilla: globalgamemanagers, potem EXE.
    /// Brak czytelnej wersji nie jest sukcesem weryfikacji i blokuje finalizację naprawy.
    /// </summary>
    private string? VerifyRepairGameVersion(RepairPlan plan, ModInstance installed)
    {
        var required = AmongUsVersionHelper.NormalizeAmongVersion(plan.FullMod.AmongVersion);
        var gamePath = ResolveRepairGamePath(installed.InstallPath, installed.Platform);
        var actual = AmongUsVersionHelper.NormalizeAmongVersion(GameLocator.GetGameVersion(gamePath));
        if (string.IsNullOrWhiteSpace(actual) || string.Equals(actual, "Nieznana", StringComparison.OrdinalIgnoreCase))
        {
            _log.Write("[ModPackInstaller] Nie udało się odczytać wersji gry po naprawie — wynik nie jest zweryfikowany.");
            return "mod_pack_repair_installed_version_unknown";
        }

        if (!string.Equals(actual, required, StringComparison.OrdinalIgnoreCase))
        {
            _log.Write($"[ModPackInstaller] Wersja gry po naprawie '{actual}' nie zgadza się z wymaganą '{required}'.");
            return "mod_pack_repair_staged_version_mismatch";
        }

        _log.Write($"[ModPackInstaller] Wersja gry po naprawie potwierdzona: {actual}.");
        return null;
    }

    private static string? CheckRepairTreeHasNoLinks(string path)
    {
        try
        {
            if (!Directory.Exists(path))
                return null;

            var pending = new Stack<string>();
            pending.Push(path);
            while (pending.Count > 0)
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(pending.Pop()))
                {
                    var entryAttributes = File.GetAttributes(entry);
                    if (entryAttributes.HasFlag(FileAttributes.ReparsePoint))
                        return "mod_pack_repair_path_is_link";
                    if (entryAttributes.HasFlag(FileAttributes.Directory))
                        pending.Push(entry);
                }
            }
            return null;
        }
        catch
        {
            return "mod_pack_repair_path_unreadable";
        }
    }

    /// <summary>
    /// Instalacja gry dla naprawy Epic: wariant FULL dla Epic (<see cref="EpicModInstaller"/>) nie odtwarza plików gry,
    /// a gra pochodzi z legendary. Zdolność = wstrzyknięta fabryka managera naprawy; bez niej fail-closed.
    /// </summary>
    private bool EpicRepairVanillaPossible()
        => _repairEpicManagerFactory != null;

    /// <summary>
    /// Instaluje przypiętą grę do <paramref name="vanillaPath"/> na osobnej konfiguracji legendary (poza docelowym
    /// folderem). Sesja Epic użytkownika jest tylko czytana — przygotowanie przy uruchomieniu jej nie zmienia;
    /// prywatną konfigurację operacji (ACL, zero linków) tworzymy tuż przed install i kasujemy po niej. Gdy nie da się
    /// jej bezpiecznie utworzyć albo skasować, naprawa kończy się przed jakimkolwiek kopiowaniem i kasowaniem zestawu.
    /// </summary>
    /// <returns>true tylko przy pełnym sukcesie; LastEpicFailureCode niesie kod błędu.</returns>
    private async Task<bool> InstallRepairVanillaAsync(
        RepairPlan plan,
        string vanillaPath,
        Action<string>? seedIsolatedConfig,
        CancellationToken ct)
    {
        LastEpicFailureCode = null;
        var factory = _repairEpicManagerFactory;
        if (factory == null)
        {
            // Bez managera naprawy nie ma czego uruchamiać — stop przed tworzeniem stanu.
            LastEpicFailureCode = DownloadVerificationCodes.IsolatedSessionMissing;
            return false;
        }

        // Katalog wyjściowy instalacji gry musi być bezpieczny: bez linku w dowolnym poziomie i bez starej
        // instalacji w środku. Nie tworzymy tu żadnej kopii stagingu — to tylko brama przed uruchomieniem legendary.
        string? vanillaTargetError = CheckRepairVanillaTarget(vanillaPath);
        if (vanillaTargetError != null)
        {
            LastEpicFailureCode = vanillaTargetError;
            return false;
        }

        // Sprzątanie pozostałości po wcześniejszym crashu: tylko jednoznacznie własne katalogi, bez podążania za
        // linkami. Katalog z żywą blokadą (inna, równoległa naprawa) zostaje nietknięty, a cudza pozostałość z linkiem
        // jest tylko pomijana — sweeper nigdy nie usuwa obcych danych ani nie blokuje bieżącej naprawy.
        string? sweepError = SweepStaleIsolatedRepairConfigs();
        if (sweepError != null)
        {
            LastEpicFailureCode = sweepError;
            return false;
        }

        // Prywatny katalog operacji (ACL: bieżący użytkownik/SYSTEM/Administratorzy, zero linków) i trzymana blokada:
        // bez nich nie kopiujemy sesji, a równoległa naprawa nie jest kasowana przez sweep.
        var (operationRoot, operationLock) = CreateLockedRepairSessionRoot();
        if (operationRoot == null || operationLock == null)
        {
            // Przypadek częściowy: katalog powstał, ale blokady nie było — nie zostawiamy osieroconego folderu.
            if (operationRoot != null)
                RepairSessionCopyGuard.TryDeleteTree(operationRoot.FullName);
            LastEpicFailureCode = DownloadVerificationCodes.SafeDeleteUnavailable;
            return false;
        }

        // Blokada żyje przez całą pracę; zwalniamy ją tuż przed kasowaniem katalogu (pliku otwartego nie da się usunąć),
        // więc sweep w innym procesie widzi blokadę do samego końca pracy, a katalog znika zaraz po jej zwolnieniu.
        using (operationLock)
        {
            var isolatedConfig = operationRoot.FullName;
            try
            {
                var error = await PrepareIsolatedRepairConfigAsync(operationRoot, seedIsolatedConfig);
                if (error != null)
                {
                    LastEpicFailureCode = error;
                    return false;
                }

                // Manager naprawy odpowiada za katalog, na którym wykonuje operację; fabryka dostaje ten katalog jawnie.
                var manager = factory(_log, isolatedConfig, AppDomain.CurrentDomain.BaseDirectory);
                if (!PathsEqual(manager.LegendaryConfigDirectory, isolatedConfig))
                {
                    // Manager operujący na innej konfiguracji mógłby dotknąć instalacji użytkownika.
                    LastEpicFailureCode = DownloadVerificationCodes.IsolatedConfigMissing;
                    return false;
                }

                var installed = await manager.InstallIsolatedPinnedGameAsync(
                    AmongUsVersionHelper.NormalizeAmongVersion(plan.FullMod.AmongVersion), vanillaPath, isolatedConfig, ct);
                if (installed != true)
                {
                    LastEpicFailureCode = manager.LastFailureCode;
                    return false;
                }

                if (!File.Exists(EpicInstallPathResolver.GetExpectedGameExePath(vanillaPath)))
                {
                    // Poznany powód porażki managera (np. brak sesji) jest bliższy prawdy niż sama weryfikacja pliku.
                    LastEpicFailureCode ??= DownloadVerificationCodes.ManifestMissing;
                    return false;
                }

                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.Write($"[ModPackInstaller] Izolowana instalacja gry Epic nie powiodła się: {ex.GetType().Name} {ex.Message} AT {ex.StackTrace}");
                return false;
            }
            finally
            {
                // Zwalniamy blokadę przed kasowaniem: otwarty plik blokady uniemożliwiłby usunięcie katalogu.
                operationLock.Dispose();
                // Bez pewności co do braku linków katalog zostaje (lepiej pozostawić niż skasować cudze drzewo).
                if (!RepairSessionCopyGuard.TryDeleteNoFollow(isolatedConfig))
                    _log.Write("[ModPackInstaller] Prywatny katalog naprawy pozostał (brak pewności lub plik w użyciu); "
                               + "zostanie posprzątany przy następnej naprawie.");
            }
        }
    }

    /// <summary>
    /// Prywatny katalog operacji naprawy z żywą blokadą. Fail-closed: poza Windows, bez katalogu roboczego albo bez
    /// ACL/blokady zwraca <c>(null, null)</c>, a naprawa nie kopiuje sesji ani nie uruchamia legendary.
    /// </summary>
    private (DirectoryInfo? Root, FileStream? Lock) CreateLockedRepairSessionRoot()
        => RepairSessionCopyGuard.CreateLockedPrivateRoot(_repairTempDirectory ?? Path.GetTempPath());

    /// <summary>
    /// Katalog wyjściowy instalacji gry Epic: żaden poziom ścieżki nie może być linkiem, a istniejący katalog musi być
    /// pusty. Istniejąca zawartość = stara instalacja, której ta ścieżka nie nadpisuje (naprawa nie kopiuje starej gry).
    /// </summary>
    /// <returns>null gdy bezpiecznie, inaczej kod błędu.</returns>
    private static string? CheckRepairVanillaTarget(string vanillaPath)
    {
        // Dwukrotnie: link podsunięty tuż po pierwszej rundzie zostaje zauważony, zanim legendary dostanie ścieżkę.
        // shortcut: pełne zamknięcie wyścigu wymaga operacji na uchwytach (FILE_FLAG_OPEN_REPARSE_POINT).
        for (var pass = 0; pass < 2; pass++)
        {
            var error = CheckRepairVanillaTargetOnce(vanillaPath);
            if (error != null)
                return error;
        }

        return null;
    }

    private static string? CheckRepairVanillaTargetOnce(string vanillaPath)
    {
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(vanillaPath));
            if (RepairSessionCopyGuard.IsReparsePoint(full))
                return DownloadVerificationCodes.SafeDeleteUnavailable;

            if (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any())
                return "mod_pack_repair_vanilla_target_not_empty";

            return null;
        }
        catch (Exception)
        {
            return DownloadVerificationCodes.SafeDeleteUnavailable;
        }
    }

    /// <summary>
    /// Sprząta pozostałości po wcześniejszym crashu: wyłącznie katalogi o naszym prefiksie leżące bezpośrednio
    /// w katalogu roboczym naprawy. Katalog z żywą blokadą (równoległa naprawa) albo zawierający link w dowolnym
    /// poziomie jest POMIJANY (nie ruszamy cudzych danych), a nowa praca startuje obok we własnym katalogu. Sweep
    /// pełni rolę fail-safe: żaden pojedynczy problem nie blokuje bieżącej naprawy.
    /// </summary>
    /// <returns>null gdy możemy bezpiecznie kontynuować, inaczej kod błędu.</returns>
    private string? SweepStaleIsolatedRepairConfigs()
    {
        string workRoot;
        try
        {
            workRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_repairTempDirectory ?? Path.GetTempPath()));
            if (!Directory.Exists(workRoot))
                return null;
        }
        catch (Exception)
        {
            return null;
        }

        // Katalog roboczy jako link (np. przekierowany %TEMP%) nie pozwala jednoznacznie ustalić właściciela.
        if (RepairSessionCopyGuard.IsReparsePoint(workRoot))
            return null;

        try
        {
            foreach (var directory in Directory.EnumerateDirectories(workRoot))
            {
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));
                if (!name.StartsWith(RepairSessionCopyGuard.RootPrefix, StringComparison.Ordinal))
                    continue;

                // Żywa blokada = trwająca naprawa w innym procesie: nie ruszamy jej katalogu.
                if (RepairSessionCopyGuard.IsActiveRepair(directory))
                {
                    _log.Write("[ModPackInstaller] Aktywna naprawa w katalogu tymczasowym — pomijam sprzątanie tej pozostałości.");
                    continue;
                }

                if (RepairSessionCopyGuard.HasAnyReparsePoint(directory))
                {
                    // Niepewne drzewo: zostawiamy (nie kasujemy cudzych danych pod połączoną ścieżką), ale nowa praca
                    // startuje w świeżym katalogu, więc nie blokujemy bieżącej naprawy.
                    _log.Write("[ModPackInstaller] Pozostałość naprawy zawiera link — pomijam ją.");
                    continue;
                }

                if (!RepairSessionCopyGuard.TryDeleteNoFollow(directory))
                {
                    // Zajęty plik/prześciowy cleanup: katalog zostaje do następnej naprawy, nowa praca startuje obok.
                    _log.Write("[ModPackInstaller] Nie udało się usunąć starej pozostałości naprawy — zostawiam ją.");
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Write("[ModPackInstaller] Błąd sprzątania pozostałości naprawy.");
        }

        return null;
    }

    /// <summary>
    /// Przygotowuje prywatną konfigurację operacji naprawy (poza konfiguracją użytkownika, bez korzenia wolumenu).
    /// Katalog ma ACL ustawiony przy utworzeniu; sesję i metadane gry kopiuje do niego manager (tylko odczyt konfiguracji
    /// użytkownika). Katalog bez prywatnego ACL lub kopia, której nie da się zweryfikować (link, błąd), zatrzymuje
    /// naprawę zanim cokolwiek zostanie skasowane.
    /// </summary>
    /// <returns>null gdy przygotowanie się powiodło, inaczej kod błędu.</returns>
    private async Task<string?> PrepareIsolatedRepairConfigAsync(DirectoryInfo operationRoot, Action<string>? seedIsolatedConfig)
    {
        var isolatedConfig = operationRoot.FullName;
        string userConfig;
        try
        {
            userConfig = Path.TrimEndingDirectorySeparator(Path.GetFullPath(LegendaryBaseUrlState.ResolveConfigDirectory()));
        }
        catch (Exception)
        {
            return DownloadVerificationCodes.IsolatedConfigMissing;
        }

        var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(isolatedConfig));
        if (string.Equals(target, userConfig, StringComparison.OrdinalIgnoreCase) ||
            IsSameOrChildPath(target, userConfig))
        {
            // Konfiguracja operacji nie może być ani leżeć wewnątrz konfiguracji użytkownika.
            _log.Write("[ModPackInstaller] Katalog operacji naprawy wskazuje konfigurację legendary użytkownika — przerywam.");
            return DownloadVerificationCodes.IsolatedConfigMissing;
        }

        // Wstrzyknięty katalog też nie może być konfiguracją użytkownika ani korzeniem wolumenu.
        if (_repairTempDirectory != null)
        {
            var temp = Path.TrimEndingDirectorySeparator(Path.GetFullPath(_repairTempDirectory));
            if (PathsEqual(temp, userConfig) || PathsEqual(temp, Path.GetPathRoot(Path.GetFullPath(_repairTempDirectory))))
            {
                _log.Write("[ModPackInstaller] Wstrzyknięty katalog tymczasowy naprawy jest niebezpieczny — przerywam.");
                return DownloadVerificationCodes.IsolatedConfigMissing;
            }
        }

        var boundaryError = ValidateSessionCopyBoundary(userConfig, target);
        if (boundaryError != null)
            return boundaryError;

        // Katalog operacji przygotowuje wołający z prywatnym ACL; bez tego potwierdzenia nie kopiujemy sesji.
        if (!RepairSessionCopyGuard.IsPrivateDirectory(isolatedConfig))
            return DownloadVerificationCodes.SafeDeleteUnavailable;

        seedIsolatedConfig?.Invoke(isolatedConfig);

        // Bez zewnętrznego seeda sesję i metadane kopiuje sam manager (tylko do odczytu) na prywatny katalog;
        // tu pilnujemy tylko, by po seedzie metadane gry były obecne (inaczej legendary nie pobierze buildów).
        if (seedIsolatedConfig != null &&
            !File.Exists(Path.Combine(isolatedConfig, "metadata", "963137e4c29d4c79a81323b8fab03a40.json")))
        {
            _log.Write("[ModPackInstaller] Brak przygotowanego stanu legendary dla naprawy Epic — przerywam.");
            return DownloadVerificationCodes.IsolatedConfigMissing;
        }

        return null;
    }

    /// <summary>
    /// Granica kopiowania: katalog operacji naprawy musi być rozłączny z konfiguracją użytkownika i nigdy nie może
    /// leżeć na jej ścieżce — sesja nigdy nie może trafić do konfiguracji użytkownika, a odczyt tylko stamtąd.
    /// </summary>
    /// <returns>null gdy granica jest zachowana, inaczej kod błędu.</returns>
    private static string? ValidateSessionCopyBoundary(string userConfig, string operationConfig)
    {
        if (string.IsNullOrWhiteSpace(userConfig) || string.IsNullOrWhiteSpace(operationConfig))
            return DownloadVerificationCodes.IsolatedSessionMissing;

        return IsSameOrChildPath(userConfig, operationConfig)
            ? DownloadVerificationCodes.IsolatedSessionMissing
            : null;
    }

    /// <summary>Katalog manifestów przypiętej gry — jeśli aplikacja przekazała własny manager, jego katalog.</summary>
    private string PlanManifestDirectory(RepairPlan plan) => _epicVersionManager?.ManifestDirectory ?? AppDomain.CurrentDomain.BaseDirectory;

    private static bool PathsEqual(string? left, string? right)
    {
        try
        {
            return !string.IsNullOrWhiteSpace(left) && !string.IsNullOrWhiteSpace(right) &&
                   string.Equals(
                       Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
                       Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
                       StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Dokłada przypiętą grę (poza plikami overlay) do katalogu nowej instancji Epic.</summary>
    private static string? CopyRepairVanillaIntoInstance(string installPath, string vanillaPath)
    {
        try
        {
            Directory.CreateDirectory(installPath);
            // Overlay zestawu (doorstop/winhttp/mods) już leży w folderze instancji - vanilla go nie nadpisuje.
            // Overlay to każdy plik gry, który powstał przy instalacji zestawu; plik gry z overlay już istnieje, więc
            // gra dopisuje tylko to, czego brakuje (np. Among Us.exe, Innersloth/*).
            CopyRepairContent(vanillaPath, installPath);
            return File.Exists(EpicInstallPathResolver.GetExpectedGameExePath(installPath))
                ? null
                : "mod_pack_repair_vanilla_missing";
        }
        catch (Exception)
        {
            return "mod_pack_repair_vanilla_missing";
        }
    }

    private static void CopyRepairContent(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.GetFiles(sourceDir))
        {
            var dest = Path.Combine(destDir, Path.GetFileName(file));
            // Plik już utworzony przez overlay (winhttp.dll, doorstop) zostaje - gra go nie zastępuje.
            if (File.Exists(dest))
                continue;
            File.Copy(file, dest, overwrite: false);
        }
        foreach (var dir in Directory.GetDirectories(sourceDir))
            CopyRepairContent(dir, Path.Combine(destDir, Path.GetFileName(dir)));
    }

    private void TryDeleteRepairPath(string path)
    {
        try
        {
            if (!Directory.Exists(path))
                return;

            var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root) || PathsEqual(fullPath, root))
                return;

            // Ręczne kasowanie sprawdza świeże atrybuty każdego wpisu; link albo błąd odczytu zatrzymuje cleanup.
            DeleteRepairTree(fullPath, keepFile: null, root);
            DeleteRepairDirectory(fullPath, root);
        }
        catch (Exception ex)
        {
            _log.Write($"[ModPackInstaller] Nie udało się usunąć katalogu tymczasowego naprawy: {ex.Message}");
        }
    }

    private static bool IsHttpDownloadUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase));

    private static string ComputeCheckToken(
        string instanceId,
        string installPath,
        string packCode,
        string fullVersion,
        string installedAmong,
        string requiredAmong,
        string manifestFingerprint)
    {
        return ComputeFingerprint(new
        {
            instanceId,
            installPath,
            packCode,
            fullVersion,
            installedAmong,
            requiredAmong,
            manifestFingerprint
        });
    }

    private static string ComputeFingerprint(object value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)))).ToLowerInvariant();

    private string GetExternalDllDownloadUrl(string packCode, ModPackExternalDll external)
    {
        if (!string.IsNullOrWhiteSpace(external.DownloadUrl))
            return external.DownloadUrl;
        return $"{_apiV2BaseUrl}/modpacks/{Uri.EscapeDataString(packCode)}/dlls/{Uri.EscapeDataString(external.Sha256)}";
    }

    private sealed class RepairPreparation
    {
        public required ModPackRepairCheckResult Check { get; init; }
        public RepairPlan? Plan { get; init; }
    }

    private sealed class RepairTarget
    {
        public string? ErrorCode { get; init; }
        public string? InstallPath { get; init; }
    }

    private sealed class RepairPlan
    {
        public required string InstanceId { get; init; }
        public required string DisplayName { get; init; }
        public required string PackCode { get; init; }
        public required string Origin { get; init; }
        public required string Platform { get; init; }
        public required string InstallPath { get; init; }
        public required ModConfiguration FullMod { get; init; }
        public required ModPack Pack { get; init; }
        public required IReadOnlyList<ModConfiguration> Catalog { get; init; }

        /// <summary>Ponowienie po wcześniejszej awarii: wpis czeka wstrzymany, stare lub częściowe pliki mogą jeszcze istnieć.</summary>
        public bool ResumeFromInProgress { get; init; }
    }

    /// <summary>Punkty styku dla testów wewnętrznych (bez wystawiania API na zewnątrz Core).</summary>
    internal static class RepairTestHooks
    {
        /// <summary>
        /// Wstrzykuje katalog tymczasowy operacji naprawy Epic (tylko testy). Domyślnie naprawa używa
        /// katalogu tymczasowego systemu; test nigdy nie może dopuścić, by był to katalog konfiguracji użytkownika.
        /// </summary>
        internal static void SetRepairTempDirectory(ModPackInstaller installer, string? directory)
            => installer._repairTempDirectory = directory;

        /// <summary>Wstrzykuje fabrykę managera izolowanej instalacji gry dla naprawy Epic (produkcja: null → fail-closed).</summary>
        internal static void SetIsolatedEpicManagerFactory(
            ModPackInstaller installer,
            Func<IDiagnosticsOutput, string, string, IIsolatedEpicGameInstaller>? factory)
            => installer._repairEpicManagerFactory = factory;

        /// <summary>Produkcyjne sprzątanie katalogu tymczasowego naprawy (bez podążania za linkami).</summary>
        internal static void TryDeleteRepairPath(ModPackInstaller installer, string path)
            => installer.TryDeleteRepairPath(path);
    }
}
