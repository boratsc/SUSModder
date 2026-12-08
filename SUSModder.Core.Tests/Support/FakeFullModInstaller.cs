using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Utilities;
using SUSModder.Core.Models;
using SUSModder.Core.Services;

namespace SUSModder.Core.Tests.Support;

internal sealed class FakeFullModInstaller : IFullModInstanceInstaller
{
    public string? LastTargetPath { get; private set; }
    public string? LastPlatform { get; private set; }
    public ModConfiguration? LastModConfig { get; private set; }
    public int InstallCallCount { get; private set; }

    public Task<ModInstallResult> InstallAsync(
        ModConfiguration modConfig,
        string targetInstallPath,
        string platform,
        IProgressReporter progress,
        IDiagnosticsOutput log,
        ModManagerUserCallbacks userCallbacks,
        Action<string>? onSpeedUpdate = null)
    {
        LastTargetPath = targetInstallPath;
        LastPlatform = platform;
        LastModConfig = modConfig;
        InstallCallCount++;
        Directory.CreateDirectory(targetInstallPath);
        File.WriteAllText(Path.Combine(targetInstallPath, "Among Us.exe"), string.Empty);
        return Task.FromResult(ModInstallResult.Succeeded());
    }
}
