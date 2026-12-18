using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// N-Update-1: uszkodzona paczka aktualizacji moda (archiwum nowej wersji z CDN) -> informacja o błędzie, a stara wersja
/// zostaje nienaruszona (te same pliki BepInEx/plugins, ta sama wersja w mapie instalacji).
/// </summary>
[Trait("Area", "ModUpdate")]
public class NegativeUpdateTests
{
    [Fact]
    public async Task CorruptedUpdatePackage_OldVersionKept()
    {
        await using var backend = new FaultyBackend();
        using var session = new AppSession("neg-update-corrupt", backend.Environment);
        var (main, instanceDir, olderVersion) = ModUpdateTests.PrepareOlderUnpinnedInstall(session);
        var oldPlugins = ModFlows.PluginsFingerprint(instanceDir);
        var mapPath = Path.Combine(instanceDir, ".susmodder-install.json");

        // Dopiero teraz psujemy pobrania: stara wersja zainstalowała się poprawnie.
        backend.RewriteBytes("corrupt-update", "downloads/mod/", bytes =>
        {
            for (var i = bytes.Length / 3; i < bytes.Length / 3 + 4096 && i < bytes.Length; i++) bytes[i] ^= 0x5A;
            return bytes;
        });
        session.WaitForAny("ModUpdateButton", TimeSpan.FromMinutes(3)).AsButton().Invoke();
        Retry.WhileNull(() => session.FindAllAny("ConfirmButton").FirstOrDefault(), TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(500), ignoreException: true)
            .Result?.AsButton().Invoke();

        ModFlows.ExpectErrorFeedback(session, main, TimeSpan.FromMinutes(5), "uia-feedback.txt");
        Assert.True(backend.Hits.GetValueOrDefault("corrupt-update") > 0, "the update download did not go through the fault proxy");
        Thread.Sleep(TimeSpan.FromSeconds(5));
        Assert.True(Directory.Exists(instanceDir), "the old instance disappeared after the failed update");
        Assert.Equal(oldPlugins, ModFlows.PluginsFingerprint(instanceDir));
        Assert.Contains($"\"{olderVersion}\"", File.ReadAllText(mapPath));
    }
}
