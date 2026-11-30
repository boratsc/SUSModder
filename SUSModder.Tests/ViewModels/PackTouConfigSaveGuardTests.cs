using System;
using System.Linq;
using SUSModder.Core.Models;
using SUSModder.ViewModels;
using Xunit;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// Zapis configu ToU do zestawu zmieniłby snapshot, który naprawa przenosi na nowy wpis.
/// Blokujemy tylko ten jeden zestaw — reszta listy i zwykły zapis działają jak dotąd.
/// </summary>
public sealed class PackTouConfigSaveGuardTests
{
    [Fact]
    public void PausedEntryCannotSaveTouConfig()
    {
        var item = Item(ModInstanceOrigins.RepairInProgress);

        Assert.True(item.IsRepairPaused);
        Assert.False(item.CanSaveTouConfig);
    }

    [Fact]
    public void RepairRunningOrQueuedBlocksSaveTouConfig()
    {
        var item = Item(ModInstanceOrigins.SharedPack);
        Assert.True(item.CanSaveTouConfig);

        item.IsRepairing = true;
        Assert.False(item.CanSaveTouConfig);

        item.IsRepairing = false;
        item.IsRepairActionRunning = true;
        Assert.False(item.CanSaveTouConfig);

        item.IsRepairActionRunning = false;
        Assert.True(item.CanSaveTouConfig);
    }

    [Fact]
    public void OrdinaryPackKeepsSavingUnchanged()
    {
        var item = Item(ModInstanceOrigins.SharedPack);

        Assert.False(item.IsRepairPaused);
        Assert.True(item.CanSaveTouConfig);
    }

    [Fact]
    public void OtherPacksAreUnaffectedByOnePacksRepair()
    {
        var repairing = Item(ModInstanceOrigins.SharedPack);
        var other = Item(ModInstanceOrigins.SharedPack);

        repairing.IsRepairActionRunning = true;

        Assert.False(repairing.CanSaveTouConfig);
        Assert.True(other.CanSaveTouConfig);
    }

    [Fact]
    public void CanSaveTouConfigRaisesChangeNotification()
    {
        var item = Item(ModInstanceOrigins.SharedPack);
        var raised = 0;
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ModInstanceItem.CanSaveTouConfig))
                raised++;
        };

        item.IsRepairing = true;
        item.IsRepairActionRunning = true;

        Assert.Equal(2, raised);
    }

    private static ModInstanceItem Item(string origin) => new(new ModInstance
    {
        InstanceId = "instance-1",
        DisplayName = "Test pack",
        BaseModName = "Test mod",
        FullModVersion = "1.2.3",
        AmongVersion = "2026.11.10",
        Platform = "steam",
        Origin = origin,
        RepairPausedOrigin = origin == ModInstanceOrigins.RepairInProgress ? ModInstanceOrigins.SharedPack : null,
        SourcePackCode = "PACK-1234"
    }, null, 0, hasTouConfig: true);
}