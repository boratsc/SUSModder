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

}
