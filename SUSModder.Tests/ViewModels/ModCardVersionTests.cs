using System;
using System.Collections.Generic;
using SUSModder.Core.Configuration;
using SUSModder.Core.Models;
using SUSModder.ViewModels;
using Xunit;

namespace SUSModder.Tests.ViewModels;

public class ModCardVersionTests
{
    private static ModConfiguration Catalog() => new()
    {
        Id = 12, ModType = "full", ModVersion = "1.7.9", AmongVersion = "2026-9-29",
        GitHubRepoOrLink = "https://susmodder.app/api/v2/downloads/mod/12/1.7.9-beta2?platform=steam&arch=x86",
        LastUpdated = new DateTime(2026, 9, 29),
        LatestStableVersion = "1.7.3", LatestBetaVersion = "1.7.9",
        AvailableReleases = new List<ModRelease>
        {
            new() { Version = "1.7.3", AmongVersion = "2026-8-18" },
            new() { Version = "1.7.9", AmongVersion = "2026-9-29", IsBeta = true }
        }
    };

    [Fact]
    public void MixedSeparatorsAreRejectedOnCardAndInstance()
    {
        var config = Catalog();
        config.InstallPath = @"C:\Games\Mira";
        var card = ModItemAdapter.FromConfig(config);
        card.CardInstallation = new FullModInstallation { ModVersion = "1.7.3", AmongVersion = "2026.11-20" };
        var instance = new ModInstanceItem(new ModInstance { AmongVersion = "2026.11-20" }, null, 0, false);

        Assert.Null(card.InstalledAmongVersion);
        Assert.Null(instance.InstalledAmongVersion);
    }

    [Fact]
    public void UninstalledShowsStableReleaseAndItsGameVersion()
    {
        var item = ModItemAdapter.FromConfig(Catalog());
        Assert.Equal("v1.7.3 · 2026-8-18", item.BrowserSubtitle);
        Assert.Equal("1.7.3", item.DisplayVersion);
        Assert.Equal("2026-8-18", item.DisplayAmongVersion);
        Assert.Equal("Pełny mod", item.CatalogTypeBadge);
        Assert.Null(item.RepositoryDetails);
        Assert.Null(item.DetailLastUpdated);
        Assert.True(item.ShowNewerBetaOnCard);
        Assert.False(item.ShowInstallationSubtitle);
        Assert.True(item.ShowBetaInstall);
        Assert.False(item.ShowNormalInstall);
        Assert.Equal("1.7.9", ModItemAdapter.ToConfig(item).ModVersion);
    }

    [Fact]
    public void InstalledMapIsSeparateAndUpdatesSubtitle()
    {
        var config = Catalog();
        config.InstallPath = @"C:\Games\Mira";
        var item = ModItemAdapter.FromConfig(config);
        var notifications = new List<string?>();
        item.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);
        item.CardInstallation = new FullModInstallation
        {
            ModVersion = "1.7.3", AmongVersion = "2026-8-18",
            InstalledFrom = "https://susmodder.app/api/v2/downloads/mod/12/1.7.3?platform=steam&arch=x86",
            LastUpdated = new DateTime(2026, 8, 18)
        };
        Assert.Equal("v1.7.3 · 2026-8-18", item.BrowserSubtitle);
        Assert.Equal("1.7.3", item.DisplayVersion);
        Assert.Equal("2026-8-18", item.DisplayAmongVersion);
        Assert.Equal("2026-8-18", item.InstalledAmongVersion);
        Assert.Equal("2026-8-18", item.RequiredAmongVersion);
        Assert.False(item.HasGameVersionMismatch);
        Assert.Equal("Pełny mod", item.CatalogTypeBadge);
        Assert.Equal(item.CardInstallation.InstalledFrom, item.RepositoryDetails);
        Assert.Equal(item.CardInstallation.LastUpdated, item.DetailLastUpdated);
        Assert.True(item.ShowInstallationSubtitle);
        Assert.False(item.ShowBetaInstall);
        Assert.Equal("1.7.9", ModItemAdapter.ToConfig(item).ModVersion);
        item.CardInstallation = new FullModInstallation { ModVersion = "1.7.9", AmongVersion = "2026-9-29", IsBeta = true };
        Assert.Equal("v1.7.9 · 2026-9-29", item.BrowserSubtitle);
        Assert.Equal("BETA", item.CatalogTypeBadge);
        Assert.Contains(nameof(ModItem.BrowserSubtitle), notifications);
        item.InstallPath = null;
        Assert.Null(item.CardInstallation);
        Assert.Equal("v1.7.3 · 2026-8-18", item.BrowserSubtitle);
    }

    [Fact]
    public void ConflictingInstalledGameVersionIsShownSeparatelyFromRequiredVersion()
    {
        var config = Catalog();
        config.InstallPath = @"C:\Games\Mira";
        var item = ModItemAdapter.FromConfig(config);
        item.CardInstallation = new FullModInstallation
        {
            ModVersion = "1.7.3",
            AmongVersion = "2026-9-29"
        };

        Assert.Null(item.DisplayAmongVersion);
        Assert.Equal("2026-9-29", item.InstalledAmongVersion);
        Assert.Equal("2026-8-18", item.RequiredAmongVersion);
        Assert.True(item.HasGameVersionMismatch);
        Assert.True(item.ShowInstalledGameVersionDetails);
        Assert.True(item.ShowRequiredGameVersionDetails);
        Assert.Equal("v1.7.3", item.BrowserSubtitle);
    }

    [Theory]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData("Nieznana")]
    [InlineData("latest")]
    [InlineData("not-a-version")]
    [InlineData("2026.13.40")]
    [InlineData("2026.2.31")]
    [InlineData("0000.1.1")]
    public void MissingOrInvalidInstalledGameVersionIsNotPresentedAsMatching(string amongVersion)
    {
        var config = Catalog();
        config.InstallPath = @"C:\Games\Mira";
        var item = ModItemAdapter.FromConfig(config);
        item.CardInstallation = new FullModInstallation
        {
            ModVersion = "1.7.3",
            AmongVersion = amongVersion
        };

        Assert.Null(item.DisplayAmongVersion);
        Assert.Null(item.InstalledAmongVersion);
        Assert.Equal("2026-8-18", item.RequiredAmongVersion);
        Assert.False(item.HasGameVersionMismatch);
    }

    [Fact]
    public void MissingRequiredGameVersionIsNotPresentedAsMatching()
    {
        var config = Catalog();
        config.InstallPath = @"C:\Games\Mira";
        config.AvailableReleases[0].AmongVersion = "unknown";
        var item = ModItemAdapter.FromConfig(config);
        item.CardInstallation = new FullModInstallation
        {
            ModVersion = "1.7.3",
            AmongVersion = "2026-8-18"
        };

        Assert.Null(item.DisplayAmongVersion);
        Assert.Equal("2026-8-18", item.InstalledAmongVersion);
        Assert.Null(item.RequiredAmongVersion);
        Assert.False(item.HasGameVersionMismatch);
    }

    [Fact]
    public void MissingMapDoesNotPairUnknownVersionWithBetaGame()
    {
        var config = Catalog();
        config.InstallPath = @"C:\Games\Mira";
        config.ModVersion = "1.6.0";
        Assert.Equal("v1.6.0", ModItemAdapter.FromConfig(config).BrowserSubtitle);
        config.AvailableReleases.Clear();
        config.InstallPath = null;
        Assert.Equal("v1.7.3", ModItemAdapter.FromConfig(config).BrowserSubtitle);
    }

    [Fact]
    public void LegacyCatalogKeepsVersionPair()
    {
        var item = ModItemAdapter.FromConfig(new ModConfiguration { ModVersion = "1.7.3", AmongVersion = "2026-8-18" });
        Assert.Equal("v1.7.3 · 2026-8-18", item.BrowserSubtitle);
        Assert.False(item.ShowNewerBetaOnCard);
    }

    [Fact]
    public void PinnedStableDoesNotFallBackToCurrentBeta()
    {
        var config = Catalog();
        config.InstallPath = @"C:\Games\Mira";
        config.ModVersion = "1.7.3";
        var item = ModItemAdapter.FromConfig(config);
        item.DisableAutoUpdatePrompt = true;
        item.PinnedInstallVersion = "1.7.3";

        Assert.True(item.IsPinnedVersionInstall);
        Assert.Equal("1.7.3", item.DisplayVersion);
        Assert.Equal("2026-8-18", item.DisplayAmongVersion);
        Assert.Equal("Pełny mod", item.CatalogTypeBadge);
        Assert.Null(item.RepositoryDetails);
    }

    [Fact]
    public void InstalledWithoutMapDoesNotPresentCatalogBetaAsInstalledVersion()
    {
        var config = Catalog();
        config.InstallPath = @"C:\Games\Mira";
        var item = ModItemAdapter.FromConfig(config);

        Assert.Null(item.DisplayVersion);
        Assert.False(item.HasDisplayVersion);
        Assert.Null(item.DisplayAmongVersion);
        Assert.Equal(string.Empty, item.BrowserSubtitle);
    }

    [Fact]
    public void UnknownReleaseKeepsVersionButHidesUncertainDetails()
    {
        var item = ModItemAdapter.FromConfig(Catalog());
        item.LatestStableVersion = "9.9.9";

        Assert.Equal("9.9.9", item.DisplayVersion);
        Assert.Null(item.DisplayAmongVersion);
        Assert.False(item.ShowGameVersionDetails);
        Assert.Null(item.RepositoryDetails);
        Assert.Null(item.DetailLastUpdated);
    }

    [Fact]
    public void SameStableAndBetaNumberKeepsUninstalledStableBadge()
    {
        var config = Catalog();
        config.LatestStableVersion = "1.7.3";
        config.LatestBetaVersion = "1.7.3";
        config.AvailableReleases =
        [
            new() { Version = "1.7.3", AmongVersion = "2026-8-18" },
            new() { Version = "1.7.3", AmongVersion = "2026-9-29", IsBeta = true }
        ];
        var item = ModItemAdapter.FromConfig(config);

        Assert.Equal("Pełny mod", item.CatalogTypeBadge);
        Assert.Equal("2026-8-18", item.DisplayAmongVersion);
        Assert.Equal("2026-8-18", item.RequiredAmongVersion);
    }

    [Theory]
    [InlineData(false, "2026-8-18", "Pełny mod")]
    [InlineData(true, "2026-9-29", "BETA")]
    public void SameStableAndBetaNumberUsesInstalledChannel(bool isBeta, string amongVersion, string badge)
    {
        var config = Catalog();
        config.InstallPath = @"C:\Games\Mira";
        config.LatestStableVersion = "1.7.3";
        config.LatestBetaVersion = "1.7.3";
        config.AvailableReleases =
        [
            new() { Version = "1.7.3", AmongVersion = "2026-8-18" },
            new() { Version = "1.7.3", AmongVersion = "2026-9-29", IsBeta = true }
        ];
        var item = ModItemAdapter.FromConfig(config);
        item.CardInstallation = new FullModInstallation
        {
            ModVersion = "1.7.3",
            AmongVersion = amongVersion,
            IsBeta = isBeta
        };

        Assert.Equal(badge, item.CatalogTypeBadge);
        Assert.Equal(amongVersion, item.DisplayAmongVersion);
        Assert.Equal(amongVersion, item.RequiredAmongVersion);
        Assert.False(item.HasGameVersionMismatch);
    }

    [Fact]
    public void StableNumberKnownOnlyAsBetaIsNotGuessed()
    {
        var config = Catalog();
        config.LatestStableVersion = "1.7.9";
        config.LatestBetaVersion = "1.7.9";
        config.AvailableReleases = [new() { Version = "1.7.9", AmongVersion = "2026-9-29", IsBeta = true }];
        var item = ModItemAdapter.FromConfig(config);

        Assert.Equal("1.7.9", item.DisplayVersion);
        Assert.Null(item.DisplayAmongVersion);
        Assert.Null(item.RequiredAmongVersion);
        Assert.False(item.ShowGameVersionDetails);
        Assert.Equal("Pełny mod", item.CatalogTypeBadge);
        Assert.Null(item.RepositoryDetails);
    }

    [Fact]
    public void MissingVersionDoesNotShowBetaBadge()
    {
        var item = new ModItem { ModType = "full" };
        Assert.False(item.HasDisplayVersion);
        Assert.Equal("Pełny mod", item.CatalogTypeBadge);
    }

    [Fact]
    public void LegacyCatalogCanUsePairedVersionGameAndSource()
    {
        var item = ModItemAdapter.FromConfig(new ModConfiguration
        {
            Id = 12,
            ModType = "full",
            ModVersion = "1.7.3",
            AmongVersion = "2026-8-18",
            GitHubRepoOrLink = "https://susmodder.app/api/v2/downloads/mod/12/1.7.3?platform=steam&arch=x86",
            LastUpdated = new DateTime(2026, 8, 18)
        });

        Assert.Equal("2026-8-18", item.DisplayAmongVersion);
        Assert.Equal(item.GitHubRepoOrLink, item.RepositoryDetails);
        Assert.Equal(item.LastUpdated, item.DetailLastUpdated);
    }

    [Theory]
    [InlineData("1.7.3")]
    [InlineData("1.7.2")]
    [InlineData(null)]
    [InlineData("unknown")]
    public void BadgesRequireNewerComparableBeta(string? beta)
    {
        var item = ModItemAdapter.FromConfig(Catalog());
        item.LatestBetaVersion = beta;
        Assert.False(item.ShowNewerBetaOnCard);
        Assert.True(item.ShowInstallationSubtitle);
        Assert.False(item.ShowBetaInstall);
        Assert.True(item.ShowNormalInstall);
    }

    [Fact]
    public void ToConfigRoundtripPreservesPopularity()
    {
        var item = ModItemAdapter.FromConfig(new ModConfiguration { Popularity30d = 42 });
        Assert.Equal(42, ModItemAdapter.ToConfig(item).Popularity30d);
    }

    [Fact]
    public void SplitRequiresFullModMatchingReleaseAndIdleState()
    {
        var item = ModItemAdapter.FromConfig(Catalog());
        item.IsInstalling = true;
        Assert.False(item.ShowBetaInstall);
        item.IsInstalling = false;
        item.ModType = "dll";
        Assert.False(item.ShowBetaInstall);
        item.ModType = "full";
        item.AvailableReleases = new List<ModRelease>();
        Assert.False(item.ShowBetaInstall);
        Assert.True(item.ShowNormalInstall);
    }
}
