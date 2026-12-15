using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// SUS-72 transza 5: ModVersionService (historia wersji moda dla zmiany wersji, SM-INS-623 i SM-PCK-451).
/// Pamięć podręczna serwisu jest statyczna, więc każdy test używa własnego identyfikatora moda.
/// </summary>
[Collection("Mod pack installation")]
public class ModVersionServiceTests
{
    private static int _nextModId = 910_000;
    private static int NextModId() => Interlocked.Increment(ref _nextModId);

    private static CatalogVersionEntryDto Entry(int id, string version, bool beta = false) => new()
    {
        VersionId = id, Version = version, AmongVersion = "2026.8.18", IsBeta = beta,
        CreatedAt = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), CreatedBy = "autor", Notes = "notatka"
    };

    private static Mock<ISUSModderApiClient> Api(int modId, int status, IReadOnlyList<CatalogVersionEntryDto>? versions)
    {
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(a => a.GetCatalogVersionsAsync(modId, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogVersionsDto>
            {
                StatusCode = status,
                Data = versions == null ? null : new CatalogVersionsDto { Versions = versions.ToList() }
            });
        return api;
    }

    [Fact]
    public async Task GetVersionHistory_MapsCatalogEntriesToHistory()
    {
        var id = NextModId();
        var api = Api(id, 200, [Entry(1, "1.0.0"), Entry(2, "2.0.0-beta1", beta: true)]);
        var service = new ModVersionService(new RecordingDiagnosticsOutput(), api.Object);

        var history = await service.GetVersionHistoryAsync(id);

        Assert.Equal(["1.0.0", "2.0.0-beta1"], history.Select(h => h.ModVersion));
        Assert.All(history, h => Assert.Equal(id, h.ModId));
        Assert.Equal([false, true], history.Select(h => h.IsBeta));
        Assert.Equal("2026.8.18", history[0].AmongVersion);
        Assert.Equal("autor", history[0].CreatedBy);
        Assert.Equal("notatka", history[0].Notes);
    }

    [Fact]
    public async Task GetVersionHistory_SecondCallUsesCache()
    {
        var id = NextModId();
        var api = Api(id, 200, [Entry(1, "1.0.0")]);
        var service = new ModVersionService(new RecordingDiagnosticsOutput(), api.Object);

        var first = await service.GetVersionHistoryAsync(id);
        var second = await service.GetVersionHistoryAsync(id);

        Assert.Same(first, second);
        api.Verify(a => a.GetCatalogVersionsAsync(id, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetVersionHistory_CacheIsSharedBetweenServiceInstances()
    {
        var id = NextModId();
        var api = Api(id, 200, [Entry(1, "1.0.0")]);
        await new ModVersionService(new RecordingDiagnosticsOutput(), api.Object).GetVersionHistoryAsync(id);

        var other = Api(id, 200, [Entry(9, "9.9.9")]);
        var history = await new ModVersionService(new RecordingDiagnosticsOutput(), other.Object).GetVersionHistoryAsync(id);

        Assert.Equal("1.0.0", Assert.Single(history).ModVersion);
        other.Verify(a => a.GetCatalogVersionsAsync(It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task GetVersionHistory_CacheIsPerMod()
    {
        var a = NextModId();
        var b = NextModId();
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(x => x.GetCatalogVersionsAsync(a, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogVersionsDto> { StatusCode = 200, Data = new() { Versions = [Entry(1, "A1")] } });
        api.Setup(x => x.GetCatalogVersionsAsync(b, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<CatalogVersionsDto> { StatusCode = 200, Data = new() { Versions = [Entry(2, "B1")] } });
        var service = new ModVersionService(new RecordingDiagnosticsOutput(), api.Object);

        Assert.Equal("A1", Assert.Single(await service.GetVersionHistoryAsync(a)).ModVersion);
        Assert.Equal("B1", Assert.Single(await service.GetVersionHistoryAsync(b)).ModVersion);
    }

    [Fact]
    public async Task ClearCache_ForOneMod_ForcesNextFetch()
    {
        var id = NextModId();
        var api = Api(id, 200, [Entry(1, "1.0.0")]);
        var service = new ModVersionService(new RecordingDiagnosticsOutput(), api.Object);
        await service.GetVersionHistoryAsync(id);

        service.ClearCache(id);
        await service.GetVersionHistoryAsync(id);

        api.Verify(a => a.GetCatalogVersionsAsync(id, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task ClearCache_ForOtherMod_KeepsCachedHistory()
    {
        var id = NextModId();
        var api = Api(id, 200, [Entry(1, "1.0.0")]);
        var service = new ModVersionService(new RecordingDiagnosticsOutput(), api.Object);
        await service.GetVersionHistoryAsync(id);

        service.ClearCache(NextModId());
        await service.GetVersionHistoryAsync(id);

        api.Verify(a => a.GetCatalogVersionsAsync(id, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ClearCache_WithoutModId_DoesNothing_BUG()
    {
        // BUG?: ClearCache(int? modId = null) bez argumentu nie czyści niczego (brak gałęzi else),
        // choć parametr opcjonalny sugeruje "wyczyść wszystko". Brak wywołań bez argumentu w kodzie produkcyjnym,
        // więc nic nie zmieniam; test opisuje stan obecny.
        var id = NextModId();
        var api = Api(id, 200, [Entry(1, "1.0.0")]);
        var service = new ModVersionService(new RecordingDiagnosticsOutput(), api.Object);
        await service.GetVersionHistoryAsync(id);

        service.ClearCache();
        await service.GetVersionHistoryAsync(id);

        api.Verify(a => a.GetCatalogVersionsAsync(id, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(404)]
    [InlineData(500)]
    [InlineData(503)]
    public async Task GetVersionHistory_UnsuccessfulResponse_ReturnsEmptyAndIsNotCached(int status)
    {
        var id = NextModId();
        var api = Api(id, status, null);
        var service = new ModVersionService(new RecordingDiagnosticsOutput(), api.Object);

        Assert.Empty(await service.GetVersionHistoryAsync(id));
        Assert.Empty(await service.GetVersionHistoryAsync(id));

        api.Verify(a => a.GetCatalogVersionsAsync(id, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task GetVersionHistory_SuccessWithoutVersionsList_ReturnsEmpty()
    {
        var id = NextModId();
        var api = Api(id, 200, null);

        Assert.Empty(await new ModVersionService(new RecordingDiagnosticsOutput(), api.Object).GetVersionHistoryAsync(id));
    }

    [Fact]
    public async Task GetVersionHistory_EmptyVersionsList_IsCachedAsEmpty()
    {
        var id = NextModId();
        var api = Api(id, 200, []);
        var service = new ModVersionService(new RecordingDiagnosticsOutput(), api.Object);

        Assert.Empty(await service.GetVersionHistoryAsync(id));
        Assert.Empty(await service.GetVersionHistoryAsync(id));

        api.Verify(a => a.GetCatalogVersionsAsync(id, It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GetVersionHistory_NetworkException_IsRethrownAndLogged()
    {
        var id = NextModId();
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(a => a.GetCatalogVersionsAsync(id, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("offline"));
        var log = new RecordingDiagnosticsOutput();
        var service = new ModVersionService(log, api.Object);

        await Assert.ThrowsAsync<HttpRequestException>(() => service.GetVersionHistoryAsync(id));

        Assert.Contains(log.Lines, l => l.Contains("[ERROR]") && l.Contains("offline"));
    }

    [Fact]
    public async Task GetVersionHistory_CancelledByCaller_RethrowsCancellationWithoutErrorLog()
    {
        var id = NextModId();
        using var cts = new CancellationTokenSource();
        var api = new Mock<ISUSModderApiClient>();
        api.Setup(a => a.GetCatalogVersionsAsync(id, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns<int, string?, CancellationToken>((_, _, token) =>
            {
                cts.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.FromResult(new SusModderApiResult<CatalogVersionsDto>());
            });
        var log = new RecordingDiagnosticsOutput();
        var service = new ModVersionService(log, api.Object);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetVersionHistoryAsync(id, cts.Token));

        Assert.DoesNotContain(log.Lines, l => l.Contains("[ERROR]"));
    }

    [Fact]
    public void Constructor_WithoutClientAndWithoutDefault_Throws()
    {
        var previous = SUSModderApiClientProvider.TryGetDefault();
        SUSModderApiClientProvider.ResetForTests();
        try
        {
            Assert.Throws<InvalidOperationException>(() => new ModVersionService(new RecordingDiagnosticsOutput()));
        }
        finally
        {
            if (previous != null) SUSModderApiClientProvider.SetDefault(previous);
        }
    }

    [Fact]
    public async Task Constructor_WithoutClient_UsesDefaultProviderClient()
    {
        var id = NextModId();
        var api = Api(id, 200, [Entry(1, "1.0.0")]);
        var previous = SUSModderApiClientProvider.TryGetDefault();
        SUSModderApiClientProvider.SetDefault(api.Object);
        try
        {
            var history = await new ModVersionService(new RecordingDiagnosticsOutput()).GetVersionHistoryAsync(id);

            Assert.Single(history);
        }
        finally
        {
            if (previous != null) SUSModderApiClientProvider.SetDefault(previous);
            else SUSModderApiClientProvider.ResetForTests();
        }
    }
}
