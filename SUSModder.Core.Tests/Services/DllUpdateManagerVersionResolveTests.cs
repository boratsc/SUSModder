using SUSModder.Core.Configuration;
using SUSModder.Core.Models;
using SUSModder.Core.Services;

namespace SUSModder.Core.Tests.Services;

public class DllUpdateManagerVersionResolveTests
{
    [Theory]
    [InlineData("same", false)]
    [InlineData("upgrade", true)]
    [InlineData("downgrade", true)]
    [InlineData("unknown", false)]
    [InlineData(null, false)]
    public void OnlyServerRelationsOfferUpdates(string? relation, bool expected)
    {
        var resolution = new DllResolution { Kind = DllResolutionKind.Matched, Version = "1", Relation = relation };
        Assert.Equal(expected, DllUpdateManager.IsActionableResolution(resolution));
    }

    [Fact]
    public void UnavailableDoesNotOfferUpdate() => Assert.False(DllUpdateManager.IsActionableResolution(
        new DllResolution { Kind = DllResolutionKind.ServerUnavailable, Version = "1", Relation = "upgrade" }));

    [Fact]
    public void MixedRelationsSplitWithoutLosingSelection()
    {
        var a = new ModConfiguration { ModName = "A" };
        var b = new ModConfiguration { ModName = "B" };
        var c = new ModConfiguration { ModName = "C" };
        var update = new DllUpdateInfo { LocationUpdates = [
            new() { FullMod = a, Relation = "upgrade" },
            new() { FullMod = b, Relation = "downgrade" },
            new() { FullMod = c, Relation = "upgrade" }], SelectedLocations = [a, b] };
        var (automatic, manual) = DllUpdateManager.SplitByAutoEligibility(update, true);
        Assert.Equal([a], automatic!.SelectedLocations);
        Assert.Equal([b], manual!.SelectedLocations);
        Assert.Equal(2, automatic.LocationUpdates.Count);
    }
}
