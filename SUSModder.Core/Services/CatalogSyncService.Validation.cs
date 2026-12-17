using System;
using System.Collections.Generic;
using SUSModder.Core.Configuration;

namespace SUSModder.Core.Services;

public sealed partial class CatalogSyncService
{
    private static bool ValidateCatalog(List<ModConfiguration> mods, int localCount, out string error)
    {
        error = string.Empty;
        if (mods.Count == 0)
        {
            error = "Katalog jest pusty.";
            return false;
        }

        var ids = new HashSet<int>();
        foreach (var mod in mods)
        {
            if (mod.Id <= 0 && !IsVanilla(mod))
            {
                error = $"Niepoprawne Id moda: {mod.Id} ({mod.ModName}).";
                return false;
            }

            if (!ids.Add(mod.Id))
            {
                error = $"Duplikat Id w odpowiedzi API: {mod.Id}.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(mod.ModName))
            {
                error = $"Pusty ModName dla Id={mod.Id}.";
                return false;
            }

            if (!IsAllowedType(mod.ModType))
            {
                error = $"Niepoprawny ModType '{mod.ModType}' dla {mod.ModName}.";
                return false;
            }

            if (!IsVanilla(mod) &&
                (mod.ModType.Equals("full", StringComparison.OrdinalIgnoreCase) ||
                 mod.ModType.Equals("dll", StringComparison.OrdinalIgnoreCase)))
            {
                if (string.IsNullOrWhiteSpace(mod.ModVersion))
                {
                    error = $"Brak ModVersion dla {mod.ModName}.";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(mod.GitHubRepoOrLink))
                {
                    error = $"Brak linku pobierania dla {mod.ModName}.";
                    return false;
                }
            }
        }

        if (localCount > 0 && mods.Count < localCount * 0.5)
        {
            error = $"Podejrzany spadek liczby modów: {localCount} → {mods.Count}.";
            return false;
        }

        return true;
    }

    // ModName/ModType mogą być jawne null z JSON mimo adnotacji non-nullable — walidacja
    // musi je tolerować i odrzucić katalog, a nie wywalać NullReferenceException.
    private static bool IsVanilla(ModConfiguration mod) =>
        string.Equals(mod.ModName, "AmongUs", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(mod.ModType, "Vanilla", StringComparison.OrdinalIgnoreCase);

    private static bool IsAllowedType(string? modType) =>
        modType is "full" or "dll" or "Vanilla";
}
