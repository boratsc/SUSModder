using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>FirstRun-06: splash z tekstem postępu od razu po starcie, po załadowaniu znika i zostaje okno główne z listą modów.</summary>
[Trait("Area", "FirstRun")]
public class SplashTests
{
    [Fact]
    public void Splash_ShowsProgress_ThenMainWindowWithMods()
    {
        using var session = new AppSession("splash");
        Window? Splash() => session.TopLevelWindows().FirstOrDefault(w => w.ClassName == "SplashWindow");

        var splash = Retry.WhileNull(Splash, TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(100), ignoreException: true).Result;
        Assert.True(splash != null, $"no splash window after start\n{session.DumpAll()}");
        var progress = Retry.WhileNull(() => splash!.FindFirstDescendant(cf => cf.ByAutomationId("LoadingText"))?.Name is { Length: > 0 } t ? t : null,
            TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(100), ignoreException: true).Result;
        session.Artifact("uia-splash.txt", AppSession.DumpTree(splash!));
        Assert.False(string.IsNullOrWhiteSpace(progress), "splash has no progress text (see uia-splash.txt)");

        var main = session.CompleteFirstRun();
        ModFlows.Row(session, main);
        var gone = Retry.WhileFalse(() => Splash() == null, TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(500), ignoreException: true).Result;
        Assert.True(gone, $"splash still open next to the main window\n{session.DumpAll()}");
    }
}
