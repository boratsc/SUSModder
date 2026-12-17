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
    public sealed partial class ModInstanceInstaller
    {
        public async Task<ModInstance> CloneInstanceAsync(
            string sourceInstanceId,
            ModInstanceCloneOptions options,
            IProgressReporter? progress = null,
            IDiagnosticsOutput? log = null)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (string.IsNullOrWhiteSpace(options.NewDisplayName))
                throw new ArgumentException("mod_instance_display_name_required", nameof(options));

            log ??= NoOpDiagnosticsOutput.Instance;
            progress ??= NoOpProgressReporter.Instance;

            var source = _instances.GetInstance(sourceInstanceId)
                ?? throw new InvalidOperationException("mod_instance_not_found");

            if (!Directory.Exists(source.InstallPath))
                throw new DirectoryNotFoundException("mod_instance_source_missing");

            var sourceMap = await InstallationMapManager.LoadInstallationMapAsync(source.InstallPath);
            if (sourceMap != null &&
                !string.IsNullOrWhiteSpace(sourceMap.InstanceId) &&
                !string.Equals(sourceMap.InstanceId, source.InstanceId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("mod_instance_clone_map_mismatch");
            }

            var newDisplayName = options.NewDisplayName.Trim();
            var targetPath = ResolveInstallPath(newDisplayName, requestedInstallPath: null);
            EnsurePathCanBeUsedForNewInstance(targetPath);

            log.Write($"[ModInstanceInstaller] Klonuję '{source.DisplayName}' → '{newDisplayName}' ({targetPath})");
            progress.Report(10, "copy");
            FileSystemUtilities.CopyDirectoryContents(source.InstallPath, targetPath);

            var sourceDllRows = _instances.GetDlls(sourceInstanceId);
            if (!options.CopyDlls)
            {
                foreach (var dll in sourceDllRows)
                    TryDeleteDllFile(targetPath, dll.InstalledPath);
            }

            var now = DateTime.UtcNow.ToString("O");
            var clone = new ModInstance
            {
                InstanceId = Guid.NewGuid().ToString("D"),
                DisplayName = newDisplayName,
                BaseModId = source.BaseModId,
                BaseModName = source.BaseModName,
                FullModVersion = source.FullModVersion,
                AmongVersion = source.AmongVersion,
                Platform = source.Platform,
                InstallPath = targetPath,
                Origin = "clone",
                SourcePackCode = source.SourcePackCode,
                PinnedVersion = options.CopyPinnedVersion ? source.PinnedVersion : null,
                AutoUpdateEnabled = options.CopyPinnedVersion && source.AutoUpdateEnabled,
                Notes = source.Notes,
                CreatedAt = now,
                UpdatedAt = now
            };

            _instances.AddInstance(clone);

            if (options.CopyDlls)
            {
                foreach (var dll in sourceDllRows)
                {
                    _instances.AddDll(new ModInstanceDll
                    {
                        InstanceId = clone.InstanceId,
                        DllModId = dll.DllModId,
                        DllName = dll.DllName,
                        DllVersion = dll.DllVersion,
                        Source = dll.Source,
                        Sha256 = dll.Sha256,
                        VtStatus = dll.VtStatus,
                        InstalledPath = dll.InstalledPath,
                        CreatedAt = now
                    });
                }
            }

            if (options.CopyTouConfig)
            {
                foreach (var cfg in _instances.GetConfigs(sourceInstanceId))
                {
                    _instances.AddConfig(new ModInstanceConfig
                    {
                        InstanceId = clone.InstanceId,
                        ConfigType = cfg.ConfigType,
                        ConfigName = cfg.ConfigName,
                        ConfigJson = cfg.ConfigJson,
                        CreatedAt = now,
                        UpdatedAt = now
                    });
                }
            }

            progress.Report(90, "map");
            await SaveClonedInstallationMapAsync(clone, options, sourceMap, log);

            log.Write($"[ModInstanceInstaller] Sklonowano instancję {clone.InstanceId} ({clone.DisplayName}).");
            progress.Report(100, "done");
            return clone;
        }

        private static async Task SaveClonedInstallationMapAsync(
            ModInstance clone,
            ModInstanceCloneOptions options,
            InstallationMap? sourceMap,
            IDiagnosticsOutput log)
        {
            var map = await InstallationMapManager.LoadInstallationMapAsync(clone.InstallPath) ?? new InstallationMap();
            map.Version = "2.0";
            map.InstanceId = clone.InstanceId;
            map.DisplayName = clone.DisplayName;
            map.Origin = "clone";
            map.SourcePackCode = clone.SourcePackCode;
            map.Platform = clone.Platform;
            map.InstalledAt = DateTime.Now;
            map.InstalledBy = string.IsNullOrWhiteSpace(map.InstalledBy) ? "SUSModder" : map.InstalledBy;

            if (sourceMap?.FullMod != null)
            {
                map.FullMod = new FullModInstallation
                {
                    ModId = sourceMap.FullMod.ModId,
                    ModName = sourceMap.FullMod.ModName,
                    ModVersion = sourceMap.FullMod.ModVersion,
                    AmongVersion = sourceMap.FullMod.AmongVersion,
                    InstallPath = clone.InstallPath,
                    InstalledFrom = sourceMap.FullMod.InstalledFrom,
                    LastUpdated = DateTime.Now,
                    AutoUpdateEnabled = clone.AutoUpdateEnabled,
                    PinnedInstallVersion = clone.PinnedVersion
                };
            }

            map.Metadata ??= new InstallationMetadata();
            map.Metadata.Notes = clone.Notes;

            if (!options.CopyDlls)
                map.InstalledDlls = new List<DllModInstallation>();
            else if (sourceMap?.InstalledDlls != null)
                map.InstalledDlls = sourceMap.InstalledDlls.Select(d => new DllModInstallation
                {
                    ModId = d.ModId,
                    ModName = d.ModName,
                    ModVersion = d.ModVersion,
                    InstallPath = d.InstallPath,
                    InstalledFrom = d.InstalledFrom,
                    InstalledAt = d.InstalledAt,
                    LastUpdated = DateTime.Now
                }).ToList();

            await InstallationMapManager.SaveInstallationMapAsync(clone.InstallPath, map);
            log.Write($"[ModInstanceInstaller] Zapisano mapę sklonowanej instancji: {clone.InstallPath}");
        }
    }
}
