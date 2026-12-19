using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>FirstRun-12: druga kopia exe bez argumentów oddaje się pierwszej i przywraca jej okno.</summary>
[Trait("Area", "FirstRun")]
public class SingleInstanceTests
{
    [Fact]
    public void SecondInstance_RestoresMinimizedWindow_AndExits()
    {
        using var session = new AppSession("single-instance");
        var main = session.CompleteFirstRun();
        var handle = main.Properties.NativeWindowHandle.Value;
        Native.ShowWindow(handle, Native.SW_MINIMIZE);
        Assert.True(Retry.WhileFalse(() => Native.IsIconic(handle), TimeSpan.FromSeconds(10)).Result, "main window did not minimize");

        using var second = session.StartSecondInstance("");
        Assert.True(second.WaitForExit(TimeSpan.FromSeconds(30)), "second instance did not exit");
        Assert.False(session.App.HasExited, "first instance exited");

        var restored = Retry.WhileFalse(() => !Native.IsIconic(handle), TimeSpan.FromSeconds(15), TimeSpan.FromMilliseconds(250)).Result;
        session.Artifact("uia-after-second-instance.txt", session.DumpAll());
        Assert.True(restored, "main window stayed minimized after the second start");
    }
}
