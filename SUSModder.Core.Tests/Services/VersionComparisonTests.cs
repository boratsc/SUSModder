using SUSModder.Core.Services;
using Xunit;

namespace SUSModder.Core.Tests.Services;

public class VersionComparisonTests
{
    [Theory]
    [InlineData("1.6.4", "1.6.3b", true)]
    [InlineData("1.6.3b", "1.6.4", false)]
    [InlineData("1.6.3", "1.6.3b", false)]
    [InlineData("1.6.3c", "1.6.3b", false)]
    [InlineData("1.6.4", "v1.6.3B2+build", true)]
    [InlineData("1.6.4", " 1.6.3rc1 ", true)]
    [InlineData("1.6.4", "1.6.3beta-rc", true)]
    [InlineData("1.6.3b", "1.6.3", false)]
    [InlineData("1.6.3b-rc", "1.6.3", false)]
    [InlineData("1.2.0", "1.2", false)]
    [InlineData("1.2", "1.2.0.0", false)]
    [InlineData("1.10-beta", "1.9-beta", true)]
    [InlineData("V1.2.0", "v1.2.0-beta", true)]
    [InlineData("1.2.0-beta", "1.2.0", false)]
    [InlineData("1.2.0.1", "1.2.0", true)]
    [InlineData("1.2.0-rc.10", "1.2.0-rc.9", true)]
    [InlineData("1.2.0-beta.1", "1.2.0-beta", true)]
    [InlineData("1.2.0-beta", "1.2.0-beta.1", false)]
    [InlineData("1.2.0-beta", "1.2.0-1", true)]
    [InlineData("3", "2", true)]
    [InlineData("unknown", "2", false)]
    [InlineData("1.2.0-BETA", "1.2.0-beta", false)]
    [InlineData("1.2.0+build.2", "1.2.0+build.1", false)]
    [InlineData("999999999999999999999.0", "999999999999999999998.0", true)]
    [InlineData(" 1.2.1 ", " 1.2 ", true)]
    [InlineData("", "1.2", false)]
    [InlineData("1.2", " ", false)]
    [InlineData("unknown", "1.2", false)]
    [InlineData("1.2", "unknown", false)]
    [InlineData("vv1.2", "1.1", false)]
    [InlineData("1.2.bad", "1.1", false)]
    [InlineData("1.2-", "1.1", false)]
    [InlineData("1.2+", "1.1", false)]
    [InlineData("1.2-beta..1", "1.1", false)]
    public void BothServicesUseSameOrdering(string candidate, string baseline, bool expected)
    {
        using var changelog = new ChangelogService();
        Assert.Equal(expected, ConfigService.IsNewerVersion(candidate, baseline));
        Assert.Equal(expected, changelog.IsNewerVersion(candidate, baseline));
    }
}
