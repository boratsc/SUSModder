using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using Xunit;

namespace SUSModder.Tests.Localization;

public class RoadmapLocalizationTests
{
    [Fact]
    public void RoadmapKeysHaveBothLocalesAndMatchingPlaceholders()
    {
        var pl = Read("pl", IsRoadmapKey, "roadmap");
        var en = Read("en", IsRoadmapKey, "roadmap");
        var keys = pl.Keys.Concat(en.Keys).Where(IsRoadmapKey).Distinct().ToArray();
        Assert.NotEmpty(keys);
        foreach (var key in keys)
        {
            Assert.True(pl.TryGetValue(key, out var polish), $"Missing Polish: {key}");
            Assert.True(en.TryGetValue(key, out var english), $"Missing English: {key}");
            Assert.False(string.IsNullOrWhiteSpace(polish), key);
            Assert.False(string.IsNullOrWhiteSpace(english), key);
            Assert.Equal(Placeholders(polish!), Placeholders(english!));
        }
    }

    private static bool IsRoadmapKey(string key) =>
        key.StartsWith("UI.CommunityChat.", StringComparison.Ordinal) ||
        key.StartsWith("UI.Favorites.", StringComparison.Ordinal) ||
        key.StartsWith("UI.Storage.", StringComparison.Ordinal) ||
        key.StartsWith("UI.UpdatePreview.", StringComparison.Ordinal) ||
        key.StartsWith("Dialogs.UpdateMod.Preview.", StringComparison.Ordinal) ||
        key.StartsWith("Dialogs.BulkUpdate.", StringComparison.Ordinal) ||
        key.StartsWith("Toast.ModUpdateTarget", StringComparison.Ordinal) ||
        key == "Updates.TargetDrift" ||
        key.StartsWith("ModPacks.Wizard.", StringComparison.Ordinal);

}
