using System;
using SUSModder.Core.Configuration;
using SUSModder.Core.Models;

namespace SUSModder.Core.Services
{
    /// <summary>
    /// Porównanie wersji lokalnej instancji z katalogiem API (badge UPDATE na „Moje zestawy”).
    /// </summary>
    public static class ModInstanceUpdateChecker
    {
        public static bool HasCatalogUpdate(ModInstance instance, ModConfiguration? catalogMod)
        {
            catalogMod = StableUpdateTarget.Resolve(catalogMod);
            if (catalogMod == null || catalogMod.IsBeta || string.IsNullOrWhiteSpace(catalogMod.ModVersion))
                return false;

            if (!instance.AutoUpdateEnabled &&
                !string.IsNullOrWhiteSpace(instance.PinnedVersion) &&
                string.Equals(instance.FullModVersion, instance.PinnedVersion, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return HasNewerCatalogVersion(instance.FullModVersion, catalogMod.ModVersion);
        }

        /// <summary>
        /// Czy aktualizacja zestawu jest zablokowana przez DLL bez wydania dla wersji gry nowego moda
        /// (np. dodatek działa tylko ze starszą wersją). Brak odpowiedzi serwera nie blokuje.
        /// </summary>
        public static async Task<bool> IsUpdateBlockedByDllsAsync(
            ModInstance instance,
            ModConfiguration? catalogMod,
            IEnumerable<ModInstanceDll> dlls,
            IReadOnlyList<ModConfiguration> catalog,
            DllReleaseResolver resolver,
            string? platform = null,
            CancellationToken ct = default)
        {
            var target = StableUpdateTarget.Resolve(catalogMod);
            if (target == null || string.IsNullOrWhiteSpace(target.AmongVersion))
                return false;

            foreach (var dll in dlls)
            {
                var dllMod = catalog.FirstOrDefault(c => c.Id == dll.DllModId);
                if (dllMod == null)
                    continue;
                var resolution = await resolver.ResolveAsync(dllMod, target.AmongVersion, platform ?? instance.Platform, dll.DllVersion, ct);
                if (resolution.Kind == DllResolutionKind.NoCompatibleRelease)
                    return true;
            }

            return false;
        }

        internal static bool HasNewerCatalogVersion(string? installedVersion, string? catalogVersion)
        {
            if (string.IsNullOrWhiteSpace(catalogVersion))
                return false;

            if (string.IsNullOrWhiteSpace(installedVersion) ||
                string.Equals(installedVersion, "unknown", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(installedVersion, "nieznana", StringComparison.OrdinalIgnoreCase))
                return true;

            return ConfigService.IsNewerVersion(catalogVersion, installedVersion);
        }
    }
}
