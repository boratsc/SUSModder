using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
using SUSModder.Core.Configuration;
using SUSModder.Core.Models;
using SUSModder.Core.Services;

namespace SUSModder.Core.Tests.Services;

/// <summary>SUS-72 (D): wybór wersji i porównania w badge UPDATE oraz blokada aktualizacji przez dodatki DLL.</summary>
public class ModInstanceUpdateCheckerEdgeTests
{
    private static bool Update(string installed, string catalog, bool auto = true, string? pin = null) =>
        ModInstanceUpdateChecker.HasCatalogUpdate(
            new ModInstance { FullModVersion = installed, AutoUpdateEnabled = auto, PinnedVersion = pin },
            new ModConfiguration { Id = 5, ModVersion = catalog });

    [Theory]
    [InlineData("5.9.0", "5.10.0", true)]   // porównanie numeryczne, nie leksykalne
    [InlineData("5.10.0", "5.9.0", false)]
    [InlineData("v5.5.0", "5.5.0", false)]
    [InlineData("5.5.0", "v5.5.1", true)]
    [InlineData("5.5.0-beta.1", "5.5.0", true)]  // stabilne wydanie jest nowsze niż jego prerelease
    [InlineData("5.5.0", "5.5.0-beta.1", false)] // prerelease nigdy nie jest aktualizacją stabilnej
    [InlineData("5.5", "5.5.0", false)]
    [InlineData("5.5.0", "5.5.0.1", true)]
    [InlineData("5.5.0", "latest", false)]       // nieparsowalna wersja katalogu nie wywołuje aktualizacji
    [InlineData("zepsuta", "5.5.0", false)]      // nieparsowalna wersja lokalna: bez fałszywego alarmu
    public void CatalogVersionComparison_CoversOrderingAndGarbage(string installed, string catalog, bool expected) =>
        Assert.Equal(expected, Update(installed, catalog));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyCatalogVersion_NeverOffersUpdate(string? catalogVersion) =>
        Assert.False(ModInstanceUpdateChecker.HasCatalogUpdate(
            new ModInstance { FullModVersion = "1.0.0" }, new ModConfiguration { ModVersion = catalogVersion! }));

    [Fact]
    public void MissingCatalogEntry_NeverOffersUpdate() =>
        Assert.False(ModInstanceUpdateChecker.HasCatalogUpdate(new ModInstance { FullModVersion = "1.0.0" }, null));

    [Fact]
    public void PinIsHonoredOnlyWhileAutoUpdateIsOffAndVersionStillMatchesPin()
    {
        Assert.False(Update("5.4.0", "5.5.0", auto: false, pin: "5.4.0"));
        Assert.False(Update("5.4.0", "5.5.0", auto: false, pin: "5.4.0".ToUpperInvariant()));
        // Przypięcie nie działa, gdy auto-aktualizacja jest włączona.
        Assert.True(Update("5.4.0", "5.5.0", auto: true, pin: "5.4.0"));
        // Zainstalowana wersja różni się od przypiętej (np. ręczna zmiana wersji): przypięcie już nic nie chroni.
        Assert.True(Update("5.3.0", "5.5.0", auto: false, pin: "5.4.0"));
        // Brak przypięcia przy wyłączonej auto-aktualizacji: nadal pokazujemy dostępną aktualizację.
        Assert.True(Update("5.4.0", "5.5.0", auto: false, pin: null));
        Assert.True(Update("5.4.0", "5.5.0", auto: false, pin: "  "));
    }

    [Fact]
    public void BetaCatalogEntryWithoutValidStableRelease_NeverOffersUpdate()
    {
        var beta = new ModConfiguration { Id = 5, ModVersion = "9.0.0-beta", IsBeta = true, LatestStableVersion = "8.0.0" };

        Assert.False(ModInstanceUpdateChecker.HasCatalogUpdate(new ModInstance { FullModVersion = "1.0.0" }, beta));
    }

    [Theory]
    [InlineData("../8.0.0")]
    [InlineData("latest")]
    [InlineData("8.0.0?x=1")]
    public void BetaCatalogEntryWithSuspiciousStableVersion_IsIgnored(string stable)
    {
        var beta = new ModConfiguration
        {
            Id = 5, ModVersion = "9.0.0-beta", IsBeta = true, LatestStableVersion = stable,
            AvailableReleases = [new ModRelease { Version = stable, AmongVersion = "2026.1" }]
        };

        Assert.False(ModInstanceUpdateChecker.HasCatalogUpdate(new ModInstance { FullModVersion = "1.0.0" }, beta));
    }

    [Theory]
    [InlineData("0.9.0", true)]
    [InlineData("8.0.0", false)]
    public void BetaCatalogEntryWithValidStableRelease_ComparesAgainstTheStableVersion(string installed, bool expected)
    {
        var beta = new ModConfiguration
        {
            Id = 5, ModVersion = "9.0.0-beta", IsBeta = true, LatestStableVersion = "8.0.0",
            AvailableReleases = [new ModRelease { Version = "8.0.0", AmongVersion = "2026.1" }]
        };

        Assert.Equal(expected, ModInstanceUpdateChecker.HasCatalogUpdate(new ModInstance { FullModVersion = installed }, beta));
    }

    [Fact]
    public void BetaCatalogEntryWhoseStableReleaseIsAlsoBeta_IsIgnored()
    {
        var beta = new ModConfiguration
        {
            Id = 5, ModVersion = "9.0.0-beta", IsBeta = true, LatestStableVersion = "8.0.0",
            AvailableReleases = [new ModRelease { Version = "8.0.0", AmongVersion = "2026.1", IsBeta = true }]
        };

        Assert.False(ModInstanceUpdateChecker.HasCatalogUpdate(new ModInstance { FullModVersion = "1.0.0" }, beta));
    }

    // ---------- blokada aktualizacji przez DLL ----------

    private static (DllReleaseResolver Resolver, Mock<ISUSModderApiClient> Api) Resolver(Func<int, int> statusFor)
    {
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(a => a.ResolveDllReleaseAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((int id, string? _, string _, string? _, string? _, CancellationToken _) =>
                new SusModderApiResult<DllResolveDto> { StatusCode = statusFor(id), Data = null });
        return (new DllReleaseResolver(api.Object), api);
    }

    private static readonly ModConfiguration Mira = new() { Id = 13, ModVersion = "1.7.3", AmongVersion = "2026.8.18" };

    [Fact]
    public async Task Blocked_WhenAnyDllHasNoReleaseButOnlyChecksUntilFirstBlocker()
    {
        var (resolver, api) = Resolver(_ => 200); // 200 bez danych = brak zgodnego wydania
        var catalog = new List<ModConfiguration> { Mira, new() { Id = 21, ModType = "dll" }, new() { Id = 22, ModType = "dll" } };

        var blocked = await ModInstanceUpdateChecker.IsUpdateBlockedByDllsAsync(
            new ModInstance { Platform = "steam" }, Mira,
            [new ModInstanceDll { DllModId = 21, DllVersion = "1" }, new ModInstanceDll { DllModId = 22, DllVersion = "1" }],
            catalog, resolver, ct: TestContext.Current.CancellationToken);

        Assert.True(blocked);
        api.Verify(a => a.ResolveDllReleaseAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task NotBlocked_WhenTargetHasNoGameVersionOrDllIsMissingFromCatalog()
    {
        var (resolver, api) = Resolver(_ => 200);
        var noAmong = new ModConfiguration { Id = 13, ModVersion = "1.7.3", AmongVersion = "" };
        var dlls = new[] { new ModInstanceDll { DllModId = 21, DllVersion = "1" } };

        Assert.False(await ModInstanceUpdateChecker.IsUpdateBlockedByDllsAsync(
            new ModInstance { Platform = "steam" }, noAmong, dlls, [noAmong, new() { Id = 21 }], resolver, ct: TestContext.Current.CancellationToken));
        Assert.False(await ModInstanceUpdateChecker.IsUpdateBlockedByDllsAsync(
            new ModInstance { Platform = "steam" }, null, dlls, [], resolver, ct: TestContext.Current.CancellationToken));
        Assert.False(await ModInstanceUpdateChecker.IsUpdateBlockedByDllsAsync(
            new ModInstance { Platform = "steam" }, Mira, dlls, [Mira], resolver, ct: TestContext.Current.CancellationToken));

        api.Verify(a => a.ResolveDllReleaseAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ExplicitPlatformOverridesInstancePlatform_AndNoDllsMeansNotBlocked()
    {
        var (resolver, api) = Resolver(_ => 200);
        var catalog = new List<ModConfiguration> { Mira, new() { Id = 21, ModType = "dll" } };

        await ModInstanceUpdateChecker.IsUpdateBlockedByDllsAsync(
            new ModInstance { Platform = "steam" }, Mira, [new ModInstanceDll { DllModId = 21, DllVersion = "1" }],
            catalog, resolver, platform: "epic", ct: TestContext.Current.CancellationToken);
        var none = await ModInstanceUpdateChecker.IsUpdateBlockedByDllsAsync(
            new ModInstance { Platform = "steam" }, Mira, [], catalog, resolver, ct: TestContext.Current.CancellationToken);

        api.Verify(a => a.ResolveDllReleaseAsync(21, "2026.8.18", "epic", "1", null, It.IsAny<CancellationToken>()), Times.Once);
        Assert.False(none);
    }
}
