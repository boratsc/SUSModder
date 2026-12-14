using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
using SUSModder.Core.Configuration;
using SUSModder.Core.Services;
using Xunit;

namespace SUSModder.Core.Tests.Services;

/// <summary>SUS-72 (kompatybilność DLL): DllReleaseResolver na atrapie klienta API (bez sieci).</summary>
public class DllReleaseResolverEdgeTests
{
    private static (DllReleaseResolver Resolver, Mock<ISUSModderApiClient> Api) Create(SusModderApiResult<DllResolveDto> result)
    {
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(a => a.ResolveDllReleaseAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string?>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);
        return (new DllReleaseResolver(api.Object), api);
    }

    private static ModConfiguration Dll(int id = 8) => new() { Id = id, ModName = "AUnlocker", ModType = "dll", ModVersion = "1.3.2" };

    [Fact]
    public async Task NullMod_Throws()
    {
        var (resolver, _) = Create(new SusModderApiResult<DllResolveDto> { StatusCode = 200 });
        await Assert.ThrowsAsync<ArgumentNullException>(() => resolver.ResolveAsync(null!, null, "steam", null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PassesAllArgumentsToApi()
    {
        var (resolver, api) = Create(new SusModderApiResult<DllResolveDto> { StatusCode = 200, Data = new DllResolveDto { Version = "1.3.0" } });

        await resolver.ResolveAsync(Dll(8), "2026.3.25", "epic", "1.2.0", TestContext.Current.CancellationToken);

        api.Verify(a => a.ResolveDllReleaseAsync(8, "2026.3.25", "epic", "1.2.0", It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public async Task MatchedWithBlankVersion_IsServerUnavailableNotMatched(string? version)
    {
        var (resolver, _) = Create(new SusModderApiResult<DllResolveDto> { StatusCode = 200, Data = new DllResolveDto { Version = version! } });

        var result = await resolver.ResolveAsync(Dll(), null, "steam", null, TestContext.Current.CancellationToken);

        Assert.Equal(DllResolutionKind.ServerUnavailable, result.Kind);
        Assert.Null(result.PinnedConfig);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(404)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task NonSuccessStatus_IsServerUnavailable(int status)
    {
        var (resolver, _) = Create(new SusModderApiResult<DllResolveDto> { StatusCode = status, Data = new DllResolveDto { Version = "9.9" } });

        var result = await resolver.ResolveAsync(Dll(), null, "steam", null, TestContext.Current.CancellationToken);

        Assert.Equal(DllResolutionKind.ServerUnavailable, result.Kind);
        Assert.Null(result.Version);
    }

    [Fact]
    public async Task NotModified304_IsNotTreatedAsMatch()
    {
        // 304 nie jest IsSuccess: resolver nie wysyła ETag, więc to stan nieoczekiwany i ma być bezpieczny.
        var (resolver, _) = Create(new SusModderApiResult<DllResolveDto> { StatusCode = 304 });

        var result = await resolver.ResolveAsync(Dll(), null, "steam", null, TestContext.Current.CancellationToken);

        Assert.Equal(DllResolutionKind.ServerUnavailable, result.Kind);
    }

    [Fact]
    public async Task NullData_CarriesReasonAndRelationAndNeverPins()
    {
        var (resolver, _) = Create(new SusModderApiResult<DllResolveDto>
        {
            StatusCode = 200,
            Meta = new SusModderApiMeta { Reason = "no_compatible_release", Relation = "none" }
        });

        var result = await resolver.ResolveAsync(Dll(), "2026.3.25", "steam", "1.0", TestContext.Current.CancellationToken);

        Assert.Equal(DllResolutionKind.NoCompatibleRelease, result.Kind);
        Assert.Equal("no_compatible_release", result.Reason);
        Assert.Equal("none", result.Relation);
        Assert.Null(result.PinnedConfig);
        Assert.Null(result.Version);
    }

    [Fact]
    public async Task Matched_IsCurrentFlagAndPinDoNotMutateCatalogMod()
    {
        var (resolver, _) = Create(new SusModderApiResult<DllResolveDto> { StatusCode = 200, Data = new DllResolveDto { Version = "1.3.0", IsCurrent = true } });
        var mod = Dll();

        var result = await resolver.ResolveAsync(mod, null, "steam", "1.3.0", TestContext.Current.CancellationToken);

        Assert.Equal(DllResolutionKind.Matched, result.Kind);
        Assert.True(result.IsCurrent);
        Assert.Equal("1.3.0", result.Version);
        Assert.Equal("1.3.0", result.PinnedConfig!.ModVersion);
        Assert.NotSame(mod, result.PinnedConfig);
        Assert.Equal("1.3.2", mod.ModVersion);
    }

    [Fact]
    public async Task ApiThrowing_IsServerUnavailable_ButCallerCancellationPropagates()
    {
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(a => a.ResolveDllReleaseAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string?>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));
        var resolver = new DllReleaseResolver(api.Object);

        var result = await resolver.ResolveAsync(Dll(), null, "steam", null, TestContext.Current.CancellationToken);
        Assert.Equal(DllResolutionKind.ServerUnavailable, result.Kind);

        // OperationCanceledException bez zgłoszonego anulowania (np. timeout HttpClient) to niedostępność serwera, nie anulowanie.
        api.Setup(a => a.ResolveDllReleaseAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<string?>(),
                It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TaskCanceledException("timeout"));
        var timeout = await resolver.ResolveAsync(Dll(), null, "steam", null, TestContext.Current.CancellationToken);
        Assert.Equal(DllResolutionKind.ServerUnavailable, timeout.Kind);
    }
}
