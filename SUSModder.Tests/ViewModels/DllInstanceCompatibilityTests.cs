using System.Collections.Generic;
using SUSModder.Core.Configuration;
using SUSModder.Core.Models;
using SUSModder.ViewModels;
using Xunit;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// SUS-61: an instance on an older main-mod version (TOU Mira 1.6.2) takes the DLL status
/// from that version's matrix, not from the current version (1.7.9-beta2).
/// </summary>
public class DllInstanceCompatibilityTests
{
    private const int Mce = 21;
    private static CompatibilityInfo Info(string code) => new() { StatusCode = code };

    [Fact]
    public void VersionMatrixWinsOverCurrentVersionStatus()
    {
        var current = Info("NT");
        var v162 = new Dictionary<int, CompatibilityInfo> { [Mce] = Info("W") };

        Assert.Equal("W", MainWindowViewModel.ChooseInstanceCompatibility(current, v162, Mce)?.StatusCode);
    }

    [Fact]
    public void DllMissingInVersionMatrixIsUnknown()
    {
        var v162 = new Dictionary<int, CompatibilityInfo> { [5] = Info("F") };

        Assert.Null(MainWindowViewModel.ChooseInstanceCompatibility(Info("W"), v162, Mce));
    }

    [Fact]
    public void NoVersionDataKeepsPerModStatus()
    {
        var current = Info("W");

        Assert.Same(current, MainWindowViewModel.ChooseInstanceCompatibility(current, new Dictionary<int, CompatibilityInfo>(), Mce));
        Assert.Same(current, MainWindowViewModel.ChooseInstanceCompatibility(current, null, Mce));
    }

    [Fact]
    public void SelectionDialogUsesInstalledMainModVersion()
    {
        var target = new ModConfiguration { ModVersion = "1.7.9-beta2" };
        var installed = new InstallationMap { FullMod = new FullModInstallation { ModVersion = "1.6.2" } };

        Assert.Equal("1.6.2", DllModSelectionViewModel.TargetFullModVersion(installed, target));
        Assert.Equal("1.7.9-beta2", DllModSelectionViewModel.TargetFullModVersion(null, target));
        Assert.Equal("1.7.9-beta2", DllModSelectionViewModel.TargetFullModVersion(new InstallationMap(), target));
    }
}
