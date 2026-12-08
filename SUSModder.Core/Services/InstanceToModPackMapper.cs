using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Services
{
    /// <summary>
    /// Mapuje lokalną instancję modpacka na żądanie utworzenia udostępnionej paczki (API #16).
    /// </summary>
    /// <remarks>
    /// Kontrakt <c>ModInstanceDll.InstalledPath</c>: ścieżka względna stawiana NA katalogu gry instancji
    /// (Epic: <c>InstallPath\AmongUs</c>, Steam: <c>InstallPath</c>). Tak zapisują wiersze naprawa
    /// i instalator instancji; starsze wiersze mogły zostać zapisane bez prefiksu AmongUs.
    /// </remarks>
    public sealed class InstanceToModPackMapper
    {
        private readonly IModInstanceRepository _instances;

        public InstanceToModPackMapper(IModInstanceRepository instances)
        {
            _instances = instances ?? throw new ArgumentNullException(nameof(instances));
        }

        public ModPackCreateRequest Map(
            string instanceId,
            string? packDisplayName = null,
            int ttlDays = 30,
            string? creatorName = null,
            string? discordInvite = null)
        {
            var instance = _instances.GetInstance(instanceId)
                ?? throw new InvalidOperationException("mod_instance_not_found");

            var dllRows = _instances.GetDlls(instanceId);
            var dllMods = dllRows
                .Where(d => d.DllModId.HasValue)
                .Select(d => new ModPackDllModRequest
                {
                    DllModId = d.DllModId!.Value,
                    DllModVersion = string.IsNullOrWhiteSpace(d.DllVersion) ? "latest" : d.DllVersion
                })
                .ToList();

            var externalDllEntries = dllRows
                .Where(d => !d.DllModId.HasValue && string.Equals(d.Source, "external", StringComparison.OrdinalIgnoreCase))
                .Select(MapExternalDll)
                .Where(d => d != null)
                .Cast<(ModPackExternalDllDeclaration Declaration, string FilePath)>()
                .ToList();
            var externalDlls = externalDllEntries.Select(e => e.Declaration).ToList();
            var externalDllFilePaths = externalDllEntries.Select(e => e.FilePath).ToList();

            JsonElement? touConfig = TryReadTouConfig(instanceId);

            return new ModPackCreateRequest
            {
                CreatorName = string.IsNullOrWhiteSpace(creatorName) ? null : creatorName.Trim(),
                FullModId = instance.BaseModId,
                FullModVersion = string.IsNullOrWhiteSpace(instance.FullModVersion) ? "latest" : instance.FullModVersion,
                ModName = string.IsNullOrWhiteSpace(packDisplayName) ? instance.DisplayName : packDisplayName.Trim(),
                DiscordInvite = string.IsNullOrWhiteSpace(discordInvite) ? null : discordInvite.Trim(),
                TtlDays = ttlDays,
                DllMods = dllMods,
                TouConfig = touConfig,
                ExternalDlls = externalDlls,
                ExternalDllFilePaths = externalDllFilePaths
            };
        }

        private static string ResolveInstanceBase(string installPath)
            => string.IsNullOrEmpty(installPath) ? installPath
                : Directory.Exists(Path.Combine(installPath, "AmongUs")) ? Path.Combine(installPath, "AmongUs") : installPath;

        private (ModPackExternalDllDeclaration Declaration, string FilePath)? MapExternalDll(ModInstanceDll row)
        {
            if (string.IsNullOrWhiteSpace(row.InstalledPath))
                return null;

            var installPath = _instances.GetInstance(row.InstanceId)?.InstallPath ?? string.Empty;
            string fullPath;
            if (Path.IsPathRooted(row.InstalledPath))
            {
                fullPath = row.InstalledPath;
            }
            else
            {
                fullPath = Path.Combine(ResolveInstanceBase(installPath), row.InstalledPath);

                // Historyczne wiersze pisane przez DllModificationService mają prefiks AmongUs (dlatego
                // PathSettings.GetActualModPath zwraca katalog gry). Gdy plik jest tylko tam, użyj niego.
                if (!File.Exists(fullPath))
                {
                    var withPrefix = Path.Combine(installPath, row.InstalledPath);
                    if (File.Exists(withPrefix))
                        fullPath = withPrefix;
                }
            }

            if (!File.Exists(fullPath))
                return null;

            var fileName = Path.GetFileName(fullPath);
            var sha256 = string.IsNullOrWhiteSpace(row.Sha256)
                ? ComputeSha256(fullPath)
                : row.Sha256;
            var info = new FileInfo(fullPath);

            return (
                new ModPackExternalDllDeclaration
                {
                    FileName = fileName,
                    FileSha256 = sha256,
                    FileSize = info.Length
                },
                fullPath);
        }

        private JsonElement? TryReadTouConfig(string instanceId)
        {
            var configs = _instances.GetConfigs(instanceId);
            var tou = configs.FirstOrDefault(c =>
                string.Equals(c.ConfigType, "tou", StringComparison.OrdinalIgnoreCase));
            if (tou == null || string.IsNullOrWhiteSpace(tou.ConfigJson))
                return null;

            try
            {
                using var doc = JsonDocument.Parse(tou.ConfigJson);
                return doc.RootElement.Clone();
            }
            catch
            {
                return null;
            }
        }

        private static string ComputeSha256(string path)
        {
            using var stream = File.OpenRead(path);
            var hash = SHA256.HashData(stream);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
    }
}
