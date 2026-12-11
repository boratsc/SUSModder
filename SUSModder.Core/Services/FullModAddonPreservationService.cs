using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SUSModder.Core.Api;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;

namespace SUSModder.Core.Services;

public sealed class FullModAddonPreservationService
{
    private readonly Func<List<ModConfiguration>> _loadCatalog;
    private readonly Func<ModConfiguration, ModConfiguration, string, Task<string?>> _installDllToModAsync;
    private readonly IDiagnosticsOutput _log;
    private readonly DllReleaseResolver? _resolver;

    public FullModAddonPreservationService(
        ConfigService configService,
        DllModificationService dllModificationService,
        IDiagnosticsOutput log)
        : this(configService.LoadConfig, dllModificationService.InstallDllToModAsync, log)
    {
    }

    internal FullModAddonPreservationService(
        Func<List<ModConfiguration>> loadCatalog,
        Func<ModConfiguration, ModConfiguration, string, Task<string?>> installDllToModAsync,
        IDiagnosticsOutput log,
        DllReleaseResolver? resolver = null)
    {
        _resolver = resolver;
        _loadCatalog = loadCatalog ?? throw new ArgumentNullException(nameof(loadCatalog));
        _installDllToModAsync = installDllToModAsync ?? throw new ArgumentNullException(nameof(installDllToModAsync));
        _log = log ?? throw new ArgumentNullException(nameof(log));
    }

    public async Task<FullModAddonSnapshot> CaptureFromInstallationMapAsync(ModConfiguration fullMod)
    {
        ArgumentNullException.ThrowIfNull(fullMod);

        if (string.IsNullOrEmpty(fullMod.InstallPath))
            return FullModAddonSnapshot.Empty(fullMod.Id, fullMod.ModName, fullMod.InstallPath);

        using var document = System.Text.Json.JsonDocument.Parse(
            await File.ReadAllTextAsync(Path.Combine(fullMod.InstallPath, ".susmodder-install.json")));
        var map = System.Text.Json.JsonSerializer.Deserialize<InstallationMap>(document.RootElement.GetRawText(), new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("Installation map is invalid.");
        var properties = document.RootElement.EnumerateObject().ToList();
        if (!properties.Any(p => string.Equals(p.Name, "fullMod", StringComparison.OrdinalIgnoreCase)) ||
            !properties.Any(p => string.Equals(p.Name, "installedDlls", StringComparison.OrdinalIgnoreCase)) ||
            map.FullMod == null || map.InstalledDlls == null ||
            string.Equals(map.InstalledBy, "SUSModder (migrated)", StringComparison.Ordinal) ||
            !MatchesFullMod(fullMod, map.FullMod))
            throw new InvalidDataException("Installation map is incomplete or belongs to a different mod.");

        return new FullModAddonSnapshot
        {
            FullModId = map.FullMod.ModId,
            FullModName = map.FullMod.ModName,
            InstallPath = map.FullMod.InstallPath,
            FullModAutoUpdateEnabled = map.FullMod.AutoUpdateEnabled,
            FullModDisableAutoUpdatePrompt = map.FullMod.DisableAutoUpdatePrompt,
            FullModPinnedInstallVersion = map.FullMod.PinnedInstallVersion,
            FullModDontShowPostInstallDialog = map.FullMod.DontShowPostInstallDialog,
            DllAddons = map.InstalledDlls
                .Select(dll => new PreservedDllAddon
                {
                    ModId = dll.ModId,
                    ModName = dll.ModName,
                    ModVersion = dll.ModVersion,
                    InstallPath = dll.InstallPath,
                    InstalledFrom = dll.InstalledFrom,
                    AutoUpdateEnabled = dll.AutoUpdateEnabled
                })
                .ToList()
        };
    }

    public async Task<FullModAddonRestoreResult> RestoreToFullModAsync(
        ModConfiguration updatedFullMod,
        FullModAddonSnapshot snapshot,
        string platform)
    {
        ArgumentNullException.ThrowIfNull(updatedFullMod);
        ArgumentNullException.ThrowIfNull(snapshot);

        await ApplyFullModFlagsAsync(updatedFullMod.InstallPath, snapshot);

        if (snapshot.IsEmpty)
            return new FullModAddonRestoreResult();

        var newMap = await InstallationMapManager.LoadInstallationMapAsync(updatedFullMod.InstallPath);
        // Without a map, this configuration is the one just installed, not the old catalog installation.
        var amongVersion = newMap == null ? updatedFullMod.AmongVersion
            : newMap.FullMod != null && MatchesFullMod(updatedFullMod, newMap.FullMod) ? newMap.FullMod.AmongVersion : null;

        var catalogDlls = _loadCatalog()
            .Where(m => string.Equals(m.ModType, "dll", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(m => m.Id, m => m);
        var results = new List<DllAddonRestoreItemResult>();

        foreach (var preservedDll in snapshot.DllAddons)
        {
            if (!catalogDlls.TryGetValue(preservedDll.ModId, out var dllConfig))
            {
                results.Add(CreateResult(preservedDll, DllRestoreStatus.SkippedMissingCatalog, "missingCatalog"));
                _log.Write($"[DllRestore] Pominięto {preservedDll.ModName}: brak w katalogu");
                continue;
            }

            try
            {
                var resolver = _resolver ?? (SUSModderApiClientProvider.TryGetDefault() is { } api ? new DllReleaseResolver(api) : null);
                var resolution = resolver == null ? null : await resolver.ResolveAsync(dllConfig, amongVersion, platform, preservedDll.ModVersion);
                if (resolution?.Kind != DllResolutionKind.Matched || resolution.PinnedConfig == null)
                {
                    results.Add(CreateResult(preservedDll, DllRestoreStatus.Failed, "restoreFailed"));
                    _log.Write($"[DllRestore] Pominięto {preservedDll.ModName}: {resolution?.Kind.ToString() ?? "ServerUnavailable"}");
                    continue;
                }
                var installedPath = await _installDllToModAsync(resolution.PinnedConfig, updatedFullMod, platform);
                if (string.IsNullOrEmpty(installedPath))
                {
                    results.Add(CreateResult(preservedDll, DllRestoreStatus.Failed, "restoreFailed"));
                    _log.Write($"[DllRestore] Nie udało się przywrócić {preservedDll.ModName}");
                    continue;
                }

                await ApplyDllFlagsAsync(updatedFullMod.InstallPath, preservedDll);
                results.Add(CreateResult(preservedDll, DllRestoreStatus.Restored));
                _log.Write($"[DllRestore] Przywrócono {preservedDll.ModName}");
            }
            catch (Exception ex)
            {
                results.Add(CreateResult(preservedDll, DllRestoreStatus.Failed, "restoreFailed"));
                _log.Write($"[DllRestore] Błąd przywracania {preservedDll.ModName}: {ex.Message}");
            }
        }

        return new FullModAddonRestoreResult { Items = results };
    }

    public async Task ApplyFullModFlagsAsync(string? updatedInstallPath, FullModAddonSnapshot snapshot)
    {
        if (string.IsNullOrEmpty(updatedInstallPath) || !Directory.Exists(updatedInstallPath))
            return;

        await InstallationMapManager.UpdateInstallationMapAsync(updatedInstallPath, map =>
        {
            map.FullMod.AutoUpdateEnabled = snapshot.FullModAutoUpdateEnabled;
            map.FullMod.DontShowPostInstallDialog = snapshot.FullModDontShowPostInstallDialog;

            // Version pins and prompt suppression do not survive a successful update.
            return true;
        });
    }

    private async Task ApplyDllFlagsAsync(string? updatedInstallPath, PreservedDllAddon preservedDll)
    {
        if (string.IsNullOrEmpty(updatedInstallPath) || !Directory.Exists(updatedInstallPath))
            return;

        await InstallationMapManager.UpdateInstallationMapAsync(updatedInstallPath, map =>
        {
            var restoredDll = map.InstalledDlls.FirstOrDefault(d => d.ModId == preservedDll.ModId);
            if (restoredDll == null)
                return false;

            restoredDll.AutoUpdateEnabled = preservedDll.AutoUpdateEnabled;
            return true;
        });
    }

    private static bool MatchesFullMod(ModConfiguration fullMod, FullModInstallation installedFullMod)
    {
        if (fullMod.Id > 0 && installedFullMod.ModId > 0)
            return fullMod.Id == installedFullMod.ModId;

        return !string.IsNullOrWhiteSpace(fullMod.ModName) &&
               !string.IsNullOrWhiteSpace(installedFullMod.ModName) &&
               string.Equals(fullMod.ModName, installedFullMod.ModName, StringComparison.OrdinalIgnoreCase);
    }

    private static DllAddonRestoreItemResult CreateResult(
        PreservedDllAddon dll,
        DllRestoreStatus status,
        string? message = null) => new()
        {
            ModId = dll.ModId,
            ModName = dll.ModName,
            Status = status,
            Message = message
        };
}
