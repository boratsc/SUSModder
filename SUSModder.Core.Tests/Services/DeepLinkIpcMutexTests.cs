using System.Runtime.Versioning;
using SUSModder.Core.Services;

namespace SUSModder.Core.Tests.Services;

/// <summary>SUS-68: nowa instancja po restarcie czeka na mutex trzymany jeszcze przez zamykającą się instancję.</summary>
[SupportedOSPlatform("windows")]
public sealed class DeepLinkIpcMutexTests
{
    [Fact]
    public void TryAcquire_WithWait_TakesMutexReleasedByPreviousInstance()
    {
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        // Mutex ma powinowactwo do wątku: zwalnia ten, który go zajął.
        var owner = new Thread(() =>
        {
            var m = DeepLinkIpc.TryAcquirePrimaryInstanceMutex();
            held.Set();
            release.Wait(TimeSpan.FromSeconds(10));
            m?.ReleaseMutex();
            m?.Dispose();
        });
        owner.Start();
        Assert.True(held.Wait(TimeSpan.FromSeconds(5)));

        try
        {
            Assert.Null(DeepLinkIpc.TryAcquirePrimaryInstanceMutex());

            var releaser = Task.Run(async () => { await Task.Delay(300); release.Set(); });
            using var acquired = DeepLinkIpc.TryAcquirePrimaryInstanceMutex(TimeSpan.FromSeconds(5));
            releaser.Wait();

            Assert.NotNull(acquired);
            acquired!.ReleaseMutex();
        }
        finally
        {
            release.Set();
            owner.Join();
        }
    }
}
