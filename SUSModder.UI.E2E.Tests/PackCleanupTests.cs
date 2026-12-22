namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Jawne sprzątanie zestawów testowych (SUSMODDER_UI_E2E_CLEANUP_PACKS=1), np. po przekroczeniu limitu 10 aktywnych.
/// SUSMODDER_UI_E2E_CLEANUP_CODE zawęża je do jednego zestawu (np. osieroconego po przerwanym teście).
/// </summary>
[Trait("Area", "Modpacks")]
public class PackCleanupTests
{
    [Fact]
    public void DeleteSharedTestPacks()
    {
        if (Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_CLEANUP_PACKS") != "1")
            Assert.Skip("deletes shared test packs on production: set SUSMODDER_UI_E2E_CLEANUP_PACKS=1");
        PackFixtures.CleanupSharedTestPacks(Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_CLEANUP_CODE") is { Length: > 0 } code ? code : null);
    }
}
