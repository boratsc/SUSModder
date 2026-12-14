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
            if (ex is RepairInstallationMapSaveException mapEx &&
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

}
