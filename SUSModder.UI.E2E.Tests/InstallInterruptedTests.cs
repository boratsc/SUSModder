using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Install-04: sieć pada przed pobraniem moda -> aplikacja pyta o ponowienie albo pokazuje panel porażki,
/// w katalogu modów nie zostaje instancja; po powrocie sieci ponowienie kończy instalację sukcesem.
/// Sieć odcina TestProxy (aplikacja chodzi przez nie od startu), katalog ładuje się jeszcze z działającą siecią.
/// </summary>
[Trait("Area", "Install")]
public class InstallInterruptedTests
{
    [Fact]
    public void NetworkDropDuringInstall_LeavesNoInstance_RetrySucceeds()
    {
        using var proxy = new TestProxy();
        using var session = new AppSession("install-interrupted", proxy.Environment);
        var main = session.CompleteFirstRun();
        var row = ModFlows.Row(session, main);
        Assert.True(proxy.Tunnels > 0, "the app did not use HTTPS_PROXY, the scenario cannot cut its network");

        proxy.Failing = true;
        row.FindFirstDescendant(cf => cf.ByAutomationId("RowInstallButton"))!.AsButton().Invoke();

        // Dwie poprawne reakcje: pytanie "Spróbować ponownie?" (inline dialog okna głównego) albo panel porażki z "Ponów".
        var reaction = Retry.WhileNull(() =>
                session.FindAllAny("InlineDialogPrimaryButton").FirstOrDefault() ?? session.FindAllAny("PostInstallRetryButton").FirstOrDefault(),
            TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        session.Artifact("uia-after-failure.txt", session.DumpAll());
        Assert.True(reaction != null, $"no retry prompt or failure panel after the network drop (rejected {proxy.Rejected}; see uia-after-failure.txt)");
        Assert.True(ModFlows.FindInstance(session.ModsRoot) == null, "a mod instance was left behind after the failed download");

        proxy.Failing = false;
        reaction!.AsButton().Invoke();
        ModFlows.ExpectInstallSuccess(session, main, "uia-after-retry.txt");
        Assert.NotNull(ModFlows.FindInstance(session.ModsRoot));
    }
}
