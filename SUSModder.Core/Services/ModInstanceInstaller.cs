using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using SUSModder.Core.Api;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Services
{
    /// <summary>
    /// Tworzy i utrzymuje lokalne instancje modpacków bez nadpisywania katalogowego InstallPath moda.
    /// </summary>
    public sealed partial class ModInstanceInstaller
    {
        private readonly IModInstanceRepository _instances;
        private readonly DllReleaseResolver? _resolver;
        private readonly IFullModInstanceInstaller _fullModInstaller;
        private readonly IDllModInstanceInstaller? _dllInstaller;
        private readonly Func<string, InstallationMap, Task> _saveInstallationMap;

        public ModInstanceInstaller(
            IConfiguration configuration,
            IModInstanceRepository instances,
            DllModificationService? dllService = null)
            : this(
                instances,
                new ModManagerFullModInstanceInstaller(configuration),
                dllService == null ? null : new DllModificationServiceInstanceInstaller(dllService))
        {
        }

        public ModInstanceInstaller(
            IModInstanceRepository instances,
            IFullModInstanceInstaller fullModInstaller,
            IDllModInstanceInstaller? dllInstaller = null)
            : this(instances, fullModInstaller, dllInstaller, InstallationMapManager.SaveInstallationMapAsync)
        {
        }

        internal ModInstanceInstaller(
            IModInstanceRepository instances,
            IFullModInstanceInstaller fullModInstaller,
            IDllModInstanceInstaller? dllInstaller,
            Func<string, InstallationMap, Task> saveInstallationMap,
            DllReleaseResolver? resolver = null)
        {
            _resolver = resolver;
            _instances = instances ?? throw new ArgumentNullException(nameof(instances));
            _fullModInstaller = fullModInstaller ?? throw new ArgumentNullException(nameof(fullModInstaller));
            _dllInstaller = dllInstaller;
            _saveInstallationMap = saveInstallationMap ?? throw new ArgumentNullException(nameof(saveInstallationMap));
        }

        public async Task<ModInstance> InstallFullModInstanceAsync(
            ModConfiguration fullMod,
            string displayName,
            string platform,
            IProgressReporter? progress = null,
            IDiagnosticsOutput? log = null,
            ModManagerUserCallbacks? userCallbacks = null,
            string origin = "manual",
            string? sourcePackCode = null,
            string? requestedInstallPath = null,
            string? notes = null,
            Action<string>? onSpeedUpdate = null)
        {
            if (fullMod == null) throw new ArgumentNullException(nameof(fullMod));
            if (!string.Equals(fullMod.ModType, "full", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("mod_instance_requires_full_mod");
            if (string.IsNullOrWhiteSpace(displayName))
                throw new ArgumentException("mod_instance_display_name_required", nameof(displayName));
            if (string.IsNullOrWhiteSpace(platform))
                throw new ArgumentException("mod_instance_platform_required", nameof(platform));

            progress ??= NoOpProgressReporter.Instance;
            log ??= NoOpDiagnosticsOutput.Instance;
            userCallbacks ??= new ModManagerUserCallbacks();

            var installPath = ResolveInstallPath(displayName, requestedInstallPath);
            // Równoległa instalacja do tego samego katalogu odpada od razu, inaczej jej sprzątanie skasowałoby cudze pliki.
            using var pathClaim = ClaimInstallPath(installPath);
            EnsurePathCanBeUsedForNewInstance(installPath);

            // Naprawa sprząta własnymi siłami (potrzebuje plików do wznowienia), reszta nie zostawia osieroconego katalogu.
            var cleanupOnFailure = !ModInstanceOrigins.IsRepairInProgress(string.IsNullOrWhiteSpace(origin) ? "manual" : origin.Trim());
            var targetExisted = Directory.Exists(installPath);

            log.Write($"[ModInstanceInstaller] Instaluję instancję '{displayName}' do: {installPath}");
            try
            {
                var installResult = await _fullModInstaller.InstallAsync(
                    fullMod,
                    installPath,
                    platform,
                    progress,
                    log,
                    userCallbacks,
                    onSpeedUpdate);

                if (!installResult.Success)
                {
                    throw new InvalidOperationException(
                        installResult.ErrorMessage ?? "mod_instance_install_failed");
                }
            }
            catch
            {
                if (cleanupOnFailure)
                    CleanupFailedNewInstall(installPath, targetExisted, log);
                throw;
            }

            var now = DateTime.UtcNow.ToString("O");
            var instance = new ModInstance
            {
                InstanceId = Guid.NewGuid().ToString("D"),
                DisplayName = displayName.Trim(),
                BaseModId = fullMod.Id,
                BaseModName = fullMod.ModName ?? string.Empty,
                FullModVersion = fullMod.ModVersion ?? string.Empty,
                AmongVersion = fullMod.AmongVersion ?? string.Empty,
                Platform = platform.Trim().ToLowerInvariant(),
                InstallPath = installPath,
                Origin = string.IsNullOrWhiteSpace(origin) ? "manual" : origin.Trim(),
                SourcePackCode = string.IsNullOrWhiteSpace(sourcePackCode) ? null : sourcePackCode.Trim(),
                PinnedVersion = null,
                AutoUpdateEnabled = false,
                Notes = notes ?? string.Empty,
                CreatedAt = now,
                UpdatedAt = now
            };

            try
            {
                _instances.AddInstance(instance);
            }
            catch
            {
                // Pliki są już na dysku, a wpisu nie ma: bez sprzątania ponowna próba trafiłaby na mod_instance_target_not_empty.
                if (cleanupOnFailure)
                    CleanupFailedNewInstall(installPath, targetExisted, log);
                throw;
            }
            try
            {
                await SaveInstallationMapV2Async(instance, fullMod, log);
            }
            catch (Exception ex)
            {
                // Bez mapy wpis nie ma dowodu własności (aktualizacje odmówią), a wołający i tak traktują wyjątek jako
                // porażkę instalacji: wpis nie może zostać w bazie. Naprawa tworzy tymczasowy wpis, który też znika.
                try
                {
                    _instances.DeleteInstance(instance.InstanceId);
                }
                catch (Exception rollbackEx)
                {
                    log.Write($"[ModInstanceInstaller] Nie udało się cofnąć wpisu {instance.InstanceId}: {rollbackEx.Message}");
                }
                if (ModInstanceOrigins.IsRepairInProgress(instance.Origin))
                    throw new RepairInstallationMapSaveException(instance, ex);
                CleanupFailedNewInstall(installPath, targetExisted, log);
                throw;
            }

            log.Write($"[ModInstanceInstaller] Utworzono instancję {instance.InstanceId} ({instance.DisplayName}).");
            return instance;
        }

        /// <summary>
        /// Naprawa wstrzymanego wpisu: mod główny wchodzi do istniejącego folderu tego samego wpisu, a pliki mapy
        /// dostają z powrotem prawdziwe origin z <paramref name="pending"/>. InstanceId i decyzje o wersji zostają.
        /// </summary>
        public async Task<ModInstance> InstallFullModIntoExistingAsync(
            ModConfiguration fullMod,
            ModInstance pending,
            string installPath,
            IProgressReporter? progress = null,
            IDiagnosticsOutput? log = null,
            ModManagerUserCallbacks? userCallbacks = null,
            Action<string>? onSpeedUpdate = null)
        {
            if (fullMod == null) throw new ArgumentNullException(nameof(fullMod));
            if (pending == null) throw new ArgumentNullException(nameof(pending));
            if (!string.Equals(fullMod.ModType, "full", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("mod_instance_requires_full_mod");

            progress ??= NoOpProgressReporter.Instance;
            log ??= NoOpDiagnosticsOutput.Instance;
            userCallbacks ??= new ModManagerUserCallbacks();

            // Wyłącznie folder tego samego wpisu: cudzy (mapa innego InstanceId) nie jest dotykany.
            EnsureRepairFolderBelongsToInstance(installPath, pending.InstanceId);

            log.Write($"[ModInstanceInstaller] Wznawiam instalację '{pending.DisplayName}' w: {installPath}");
            var installResult = await _fullModInstaller.InstallAsync(
                fullMod,
                installPath,
                pending.Platform,
                progress,
                log,
                userCallbacks,
                onSpeedUpdate);
            if (!installResult.Success)
                throw new InvalidOperationException(installResult.ErrorMessage ?? "mod_instance_install_failed");

            pending.InstallPath = installPath;
            pending.BaseModId = fullMod.Id;
            pending.BaseModName = fullMod.ModName ?? pending.BaseModName;
            pending.FullModVersion = fullMod.ModVersion ?? pending.FullModVersion;
            pending.AmongVersion = fullMod.AmongVersion ?? pending.AmongVersion;
            pending.UpdatedAt = DateTime.UtcNow.ToString("O");
            _instances.UpdateInstance(pending);

            try
            {
                await SaveInstallationMapV2Async(pending, fullMod, log);
            }
            catch (Exception ex)
            {
                throw new RepairInstallationMapSaveException(pending, ex);
            }
            return pending;
        }

        private static void EnsureRepairFolderBelongsToInstance(string path, string instanceId)
        {
            if (!Directory.Exists(path))
                return;

            if (File.Exists(Path.Combine(path, ".susmodder-install.json")))
            {
                var (map, _) = LoadInstallationMapForInstanceAsync(path).GetAwaiter().GetResult();
                if (map != null &&
                    !string.IsNullOrWhiteSpace(map.InstanceId) &&
                    !string.Equals(map.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("mod_instance_delete_map_mismatch");
                }
            }

            // Wspólny skan o semantyce kanonu (błąd IO = "jest link", fail-closed).
            if (RepairSessionCopyGuard.HasAnyReparsePoint(path))
                throw new InvalidOperationException("mod_pack_repair_path_is_link");
        }

        public async Task<ModInstanceDll> InstallDllToInstanceAsync(
            ModConfiguration dllMod,
            string instanceId,
            string platform,
            IDiagnosticsOutput? log = null)
        {
            if (_dllInstaller == null)
                throw new InvalidOperationException("mod_instance_dll_service_required");
            if (dllMod == null) throw new ArgumentNullException(nameof(dllMod));
            if (!string.Equals(dllMod.ModType, "dll", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("mod_instance_requires_dll_mod");

            log ??= NoOpDiagnosticsOutput.Instance;
            var instance = _instances.GetInstance(instanceId)
                ?? throw new InvalidOperationException("mod_instance_not_found");

            var target = new ModConfiguration
            {
                Id = instance.BaseModId,
                ModName = instance.BaseModName,
                ModType = "full",
                ModVersion = instance.FullModVersion,
                AmongVersion = instance.AmongVersion,
                InstallPath = instance.InstallPath
            };

            var installedPath = await _dllInstaller.InstallAsync(dllMod, target, platform);
            if (string.IsNullOrWhiteSpace(installedPath))
                throw new InvalidOperationException("mod_instance_dll_install_failed");

            foreach (var existing in _instances.GetDlls(instance.InstanceId)
                         .Where(d => d.DllModId == dllMod.Id)
                         .ToList())
            {
                _instances.RemoveDll(existing.Id);
            }

            var relativePath = TryGetRelativePath(instance.InstallPath, installedPath);
            var row = new ModInstanceDll
            {
                InstanceId = instance.InstanceId,
                DllModId = dllMod.Id,
                DllName = dllMod.ModName ?? string.Empty,
                DllVersion = dllMod.ModVersion ?? string.Empty,
                Source = "catalog",
                InstalledPath = relativePath,
                CreatedAt = DateTime.UtcNow.ToString("O")
            };
            _instances.AddDll(row);

            log.Write($"[ModInstanceInstaller] DLL {row.DllName} przypisany do instancji {instance.InstanceId}.");
            return row;
        }

        public async Task<RenameInstanceResult> RenameInstanceAsync(string instanceId, string displayName, IDiagnosticsOutput? log = null)
        {
            if (string.IsNullOrWhiteSpace(displayName))
                throw new ArgumentException("mod_instance_display_name_required", nameof(displayName));

            log ??= NoOpDiagnosticsOutput.Instance;
            var instance = _instances.GetInstance(instanceId)
                ?? throw new InvalidOperationException("mod_instance_not_found");

            _instances.RenameInstance(instanceId, displayName.Trim());
            instance.DisplayName = displayName.Trim();
            try
            {
                return new RenameInstanceResult(await UpdateInstallationMapMetadataAsync(instance));
            }
            catch (DirectoryNotFoundException)
            {
                return new RenameInstanceResult(RenameMapStatus.Missing);
            }
            catch (Exception ex)
            {
                log.Write("[ModInstanceInstaller] Nie udało się zaktualizować mapy po zmianie nazwy.");
                return new RenameInstanceResult(RenameMapStatus.Failed, ex);
            }
        }

        public async Task DeleteInstanceAsync(
            string instanceId,
            bool deleteFiles,
            IDiagnosticsOutput? log = null,
            bool deleteRow = true)
        {
            log ??= NoOpDiagnosticsOutput.Instance;
            var instance = _instances.GetInstance(instanceId)
                ?? throw new InvalidOperationException("mod_instance_not_found");

            if (deleteFiles && Directory.Exists(instance.InstallPath))
            {
                await EnsureSafeToDeleteInstanceFilesAsync(instance, log);
                Directory.Delete(instance.InstallPath, recursive: true);
                log.Write($"[ModInstanceInstaller] Usunięto folder instancji: {instance.InstallPath}");
            }

            // Naprawa najpierw kasuje tylko pliki (deleteRow: false) i dopiero potem oznacza wpis jako wstrzymany.
            if (deleteRow)
                _instances.DeleteInstance(instanceId);
        }

        /// <summary>
        /// Chroni przed skasowaniem cudzego folderu (mapa z innym InstanceId).
        /// Brak mapy lub puste InstanceId nie blokuje usuwania — tylko log + best-effort heal.
        /// </summary>
        internal static async Task EnsureSafeToDeleteInstanceFilesAsync(ModInstance instance, IDiagnosticsOutput log)
        {
            var rootMap = await InstallationMapManager.ReadStrictAsync(instance.InstallPath);
            InstallationMap? nestedMap;
            var nestedDirectory = Path.Combine(instance.InstallPath, "AmongUs");
            try
            {
                File.GetAttributes(nestedDirectory);
            }
            catch (FileNotFoundException)
            {
                nestedDirectory = string.Empty;
            }
            catch (DirectoryNotFoundException)
            {
                nestedDirectory = string.Empty;
            }
            nestedMap = string.IsNullOrEmpty(nestedDirectory)
                ? null
                : await InstallationMapManager.ReadStrictAsync(nestedDirectory);

            foreach (var candidate in new[] { rootMap, nestedMap })
            {
                if (candidate != null && !string.IsNullOrWhiteSpace(candidate.InstanceId) &&
                    !string.Equals(candidate.InstanceId, instance.InstanceId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("mod_instance_delete_map_mismatch");
            }

            var map = rootMap ?? nestedMap;
            var mapDirectory = rootMap != null ? instance.InstallPath : nestedDirectory;

            if (map == null)
            {
                log.Write($"[ModInstanceInstaller] Brak Installation Map przy usuwaniu {instance.InstanceId} — kontynuuję.");
                return;
            }

            if (string.IsNullOrWhiteSpace(map.InstanceId) && !string.IsNullOrWhiteSpace(mapDirectory))
            {
                log.Write($"[ModInstanceInstaller] Mapa bez InstanceId przy usuwaniu {instance.InstanceId} — dopisuję i kontynuuję.");
                var mismatch = false;
                try
                {
                    var status = await InstallationMapManager.UpdateInstallationMapAsync(mapDirectory, current =>
                    {
                        if (!string.IsNullOrWhiteSpace(current.InstanceId))
                        {
                            mismatch = !string.Equals(current.InstanceId, instance.InstanceId, StringComparison.OrdinalIgnoreCase);
                            return false;
                        }

                        current.InstanceId = instance.InstanceId;
                        current.Version = string.IsNullOrWhiteSpace(current.Version) ? "2.0" : current.Version;
                        return true;
                    });
                    if (status == InstallationMapManager.UpdateStatus.Missing)
                        throw new InvalidOperationException("mod_instance_delete_map_changed");
                }
                catch (Exception ex)
                {
                    log.Write($"[ModInstanceInstaller] Nie udało się dopisać InstanceId do mapy: {ex.Message}");
                    throw;
                }

                if (mismatch)
                    throw new InvalidOperationException("mod_instance_delete_map_mismatch");
            }
        }

        private static async Task<(InstallationMap? Map, string? MapDirectory)> LoadInstallationMapForInstanceAsync(
            string installPath)
        {
            var map = await InstallationMapManager.LoadInstallationMapAsync(installPath);
            if (map != null)
                return (map, installPath);

            var actualPath = PathSettings.GetActualModPath(installPath);
            if (!string.IsNullOrEmpty(actualPath) &&
                !string.Equals(actualPath, installPath, StringComparison.OrdinalIgnoreCase))
            {
                map = await InstallationMapManager.LoadInstallationMapAsync(actualPath);
                if (map != null)
                    return (map, actualPath);
            }

            return (null, null);
        }

        public void MarkInstanceLaunched(string instanceId)
        {
            if (_instances.GetInstance(instanceId) == null)
                throw new InvalidOperationException("mod_instance_not_found");

            _instances.UpdateLastLaunched(instanceId);
        }

        public async Task UpdateInstanceAsync(
            string instanceId,
            ModConfiguration updatedFullMod,
            IReadOnlyList<ModConfiguration> catalogMods,
            string platform,
            IProgressReporter? progress = null,
            IDiagnosticsOutput? log = null,
            ModManagerUserCallbacks? userCallbacks = null,
            Action<string>? onSpeedUpdate = null,
            IReadOnlySet<int>? dllIdsHandledByCaller = null)
        {
            if (updatedFullMod == null)
                throw new ArgumentNullException(nameof(updatedFullMod));
            if (!string.Equals(updatedFullMod.ModType, "full", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("mod_instance_requires_full_mod");
            if (string.IsNullOrWhiteSpace(platform))
                throw new ArgumentException("mod_instance_platform_required", nameof(platform));

            progress ??= NoOpProgressReporter.Instance;
            log ??= NoOpDiagnosticsOutput.Instance;
            userCallbacks ??= new ModManagerUserCallbacks();

            // Dwie aktualizacje tej samej instancji naraz przenosiłyby ten sam katalog do kopii,
            // instalowały i cofały na sobie nawzajem (SUS-4). Druga dostaje odmowę zamiast czekać,
            // bo jej plan (wiersze DLL, wersja) pochodzi sprzed pierwszej.
            if (!TryEnterInstanceUpdate(instanceId))
                throw new InvalidOperationException("mod_instance_update_in_progress");
            try
            {
                await UpdateInstanceCoreAsync(instanceId, updatedFullMod, catalogMods, platform, progress, log,
                    userCallbacks, onSpeedUpdate, dllIdsHandledByCaller);
            }
            finally
            {
                ExitInstanceUpdate(instanceId);
            }
        }

        private async Task UpdateInstanceCoreAsync(
            string instanceId,
            ModConfiguration updatedFullMod,
            IReadOnlyList<ModConfiguration> catalogMods,
            string platform,
            IProgressReporter progress,
            IDiagnosticsOutput log,
            ModManagerUserCallbacks userCallbacks,
            Action<string>? onSpeedUpdate,
            IReadOnlySet<int>? dllIdsHandledByCaller)
        {
            var instance = _instances.GetInstance(instanceId)
                ?? throw new InvalidOperationException("mod_instance_not_found");

            var installPath = instance.InstallPath;
            if (string.IsNullOrWhiteSpace(installPath))
                throw new InvalidOperationException("mod_instance_missing_install_path");

            // Przerwana wcześniej aktualizacja (crash/kill) musi zostać domknięta, zanim ta sama
            // instancja zostanie znowu przeniesiona do kopii - inaczej stan z dysku i z bazy się rozjedzie.
            instance = RecoverInterruptedUpdate(instance, log);

            var dllRows = _instances.GetDlls(instanceId).ToList();
            var dllAutoUpdateFlags = await CaptureDllAutoUpdateFlagsAsync(instance);

            log.Write($"[ModInstanceInstaller] Aktualizuję instancję '{instance.DisplayName}' ({instance.FullModVersion} → {updatedFullMod.ModVersion})");

            progress.Report(5, "preparing");
            var backupPath = Path.TrimEndingDirectorySeparator(installPath) + $".backup-{Guid.NewGuid():N}";
            var hasBackup = false;
            var oldVersion = instance.FullModVersion;
            var oldAmongVersion = instance.AmongVersion;
            var oldUpdatedAt = instance.UpdatedAt;
            var databaseUpdateAttempted = false;
            var journalPath = UpdateJournalPath(installPath);
            if (Directory.Exists(installPath))
            {
                // Dziennik przed przeniesieniem: po crashu wiadomo, czyja jest kopia i czy baza
                // zdążyła przyjąć nową wersję.
                WriteUpdateJournal(journalPath, new InstanceUpdateJournal
                {
                    InstanceId = instance.InstanceId,
                    BackupPath = backupPath,
                    OldVersion = oldVersion,
                    OldAmongVersion = oldAmongVersion,
                    NewVersion = updatedFullMod.ModVersion ?? oldVersion,
                    NewAmongVersion = updatedFullMod.AmongVersion ?? oldAmongVersion,
                    Phase = InstanceUpdateJournal.PhaseInstalling
                });
                try
                {
                    Directory.Move(installPath, backupPath);
                }
                catch
                {
                    TryDeleteFile(journalPath, log);
                    throw;
                }
                hasBackup = true;
            }
            else if (File.Exists(installPath))
            {
                throw new IOException("mod_instance_target_is_file");
            }

            try
            {
                Directory.CreateDirectory(installPath);
                progress.Report(15, "full_mod");
                var result = await _fullModInstaller.InstallAsync(
                    updatedFullMod,
                    installPath,
                    platform,
                    progress,
                    log,
                    userCallbacks,
                    onSpeedUpdate);
                if (!result.Success)
                    throw new InvalidOperationException(result.ErrorMessage ?? "mod_instance_install_failed");
                // Jak w ModInstallTransaction: sukces bez żadnych plików to porażka, kopia jest wtedy jedyną kopią danych.
                if (!(Directory.Exists(installPath) && Directory.EnumerateFileSystemEntries(installPath).Any()))
                    throw new InvalidOperationException("mod_instance_install_empty");

                instance.FullModVersion = updatedFullMod.ModVersion ?? instance.FullModVersion;
                instance.AmongVersion = updatedFullMod.AmongVersion ?? instance.AmongVersion;
                instance.UpdatedAt = DateTime.UtcNow.ToString("O");
                await SaveInstallationMapV2Async(instance, updatedFullMod, log);
                databaseUpdateAttempted = true;
                _instances.UpdateInstance(instance);
                if (hasBackup)
                    MarkUpdateJournalCommitted(journalPath, log);
            }
            catch (Exception updateException)
            {
                instance.FullModVersion = oldVersion;
                instance.AmongVersion = oldAmongVersion;
                instance.UpdatedAt = oldUpdatedAt;
                var rollbackErrors = new List<Exception>();
                try
                {
                    // Zapis kompensujący przywraca też UpdatedAt (UpdateInstance stemplowałby bieżący czas).
                    if (databaseUpdateAttempted)
                        _instances.RestoreInstance(instance);
                }
                catch (Exception ex)
                {
                    rollbackErrors.Add(ex);
                }
                try
                {
                    if (Directory.Exists(installPath))
                        Directory.Delete(installPath, recursive: true);
                    if (hasBackup)
                        Directory.Move(backupPath, installPath);
                }
                catch (Exception ex)
                {
                    rollbackErrors.Add(ex);
                }
                // Dziennik zostaje, gdy pliki nie wróciły: następna aktualizacja domknie stan.
                if (rollbackErrors.Count == 0 && hasBackup)
                    TryDeleteFile(journalPath, log);
                if (rollbackErrors.Count > 0)
                    throw new IOException($"mod_instance_restore_failed: backup={backupPath}; cause={updateException.Message}; rollback={string.Join("; ", rollbackErrors.Select(e => e.Message))}",
                        new AggregateException(new[] { updateException }.Concat(rollbackErrors)));
                throw;
            }


            // The old directory is gone. Caller-owned DLL rows must not claim files exist
            // while the caller is resolving or reinstalling them (or gets cancelled).
            foreach (var row in dllRows.Where(row => row.DllModId is int id && dllIdsHandledByCaller?.Contains(id) == true))
                _instances.RemoveDll(row.Id);

            // Kopia starej wersji jest jedynym źródłem dodatków, których nie udało się przywrócić.
            var dllRestoreIncomplete = false;
            if (_dllInstaller != null && dllRows.Count > 0)
            {
                var dllIndex = 0;
                foreach (var row in dllRows)
                {
                    dllIndex++;
                    if (row.DllModId is int dllId && dllIdsHandledByCaller?.Contains(dllId) == true)
                        continue;
                    var dllMod = catalogMods.FirstOrDefault(c => c.Id == row.DllModId);
                    if (dllMod == null)
                    {
                        _instances.RemoveDll(row.Id);
                        dllRestoreIncomplete = true;
                        log.Write($"[ModInstanceInstaller] Ostrzeżenie: nie przywrócono DLL#{row.DllModId}, brak w katalogu.");
                        continue;
                    }

                    progress.Report(70 + (dllIndex * 25 / Math.Max(1, dllRows.Count)), row.DllName);
                    try
                    {
                        var resolver = _resolver ?? (SUSModderApiClientProvider.TryGetDefault() is { } api ? new DllReleaseResolver(api) : null);
                        var resolution = resolver == null ? null : await resolver.ResolveAsync(dllMod, instance.AmongVersion, platform, row.DllVersion);
                        if (resolution?.Kind != DllResolutionKind.Matched || resolution.PinnedConfig == null)
                        {
                            _instances.RemoveDll(row.Id);
                            dllRestoreIncomplete = true;
                            log.Write($"[ModInstanceInstaller] Ostrzeżenie: nie przywrócono DLL {row.DllName}: {resolution?.Kind.ToString() ?? "ServerUnavailable"}.");
                            continue;
                        }
                        await InstallDllToInstanceAsync(resolution.PinnedConfig, instanceId, platform, log);
                        if (row.DllModId.HasValue && dllAutoUpdateFlags.TryGetValue(row.DllModId.Value, out var autoUpdateEnabled))
                            await ApplyDllAutoUpdateFlagAsync(instance.InstallPath, row.DllModId.Value, autoUpdateEnabled);
                    }
                    catch (Exception ex)
                    {
                        _instances.RemoveDll(row.Id);
                        dllRestoreIncomplete = true;
                        log.Write($"[ModInstanceInstaller] Ostrzeżenie: nie udało się przywrócić DLL {row.DllName}: {ex.Message}");
                    }
                }
            }

            progress.Report(100, "done");
            log.Write($"[ModInstanceInstaller] Zaktualizowano instancję {instance.InstanceId} do {instance.FullModVersion}.");
            if (hasBackup)
            {
                if (dllRestoreIncomplete)
                {
                    // Kopia zostaje; skan pozostałości przy starcie pokaże ją użytkownikowi.
                    log.Write($"[ModInstanceInstaller] Nie wszystkie DLL wróciły - zachowuję kopię poprzedniej wersji: {backupPath}");
                }
                else
                {
                    try
                    {
                        Directory.Delete(backupPath, recursive: true);
                    }
                    catch (Exception ex)
                    {
                        log.Write($"[ModInstanceInstaller] Nie udało się usunąć kopii {backupPath}: {ex.Message}");
                    }
                }
                TryDeleteFile(journalPath, log);
            }
        }

        internal static async Task<Dictionary<int, bool>> CaptureDllAutoUpdateFlagsAsync(ModInstance instance)
        {
            var map = await InstallationMapManager.LoadInstallationMapAsync(instance.InstallPath);
            if (map == null)
                return new Dictionary<int, bool>();

            if (!string.IsNullOrWhiteSpace(map.InstanceId) &&
                !string.Equals(map.InstanceId, instance.InstanceId, StringComparison.OrdinalIgnoreCase))
            {
                return new Dictionary<int, bool>();
            }

            return map.InstalledDlls
                .GroupBy(dll => dll.ModId)
                .ToDictionary(group => group.Key, group => group.First().AutoUpdateEnabled);
        }

        internal static async Task ApplyDllAutoUpdateFlagAsync(string installPath, int dllModId, bool autoUpdateEnabled)
        {
            if (string.IsNullOrEmpty(installPath) || !Directory.Exists(installPath))
                return;

            await InstallationMapManager.UpdateInstallationMapAsync(installPath, map =>
            {
                var dll = map.InstalledDlls.FirstOrDefault(d => d.ModId == dllModId);
                if (dll == null)
                    return false;
                dll.AutoUpdateEnabled = autoUpdateEnabled;
                return true;
            });
        }

        private static void TryDeleteDllFile(string installPath, string? relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                return;

            try
            {
                var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installPath));
                var normalized = relativePath.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
                string fullPath;
                if (Path.IsPathRooted(normalized))
                {
                    fullPath = Path.GetFullPath(normalized);
                }
                else
                {
                    // Canonical rows are relative to the instance root (Epic: AmongUs/BepInEx/...).
                    fullPath = Path.GetFullPath(Path.Combine(root, normalized));
                    var firstPart = normalized.Split(Path.DirectorySeparatorChar, 2)[0];
                    if (!File.Exists(fullPath) &&
                        !string.Equals(firstPart, "AmongUs", StringComparison.OrdinalIgnoreCase))
                    {
                        // Legacy Epic rows were relative to the game directory and have no AmongUs prefix.
                        fullPath = Path.GetFullPath(Path.Combine(PathSettings.GetActualModPath(root), normalized));
                    }
                }

                if (IsSameOrChildPath(fullPath, root) && File.Exists(fullPath))
                    File.Delete(fullPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
            {
                // A malformed or inaccessible row must never redirect deletion outside the cloned instance.
            }
        }

        private static bool IsSameOrChildPath(string candidate, string root)
        {
            var relative = Path.GetRelativePath(root, candidate);
            return !Path.IsPathRooted(relative) && relative != ".." &&
                   !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        }

        private static string ResolveInstallPath(string displayName, string? requestedInstallPath)
        {
            if (!string.IsNullOrWhiteSpace(requestedInstallPath))
                return Path.GetFullPath(requestedInstallPath);

            var root = PathSettings.ModsInstallPath;
            Directory.CreateDirectory(root);

            var safeName = SanitizeFolderName(displayName);
            var candidate = Path.Combine(root, safeName);
            if (!Directory.Exists(candidate))
                return candidate;

            for (var i = 2; i < 1000; i++)
            {
                candidate = Path.Combine(root, $"{safeName} ({i})");
                if (!Directory.Exists(candidate))
                    return candidate;
            }

            return Path.Combine(root, $"{safeName}-{Guid.NewGuid():N}");
        }

        private static string SanitizeFolderName(string value)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var chars = value.Trim()
                .Select(ch => invalid.Contains(ch) ? '_' : ch)
                .ToArray();
            var sanitized = new string(chars).Trim();
            return string.IsNullOrWhiteSpace(sanitized) ? "Modpack" : sanitized;
        }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> ActiveInstallPaths =
            new(StringComparer.OrdinalIgnoreCase);

        // shortcut: blokada tylko w obrębie procesu (dwa uruchomienia aplikacji nadal mogłyby się ścigać), do ewentualnego pliku-blokady.
        private static IDisposable ClaimInstallPath(string installPath)
        {
            var key = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installPath));
            if (!ActiveInstallPaths.TryAdd(key, 0))
                throw new IOException("mod_instance_target_not_empty");
            return new PathClaim(key);
        }

        private sealed class PathClaim(string key) : IDisposable
        {
            public void Dispose() => ActiveInstallPaths.TryRemove(key, out _);
        }

        /// <summary>Usuwa to, co stworzyła nieudana próba: cały katalog, a jeśli istniał (pusty) przed próbą, tylko jego zawartość.</summary>
        private static void CleanupFailedNewInstall(string installPath, bool targetExisted, IDiagnosticsOutput log)
        {
            try
            {
                if (!Directory.Exists(installPath))
                    return;
                if (!targetExisted)
                {
                    Directory.Delete(installPath, recursive: true);
                    return;
                }
                foreach (var entry in Directory.EnumerateFileSystemEntries(installPath).ToList())
                {
                    if (Directory.Exists(entry) && !FileSystemUtilities.IsReparsePoint(entry))
                        Directory.Delete(entry, recursive: true);
                    else
                        File.Delete(entry);
                }
            }
            catch (Exception ex)
            {
                log.Write($"[ModInstanceInstaller] Nie udało się posprzątać po nieudanej instalacji {installPath}: {ex.Message}");
            }
        }

        private static void EnsurePathCanBeUsedForNewInstance(string installPath)
        {
            if (Directory.Exists(installPath) && Directory.EnumerateFileSystemEntries(installPath).Any())
                throw new IOException("mod_instance_target_not_empty");

            if (File.Exists(installPath))
                throw new IOException("mod_instance_target_is_file");

            var parent = Path.GetDirectoryName(installPath);
            if (!string.IsNullOrWhiteSpace(parent))
                Directory.CreateDirectory(parent);
        }

        private async Task SaveInstallationMapV2Async(
            ModInstance instance,
            ModConfiguration fullMod,
            IDiagnosticsOutput log)
        {
            var map = await InstallationMapManager.LoadInstallationMapAsync(instance.InstallPath) ?? new InstallationMap();
            map.Version = "2.0";
            map.InstanceId = instance.InstanceId;
            map.DisplayName = instance.DisplayName;
            map.Origin = instance.Origin;
            map.SourcePackCode = instance.SourcePackCode;
            map.Platform = instance.Platform;
            map.InstalledAt = map.InstalledAt == default ? DateTime.Now : map.InstalledAt;
            map.InstalledBy = string.IsNullOrWhiteSpace(map.InstalledBy) ? "SUSModder" : map.InstalledBy;
            map.FullMod = new FullModInstallation
            {
                ModId = instance.BaseModId,
                ModName = instance.BaseModName,
                ModVersion = instance.FullModVersion,
                AmongVersion = instance.AmongVersion,
                InstallPath = instance.InstallPath,
                InstalledFrom = ModDownloadUrlBuilder.Build(fullMod, instance.Platform),
                LastUpdated = DateTime.Now,
                AutoUpdateEnabled = instance.AutoUpdateEnabled,
                PinnedInstallVersion = instance.PinnedVersion
            };
            map.Metadata ??= new InstallationMetadata();
            map.Metadata.Notes = instance.Notes;

            await _saveInstallationMap(instance.InstallPath, map);
            log.Write($"[ModInstanceInstaller] Zapisano Installation Map v2: {instance.InstallPath}");
        }

        private static async Task<RenameMapStatus> UpdateInstallationMapMetadataAsync(ModInstance instance)
        {
            if (string.IsNullOrEmpty(instance.InstallPath))
                return RenameMapStatus.Missing;

            var status = await InstallationMapManager.UpdateInstallationMapAsync(instance.InstallPath, map =>
            {
                if (!string.IsNullOrWhiteSpace(map.InstanceId) &&
                    !string.Equals(map.InstanceId, instance.InstanceId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("mod_instance_map_mismatch");
                map.Version = "2.0";
                map.InstanceId = instance.InstanceId;
                map.DisplayName = instance.DisplayName;
                map.Origin = instance.Origin;
                map.SourcePackCode = instance.SourcePackCode;
                return true;
            });
            return status == InstallationMapManager.UpdateStatus.Missing
                ? RenameMapStatus.Missing
                : RenameMapStatus.Updated;
        }

        private static string TryGetRelativePath(string root, string path)
        {
            try
            {
                return Path.GetRelativePath(root, path);
            }
            catch
            {
                return path;
            }
        }
    }
}
