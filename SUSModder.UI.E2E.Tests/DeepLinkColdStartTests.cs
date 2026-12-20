using FlaUI.Core.AutomationElements;
using FlaUI.Core.Tools;

namespace SUSModder.UI.E2E.Tests;

/// <summary>FirstRun-13: aplikacja uruchomiona z susmodder://pack/KOD (pierwszy start) -> po konfiguracji podgląd tego zestawu.</summary>
[Trait("Area", "FirstRun")]
public class DeepLinkColdStartTests
{
    [Fact]
    public void ColdStartWithPackLink_OpensPreviewAfterFirstRun()
    {
        var code = PackFixtures.Code(PackVariant.Current);
        using var session = new AppSession("deeplink-cold", arguments: $"susmodder://pack/{code}");
        session.CompleteFirstRun();

        var preview = Retry.WhileNull(() => session.FindAllAny("PackPreviewInstallButton").FirstOrDefault(),
            TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(1), ignoreException: true).Result;
        var dump = session.Artifact("uia-deeplink-cold.txt", session.DumpAll());
        Assert.True(preview != null, $"no pack preview after a cold start with the pack link (see {dump})");
        Assert.Contains(PackFixtures.Specs[PackVariant.Current].Name, File.ReadAllText(dump));
    }
}
