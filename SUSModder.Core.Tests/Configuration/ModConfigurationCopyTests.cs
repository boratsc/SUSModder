using SUSModder.Core.Configuration;
using SUSModder.Core.Models;

namespace SUSModder.Core.Tests.Configuration;

public class ModConfigurationCopyTests
{
    [Fact]
    public void Copy_ReleaseListIsIndependentFromOriginal()
    {
        var original = new ModConfiguration
        {
            AvailableReleases = new List<ModRelease> { new() { ReleaseId = "r1", Version = "1.0" } }
        };

        var copy = original.Copy();
        copy.AvailableReleases.Clear();

        Assert.Single(original.AvailableReleases);
        Assert.Empty(copy.AvailableReleases);
    }
}
