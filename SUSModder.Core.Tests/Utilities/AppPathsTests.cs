using System;
using System.IO;
using SUSModder.Core.Utilities;
using SUSModder.Core.Services;
using Xunit;

namespace SUSModder.Core.Tests.Utilities;

/// <summary>Testy charakteryzujące: AppPaths zwraca dokładnie to, co dawne ręczne Path.Combine.</summary>
public class AppPathsTests
{
    private static string Special(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

    [Fact]
    public void Roaming_MatchesLegacyManualCombine()
    {
        Assert.Equal(Path.Combine(Special(Environment.SpecialFolder.ApplicationData), "SUSModder"), AppPaths.Roaming());
        Assert.Equal(
            Path.Combine(Special(Environment.SpecialFolder.ApplicationData), "SUSModder", "logs", "susmodder.log"),
            AppPaths.Roaming("logs", "susmodder.log"));
    }

    [Fact]
    public void Local_MatchesLegacyManualCombine()
    {
        Assert.Equal(
            Path.Combine(Special(Environment.SpecialFolder.LocalApplicationData), "SUSModder", "x.json"),
            AppPaths.Local("x.json"));
    }

    [Fact]
    public void AmongUsData_MatchesLegacyLocalLowCombine()
    {
        var profile = Special(Environment.SpecialFolder.UserProfile);
        Assert.Equal(Path.Combine(profile, @"AppData\LocalLow\Innersloth\Among Us"), AppPaths.AmongUsData());
        Assert.Equal(
            Path.Combine(profile, @"AppData\LocalLow\Innersloth\Among Us", "settings.amogus_TOU"),
            AppPaths.AmongUsData("settings.amogus_TOU"));
    }

    [Fact]
    public void TouGlobalSettingsPath_MatchesLegacy()
    {
        Assert.Equal(
            Path.Combine(Special(Environment.SpecialFolder.UserProfile), @"AppData\LocalLow\Innersloth\Among Us", ModInstanceTouConfigService.DefaultConfigName),
            ModInstanceTouConfigService.GetGlobalTouSettingsPath());
    }

    [Fact]
    public void LogsDirectory_StaysLowercaseUnderRoaming()
    {
        Assert.Equal(
            Path.Combine(Special(Environment.SpecialFolder.ApplicationData), "SUSModder", "logs"),
            AppPaths.Roaming("logs"));
    }

    [Fact]
    public void BaseFolder_WithDataRoot_RedirectsRoamingAndLocal()
    {
        var root = Path.Combine(Path.GetTempPath(), "e2e-data");
        Assert.Equal(Path.Combine(root, "Roaming"), AppPaths.BaseFolder(Environment.SpecialFolder.ApplicationData, root));
        Assert.Equal(Path.Combine(root, "Local"), AppPaths.BaseFolder(Environment.SpecialFolder.LocalApplicationData, root));
    }

    [Fact]
    public void BaseFolder_WithoutDataRoot_UsesUserProfile()
    {
        Assert.Equal(Special(Environment.SpecialFolder.ApplicationData), AppPaths.BaseFolder(Environment.SpecialFolder.ApplicationData, " "));
    }
}
