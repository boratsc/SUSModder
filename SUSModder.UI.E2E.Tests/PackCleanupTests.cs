namespace SUSModder.UI.E2E.Tests;

/// <summary>Jawne sprzątanie zestawów testowych (SUSMODDER_UI_E2E_CLEANUP_PACKS=1), np. po przekroczeniu limitu 10 aktywnych.</summary>
[Trait("Area", "Modpacks")]
public class PackCleanupTests
{
    [Fact]
    public void DeleteSharedTestPacks()
    {
        if (Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_CLEANUP_PACKS") != "1")
            Assert.Skip("deletes shared test packs on production: set SUSMODDER_UI_E2E_CLEANUP_PACKS=1");
        PackFixtures.CleanupSharedTestPacks();
    }
}
