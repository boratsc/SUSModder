using System.Reflection;
using SUSModder.Core.Configuration;
using SUSModder.Core.Models;
using SUSModder.ViewModels;
using Xunit;

namespace SUSModder.Tests.ViewModels;

/// <summary>Jedna etykieta „Wersja gry pasuje" znaczy dokładnie to — nie sugeruje testu całego zestawu.</summary>
public class CompatibilityLabelTests
{
    private static ModConfiguration Catalog(string stable = "1.7.3", string beta = "1.7.9") => new()
    {
        Id = 12,
        ModType = "full",
        ModVersion = beta,
        AmongVersion = "2026-9-29",
        LatestStableVersion = stable,
        LatestBetaVersion = beta,
        AvailableReleases = new List<ModRelease>
        {
            new() { Version = stable, AmongVersion = "2026-8-18" },
            new() { Version = beta, AmongVersion = "2026-9-29", IsBeta = true }
        }
    };

    private static ModInstanceItem Pack(ModConfiguration? catalog = null) =>
        new(new ModInstance
        {
            DisplayName = "Mira", BaseModName = "Mira", BaseModId = 12,
            FullModVersion = "1.7.3", AmongVersion = "2026-8-18"
        }, "mira.png", 2, false, catalog ?? Catalog());

    [Fact]
    public void PackReleaseIsNotTakenFromBetaOfSameNumber()
    {
        var pack = Pack(Catalog(stable: "1.7.3", beta: "1.7.3"));

        Assert.Null(pack.RequiredAmongVersion);
        Assert.False(pack.PackCompatIsReady);
    }

    [Fact]
    public void MatchingGameVersionAndVerifiablePackStayReady()
    {
        var pack = Pack();
        Assert.True(pack.PackCompatIsReady);
        Assert.Equal("2026-8-18", pack.DisplayAmongVersion);
    }

    [Fact]
    public void ModItemReleaseIsNotTakenFromBetaOfSameNumber()
    {
        var catalog = Catalog();
        catalog.LatestStableVersion = catalog.LatestBetaVersion;
        catalog.AvailableReleases =
        [
            new() { Version = "1.7.9", AmongVersion = "2026-9-29", IsBeta = true }
        ];
        var item = ModItemAdapter.FromConfig(catalog);

        Assert.Equal("1.7.9", item.DisplayVersion);
        Assert.Null(item.DisplayAmongVersion);
        Assert.Null(item.RequiredAmongVersion);
    }
}

/// <summary>Odróżnienie nieudanego sprawdzenia od jeszcze niesprawdzonego.</summary>
public class CompatibilityCheckFailureTests
{
    private static ModConfiguration Catalog() => new()
    {
        Id = 12, ModType = "full", ModVersion = "1.7.9", AmongVersion = "2026-9-29",
        LatestStableVersion = "1.7.3", LatestBetaVersion = "1.7.9",
        AvailableReleases = new List<ModRelease>
        {
            new() { Version = "1.7.3", AmongVersion = "2026-8-18" },
            new() { Version = "1.7.9", AmongVersion = "2026-9-29", IsBeta = true }
        }
    };

    private static ModInstanceItem Pack() =>
        new(new ModInstance
        {
            DisplayName = "Mira", BaseModName = "Mira", BaseModId = 12,
            FullModVersion = "1.7.3", AmongVersion = "2026-8-18", PinnedVersion = "1.7.3"
        }, "mira.png", 2, false, Catalog());

    [Fact]
    public void FailedCheckIsNotReportedAsNeverChecked()
    {
        var pack = Pack();
        Assert.True(pack.PackCompatIsReady);
        Assert.False(pack.PackCompatCheckFailed);
        Assert.False(pack.ShowPackCompatNotChecked);
        Assert.False(pack.ShowPackCompatUnknown);

        pack.PackUpdateInfo = new ModPackUpdateInfo { CheckSucceeded = false };

        Assert.True(pack.PackCompatCheckFailed);
        Assert.True(pack.ShowPackCompatCheckFailed);
        Assert.False(pack.ShowPackCompatUnknown);
    }

    [Fact]
    public void RunningStateHidesBothCheckMessages()
    {
        var pack = Pack();
        pack.PackUpdateInfo = new ModPackUpdateInfo { CheckSucceeded = false };
        pack.IsBusy = true;

        Assert.False(pack.ShowPackCompatCheckFailed);
        Assert.False(pack.ShowPackCompatUnknown);
    }
}