using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// Kopie zapasowe transakcji (.backup-guid) i katalogi odzyskiwania (.recovery-ts) zawierają pełną
/// mapę instalacji, bo są kopią całego katalogu moda. Bez pominięcia startowa migracja traktowałaby
/// je jako zainstalowane mody i użytkownik zobaczyłby w liście „ducha" po przerwanej aktualizacji.
/// </summary>
public sealed class InstallationMapDiscoveryTests
{
    [Fact]
    public async Task DiscoverInstalledModsAsync_SkipsTransactionLeftovers()
    {
        var root = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        var real = Path.Combine(root, "ToU");
        var backup = Path.Combine(root, "ToU.backup-" + Guid.NewGuid().ToString("N"));
        var recovery = Path.Combine(root, "ToU.recovery-20260101010101");

        try
        {
            foreach (var dir in new[] { real, backup, recovery })
            {
                Directory.CreateDirectory(dir);
                await InstallationMapManager.SaveInstallationMapAsync(dir, new InstallationMap
                {
                    FullMod = new FullModInstallation { ModId = 7, ModName = "ToU", InstallPath = dir }
                });
            }

            var discovered = await InstallationMapManager.DiscoverInstalledModsAsync(root, new RecordingDiagnosticsOutput());

            Assert.Single(discovered);
            Assert.Equal(real, discovered[0].FullMod.InstallPath);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task DiscoverInstalledModsAsync_SkipsLeftoversNestedUnderModDirectory()
    {
        // Wariant Epic: mapa leży poziom niżej (<mod>/AmongUs), więc pozostałość też może być zagnieżdżona.
        var root = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        var epicMod = Path.Combine(root, "ToU", "AmongUs");
        var leftover = Path.Combine(root, "ToU", "AmongUs.backup-" + Guid.NewGuid().ToString("N"));

        try
        {
            foreach (var dir in new[] { epicMod, leftover })
            {
                Directory.CreateDirectory(dir);
                await InstallationMapManager.SaveInstallationMapAsync(dir, new InstallationMap
                {
                    FullMod = new FullModInstallation { ModId = 7, ModName = "ToU", InstallPath = dir }
                });
            }

            var discovered = await InstallationMapManager.DiscoverInstalledModsAsync(root, new RecordingDiagnosticsOutput());

            Assert.Single(discovered);
            Assert.Equal(epicMod, discovered[0].FullMod.InstallPath);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
}
