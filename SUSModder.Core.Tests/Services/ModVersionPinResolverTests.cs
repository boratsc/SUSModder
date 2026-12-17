using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Services;

public class ModVersionPinResolverTests
{
    [Fact]
    public async Task CurrentAndLatestUseCatalogPair()
    {
        var mod = new ModConfiguration { Id = 13, ModVersion = "2", AmongVersion = "2026.9.29" };
        var resolver = new ModVersionPinResolver(new RecordingDiagnosticsOutput());
        var current = await resolver.ResolveAsync(mod, "2", ModVersionPinResolver.AmongVersionSourceMode.NormalizeForInstall, TestContext.Current.CancellationToken);
        var latest = await resolver.ResolveAsync(mod, "latest", ModVersionPinResolver.AmongVersionSourceMode.NormalizeForInstall, TestContext.Current.CancellationToken);
        Assert.Equal("2026-9-29", current.Config!.AmongVersion);
        Assert.Equal("2026.9.29", latest.Config!.AmongVersion);
        Assert.Equal("2026.9.29", mod.AmongVersion);
    }

    [Fact]
    public async Task ReleaseIsResolvedBeforeHistory()
    {
        var api = new Mock<ISUSModderApiClient>();
        var log = new RecordingDiagnosticsOutput();
        var resolver = new ModVersionPinResolver(log, new ModVersionService(log, api.Object));
        var mod = new ModConfiguration { Id = 13, ModVersion = "2", AmongVersion = "2026-9-29", AvailableReleases = [new ModRelease { Version = "1", AmongVersion = "2025.11.18" }] };
        var result = await resolver.ResolveAsync(mod, "1", ModVersionPinResolver.AmongVersionSourceMode.NormalizeForInstall, TestContext.Current.CancellationToken);
        Assert.Equal("2025-11-18", result.Config!.AmongVersion);
        api.Verify(x => x.GetCatalogVersionsAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task MissingReleaseUsesHistory()
    {
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(x => x.GetCatalogVersionsAsync(130783912, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogVersionsDto> { StatusCode = 200, Data = new CatalogVersionsDto { Versions = [new CatalogVersionEntryDto { Version = "1", AmongVersion = "2025.11.18" }] } });
        var log = new RecordingDiagnosticsOutput();
        var resolver = new ModVersionPinResolver(log, new ModVersionService(log, api.Object));
        var result = await resolver.ResolveAsync(new ModConfiguration { Id = 130783912, ModVersion = "2" }, "1", ModVersionPinResolver.AmongVersionSourceMode.NormalizeForInstall, TestContext.Current.CancellationToken);
        Assert.Equal("2025-11-18", result.Config!.AmongVersion);
        api.Verify(x => x.GetCatalogVersionsAsync(130783912, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AmbiguousCatalogFailsClosed()
    {
        var mod = new ModConfiguration { ModVersion = "1", AmongVersion = "2026-9-29", AvailableReleases = [new ModRelease { Version = "1", AmongVersion = "2025-11-18" }] };
        var result = await new ModVersionPinResolver(new RecordingDiagnosticsOutput()).ResolveAsync(mod, "1", ModVersionPinResolver.AmongVersionSourceMode.NormalizeForInstall, TestContext.Current.CancellationToken);
        Assert.Null(result.Config);
        Assert.Equal("mod_pack_full_mod_among_version_unresolved", result.Error);
    }

    [Theory]
    [InlineData("invalid", false)]
    [InlineData("2025-11-18", true)]
    public async Task StrictChecksEveryNonemptyCandidate(string releaseDate, bool succeeds)
    {
        var mod = new ModConfiguration
        {
            ModVersion = "1", AmongVersion = "2025-11-18",
            AvailableReleases = [new ModRelease { Version = "1", AmongVersion = releaseDate }]
        };
        var result = await new ModVersionPinResolver(new RecordingDiagnosticsOutput()).ResolveAsync(
            mod, "1", ModVersionPinResolver.AmongVersionSourceMode.StrictRawForRepair, TestContext.Current.CancellationToken);
        Assert.Equal(succeeds ? "2025-11-18" : null, result.Config?.AmongVersion);
        Assert.Equal(succeeds ? null : "mod_pack_full_mod_among_version_unresolved", result.Error);
    }

    [Fact]
    public async Task StrictRejectsWhitespaceInsteadOfNormalizing()
    {
        var mod = new ModConfiguration { ModVersion = "1", AmongVersion = " 2025-11-18" };
        var result = await new ModVersionPinResolver(new RecordingDiagnosticsOutput()).ResolveAsync(mod, "1", ModVersionPinResolver.AmongVersionSourceMode.StrictRawForRepair, TestContext.Current.CancellationToken);
        Assert.Null(result.Config);
        Assert.Equal("mod_pack_full_mod_among_version_unresolved", result.Error);
    }
}
