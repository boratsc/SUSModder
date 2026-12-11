using SUSModder.Core.Diagnostics.Launch;
using SUSModder.Core.Tests.Support;
using Xunit;

namespace SUSModder.Core.Tests.Diagnostics.Launch;

public sealed class LaunchContentPathTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BeforeSteamLaunch_WritesAppIdOnlyInContentDirectory(bool nested)
    {
        using var root = new TempDirectory("steam-launch-content");
        var content = nested ? Path.Combine(root.Path, "AmongUs") : root.Path;
        Directory.CreateDirectory(content);
        var method = typeof(SteamLaunchSupervisor).GetMethod("OnBeforeLaunchAsync",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var task = (Task)method.Invoke(new SteamLaunchSupervisor(),
            new object[] { new LaunchContext { InstallPath = root.Path }, CancellationToken.None })!;

        await task;

        Assert.Equal("945360", await File.ReadAllTextAsync(Path.Combine(content, "steam_appid.txt")));
        if (nested)
            Assert.False(File.Exists(Path.Combine(root.Path, "steam_appid.txt")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CollectBepInExDiagnostics_UsesActualContentDirectory(bool nested)
    {
        using var root = new TempDirectory("launch-content");
        var content = nested ? Path.Combine(root.Path, "AmongUs") : root.Path;
        var logs = Path.Combine(content, "BepInEx");
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(logs, "LogOutput.log"), "BepInEx loaded");
        var attempt = new LaunchAttempt { InstallPath = root.Path, StartedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1) };
        var result = new LaunchResult();

        LaunchSupervisor.CollectBepInExDiagnostics(attempt, result);

        Assert.Equal(BepInExLogStatus.Updated, attempt.BepInExLogStatus);
        Assert.DoesNotContain(DiagnosisCode.BepInExLogMissing, result.DiagnosisCodes);
    }
}
