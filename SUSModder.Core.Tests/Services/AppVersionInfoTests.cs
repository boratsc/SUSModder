using SUSModder.Core.Services;

namespace SUSModder.Core.Tests.Services;

public class AppVersionInfoTests
{
    [Fact]
    public void GetAppVersion_MatchesConfigService() =>
        Assert.Equal(new ConfigService().GetAppVersion(), AppVersionInfo.GetAppVersion());
}
