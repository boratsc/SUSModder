using System.Collections.Generic;
using System.ComponentModel;
using SUSModder.Core.Configuration;
using SUSModder.Core.Models;
using SUSModder.ViewModels;
using Xunit;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// SUS-51: zachowanie wspólnych właściwości wiersza katalogu (ModItem i ModInstanceItem) zapisane przed
/// wydzieleniem klasy bazowej: kropki statusu, ikona, wyświetlanie wersji i powiadomienia PropertyChanged.
/// Wartości oczekiwane to stan sprzed refaktoru, nie specyfikacja do poprawiania.
/// </summary>
public sealed class CatalogRowItemCharacterizationTests
{
    // installed, installing, update -> busy, update, installed, notInstalled
    [Theory]
    [InlineData(false, false, false, false, false, false, true)]
    [InlineData(false, false, true, false, true, false, true)]
    [InlineData(false, true, false, true, false, false, false)]
    [InlineData(false, true, true, true, false, false, false)]
    [InlineData(true, false, false, false, false, true, false)]
    [InlineData(true, false, true, false, true, false, false)]
    [InlineData(true, true, false, true, false, false, false)]
    [InlineData(true, true, true, true, false, false, false)]
    public void ModItemStatusDots(bool installed, bool installing, bool update,
        bool busy, bool showUpdate, bool showInstalled, bool showNotInstalled)
    {
        var item = new ModItem
        {
            ModType = "full",
            InstallPath = installed ? @"C:\Games\Mod" : null,
            IsInstalling = installing,
            HasUpdateAvailable = update
        };

        Assert.Equal(busy, item.ShowStatusBusy);
        Assert.Equal(showUpdate, item.ShowStatusUpdate);
        Assert.Equal(showInstalled, item.ShowStatusInstalled);
        Assert.Equal(showNotInstalled, item.ShowStatusNotInstalled);
    }

    // busy, catalogUpdate, manifestUpdate, paused -> busy, update, installed (notInstalled zawsze false)
    [Theory]
    [InlineData(false, false, false, false, false, false, true)]
    [InlineData(false, true, false, false, false, true, false)]
    [InlineData(false, false, true, false, false, true, false)]
    [InlineData(true, false, false, false, true, false, false)]
    [InlineData(true, true, true, false, true, false, false)]
    [InlineData(false, false, false, true, false, false, false)]
    [InlineData(false, true, true, true, false, false, false)]
    [InlineData(true, true, false, true, true, false, false)]
    public void ModInstanceItemStatusDots(bool isBusy, bool catalogUpdate, bool manifestUpdate, bool paused,
        bool busy, bool showUpdate, bool showInstalled)
    {
        var item = Pack(paused ? ModInstanceOrigins.RepairInProgress : ModInstanceOrigins.SharedPack);
        item.IsBusy = isBusy;
        item.HasUpdateAvailable = catalogUpdate;
        item.PackUpdateInfo = new ModPackUpdateInfo { HasUpdate = manifestUpdate };

        Assert.Equal(busy, item.ShowStatusBusy);
        Assert.Equal(showUpdate, item.ShowStatusUpdate);
        Assert.Equal(showInstalled, item.ShowStatusInstalled);
        Assert.False(item.ShowStatusNotInstalled);
    }

    [Fact]
    public void PausedFlagFromUiHidesInstalledDotLikeSavedOrigin()
    {
        var item = Pack(ModInstanceOrigins.SharedPack);
        Assert.True(item.ShowStatusInstalled);

        item.IsRepairPaused = true;

        Assert.False(item.ShowStatusInstalled);
        Assert.False(item.ShowStatusUpdate);
    }

    [Fact]
    public void IconSourceKeyFallsBackToPngFileNameForBothRows()
    {
        var mod = new ModItem { PngFileName = "mod.png" };
        var pack = new ModInstanceItem(Instance(ModInstanceOrigins.SharedPack), "pack.png", 0, false);
        var packWithoutPng = new ModInstanceItem(Instance(ModInstanceOrigins.SharedPack), null, 0, false);

        Assert.Equal("mod.png", mod.IconSourceKey);
        Assert.Equal("pack.png", pack.IconSourceKey);
        Assert.Equal(string.Empty, packWithoutPng.IconSourceKey);

        mod.VersionedIconKey = "mod:12";
        pack.VersionedIconKey = "mod:12";
        Assert.Equal("susmodder-icon:mod:12", mod.IconSourceKey);
        Assert.Equal("susmodder-icon:mod:12", pack.IconSourceKey);

        mod.VersionedIconKey = null;
        pack.VersionedIconKey = null;
        Assert.Equal("mod.png", mod.IconSourceKey);
        Assert.Equal("pack.png", pack.IconSourceKey);
    }

    [Fact]
    public void ModItemVersionPresentation_NotInstalledUsesStableCatalogRelease()
    {
        var item = new ModItem
        {
            ModType = "full",
            ModVersion = "2.0.0-beta",
            LatestStableVersion = "1.9.0",
            AvailableReleases = new List<ModRelease>
            {
                new() { Version = "1.9.0", AmongVersion = "2026.11.20" },
                new() { Version = "2.0.0-beta", AmongVersion = "2026.12.1", IsBeta = true, IsCurrent = true }
            }
        };

        Assert.Equal("1.9.0", item.DisplayVersion);
        Assert.True(item.HasDisplayVersion);
        Assert.Equal("2026.11.20", item.DisplayAmongVersion);
        Assert.True(item.ShowGameVersionDetails);
        Assert.False(item.HasGameVersionMismatch);
        Assert.False(item.ShowInstalledGameVersionDetails);
        Assert.False(item.ShowRequiredGameVersionDetails);
    }

    [Fact]
    public void ModItemVersionPresentation_InstalledWithOtherGameVersionShowsMismatch()
    {
        var item = new ModItem
        {
            ModType = "full",
            ModVersion = "1.9.0",
            InstallPath = @"C:\Games\Mod",
            AvailableReleases = new List<ModRelease> { new() { Version = "1.9.0", AmongVersion = "2026.11.20" } }
        };
        item.CardInstallation = new FullModInstallation { ModVersion = "1.9.0", AmongVersion = "2026.8.1" };

        Assert.Equal("1.9.0", item.DisplayVersion);
        Assert.True(item.HasDisplayVersion);
        Assert.True(item.HasGameVersionMismatch);
        Assert.True(item.ShowInstalledGameVersionDetails);
        Assert.True(item.ShowRequiredGameVersionDetails);
        Assert.Null(item.DisplayAmongVersion);
        Assert.False(item.ShowGameVersionDetails);
    }

    [Fact]
    public void ModItemVersionPresentation_UnknownVersionHidesDetails()
    {
        var item = new ModItem { ModType = "dll", ModVersion = "unknown", AmongVersion = "2026.11.20" };

        Assert.Null(item.DisplayVersion);
        Assert.False(item.HasDisplayVersion);
        Assert.Null(item.DisplayAmongVersion);
        Assert.False(item.ShowGameVersionDetails);
        Assert.False(item.HasGameVersionMismatch);
    }

    [Fact]
    public void ModInstanceItemVersionPresentation_MatchingCatalogRelease()
    {
        var item = Pack(ModInstanceOrigins.SharedPack, amongVersion: "2026.11.20", catalogAmong: "2026.11.20");

        Assert.Equal("1.2.3", item.DisplayVersion);
        Assert.True(item.HasDisplayVersion);
        Assert.Equal("2026.11.20", item.DisplayAmongVersion);
        Assert.True(item.ShowGameVersionDetails);
        Assert.False(item.HasGameVersionMismatch);
        Assert.False(item.ShowInstalledGameVersionDetails);
        Assert.False(item.ShowRequiredGameVersionDetails);
    }

    [Fact]
    public void ModInstanceItemVersionPresentation_OtherGameVersionShowsMismatch()
    {
        var item = Pack(ModInstanceOrigins.SharedPack, amongVersion: "2026.8.1", catalogAmong: "2026.11.20");

        Assert.True(item.HasGameVersionMismatch);
        Assert.True(item.ShowInstalledGameVersionDetails);
        Assert.True(item.ShowRequiredGameVersionDetails);
        Assert.Null(item.DisplayAmongVersion);
        Assert.False(item.ShowGameVersionDetails);
    }

    [Fact]
    public void ModInstanceItemVersionPresentation_PinnedConflictHidesVersion()
    {
        var instance = Instance(ModInstanceOrigins.SharedPack);
        instance.AutoUpdateEnabled = false;
        instance.PinnedVersion = "1.0.0";
        var item = new ModInstanceItem(instance, null, 0, false, Catalog("2026.11.20"));

        Assert.Null(item.DisplayVersion);
        Assert.False(item.HasDisplayVersion);
        Assert.Null(item.DisplayAmongVersion);
        Assert.False(item.ShowGameVersionDetails);
        Assert.False(item.HasGameVersionMismatch);
    }

    [Fact]
    public void ModItemNotifications()
    {
        var item = new ModItem();

        Assert.Equal(new[] { "VersionedIconKey", "IconSourceKey" }, Raised(item, () => item.VersionedIconKey = "k"));
        Assert.Equal(new[] { "PngFileName", "IconPath", "IconSourceKey" }, Raised(item, () => item.PngFileName = "a.png"));
        Assert.Equal(new[] { "IsCheckedForBulk" }, Raised(item, () => item.IsCheckedForBulk = true));
        Assert.Equal(new[]
            {
                "IsInstalling", "CanInstall", "ShowBetaInstall", "ShowNormalInstall", "ShowStatusBusy",
                "ShowStatusUpdate", "ShowStatusInstalled", "ShowStatusNotInstalled"
            },
            Raised(item, () => item.IsInstalling = true));
        Assert.Equal(new[] { "HasUpdateAvailable", "ShowStatusUpdate", "ShowStatusInstalled" },
            Raised(item, () => item.HasUpdateAvailable = true));

        var installPath = Raised(item, () => item.InstallPath = @"C:\Games\Mod");
        foreach (var name in new[]
                 {
                     "IsInstalled", "DisplayVersion", "HasDisplayVersion", "HasGameVersionMismatch",
                     "ShowInstalledGameVersionDetails", "ShowRequiredGameVersionDetails", "DisplayAmongVersion",
                     "ShowGameVersionDetails", "ShowStatusInstalled", "ShowStatusNotInstalled"
                 })
            Assert.Contains(name, installPath);

        var modVersion = Raised(item, () => item.ModVersion = "1.0.0");
        foreach (var name in new[]
                 {
                     "DisplayVersion", "HasDisplayVersion", "HasGameVersionMismatch", "ShowInstalledGameVersionDetails",
                     "ShowRequiredGameVersionDetails", "DisplayAmongVersion", "ShowGameVersionDetails"
                 })
            Assert.Contains(name, modVersion);
    }

    [Fact]
    public void ModInstanceItemNotifications()
    {
        var item = Pack(ModInstanceOrigins.SharedPack);

        Assert.Equal(new[] { "VersionedIconKey", "IconSourceKey" }, Raised(item, () => item.VersionedIconKey = "k"));
        Assert.Equal(new[] { "IsCheckedForBulk" }, Raised(item, () => item.IsCheckedForBulk = true));
        Assert.Equal(new[]
            {
                "IsBusy", "ShowStatusBusy", "ShowStatusInstalled", "ShowStatusUpdate", "PackCompatIsReady",
                "PackCompatHasMismatch", "ShowPackCompatNotChecked", "PackCompatCheckFailed", "ShowPackCompatCheckFailed",
                "ShowPackCompatUnknown", "ShowRepairUnavailable", "CanStartRepair", "CanRecheckRepair",
                "ShowRepairStartAction", "ShowRepairResumeAction", "ShowRepairCheckError", "IsLaunchAvailable"
            },
            Raised(item, () => item.IsBusy = true));
        Assert.Equal(new[]
            {
                "HasUpdateAvailable", "ShowStatusUpdate", "ShowLaunchPack", "ShowUpdatePack", "ShowStatusInstalled",
                "PackStatusBadge", "PackCompatIsReady", "PackCompatHasMismatch", "ShowPackCompatNotChecked",
                "PackCompatCheckFailed", "ShowPackCompatCheckFailed", "ShowPackCompatUnknown"
            },
            Raised(item, () => item.HasUpdateAvailable = true));
        var repairPaused = Raised(item, () => item.IsRepairPaused = true);
        Assert.Contains("ShowStatusInstalled", repairPaused);
        Assert.Contains("ShowStatusUpdate", repairPaused);
    }

    private static List<string> Raised(INotifyPropertyChanged item, System.Action change)
    {
        var names = new List<string>();
        void Handler(object? _, PropertyChangedEventArgs e) => names.Add(e.PropertyName!);
        item.PropertyChanged += Handler;
        change();
        item.PropertyChanged -= Handler;
        return names;
    }

    private static ModInstance Instance(string origin, string amongVersion = "2026.11.20") => new()
    {
        InstanceId = "instance-1",
        DisplayName = "Test pack",
        BaseModName = "Town of Us",
        BaseModId = 12,
        FullModVersion = "1.2.3",
        AmongVersion = amongVersion,
        Origin = origin,
        AutoUpdateEnabled = true,
        SourcePackCode = "PACK-1234"
    };

    private static ModInstanceItem Pack(string origin, string amongVersion = "2026.11.20", string catalogAmong = "2026.11.20") =>
        new(Instance(origin, amongVersion), "pack.png", 2, false, Catalog(catalogAmong));

    private static ModConfiguration Catalog(string amongVersion) => new()
    {
        Id = 12,
        ModType = "full",
        ModVersion = "1.2.3",
        AmongVersion = amongVersion,
        AvailableReleases = new List<ModRelease> { new() { Version = "1.2.3", AmongVersion = amongVersion } }
    };
}
