using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using SUSModder.Core.Configuration;
using SUSModder.Core.Models;

namespace SUSModder.Core.Services;

/// <summary>
/// Cofa w katalogu modów tylko to, co zapisała nieudana aktualizacja (SUS-66). Stan instalacji
/// (InstallPath, LastUpdated) należy do próby, bo trwa ona pod blokadą moda. Dane katalogowe wracają
/// do stanu sprzed próby tylko wtedy, gdy od jej zapisu nikt ich nie zmienił; nowsze dane zapisane
/// w międzyczasie przez synchronizację katalogu zostają.
/// </summary>
public static class FailedUpdateConfigRollback
{
    /// <param name="currentRows">Świeże wiersze z bazy (z <see cref="Data.IModRepository.UpdateMods"/>).</param>
    /// <param name="before">Wiersz sprzed próby; null, gdy mod nie miał wpisu.</param>
    /// <param name="written">Wiersz zapisany przez próbę przed instalacją.</param>
    /// <param name="previousInstallRestored">False po częściowym wycofaniu: poprzednia instalacja nie
    /// wróciła na miejsce, więc wpis nie może wskazywać katalogu jako gotowego do uruchomienia.</param>
    /// <returns>Wiersz do zapisu albo nic.</returns>
    public static IEnumerable<ModConfiguration> Revert(
        List<ModConfiguration> currentRows,
        ModConfiguration? before,
        ModConfiguration written,
        bool previousInstallRestored)
    {
        var current = (before is { Id: > 0 } ? currentRows.FirstOrDefault(c => c.Id == before.Id) : null)
            ?? currentRows.FirstOrDefault(c => c.ModName == written.ModName);
        // Upsert ON CONFLICT(Id) z Id <= 0 nadpisałby obcy wpis katalogu.
        if (current == null || current.Id <= 0)
            return Enumerable.Empty<ModConfiguration>();

        if (before != null && CatalogKey(current) == CatalogKey(written))
            CopyCatalogFields(before, current);

        current.InstallPath = previousInstallRestored ? before?.InstallPath ?? "" : "";
        if (before != null)
            current.LastUpdated = before.LastUpdated;
        return new[] { current };
    }

    /// <summary>Pola zapisywane przez synchronizację katalogu (bez popularności i VirusTotal).</summary>
    private static string CatalogKey(ModConfiguration m) => JsonSerializer.Serialize(new object?[]
    {
        m.ModName ?? "", m.ModType ?? "", m.ModVersion ?? "", m.AmongVersion ?? "", m.Description ?? "",
        m.GitHubRepoOrLink ?? "", m.EpicGitHubRepoOrLink ?? "", m.PngFileName ?? "", m.DllInstallPath ?? "",
        m.HasRoles, m.LobbyRegionBaseUrl ?? "", m.SupportsLobbySharing, m.IsBeta,
        m.LatestStableVersion ?? "", m.LatestBetaVersion ?? "", m.AvailableReleases ?? new List<ModRelease>()
    });

    private static void CopyCatalogFields(ModConfiguration from, ModConfiguration to)
    {
        to.ModName = from.ModName;
        to.ModType = from.ModType;
        to.ModVersion = from.ModVersion;
        to.AmongVersion = from.AmongVersion;
        to.Description = from.Description;
        to.GitHubRepoOrLink = from.GitHubRepoOrLink;
        to.EpicGitHubRepoOrLink = from.EpicGitHubRepoOrLink;
        to.PngFileName = from.PngFileName;
        to.DllInstallPath = from.DllInstallPath;
        to.HasRoles = from.HasRoles;
        to.LobbyRegionBaseUrl = from.LobbyRegionBaseUrl;
        to.SupportsLobbySharing = from.SupportsLobbySharing;
        to.IsBeta = from.IsBeta;
        to.LatestStableVersion = from.LatestStableVersion;
        to.LatestBetaVersion = from.LatestBetaVersion;
        to.AvailableReleases = from.AvailableReleases;
    }
}
