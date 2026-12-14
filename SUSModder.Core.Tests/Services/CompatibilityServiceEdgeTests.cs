using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;
using Xunit;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// SUS-72 (kompatybilność DLL): CompatibilityService. Serwis trzyma STATYCZNY MemoryCache, więc każdy test
/// używa unikalnych identyfikatorów modów (licznik), żeby testy nie widziały swoich wpisów.
/// </summary>
public class CompatibilityServiceEdgeTests : IAsyncLifetime
{
    private static int _nextId = 800_000;
    private readonly TempDirectory _temp = new("compat-svc");
    private DatabaseService _db = null!;
    private CompatibilityCacheRepository _sqlite = null!;
    private readonly Mock<ISUSModderApiClient> _api = new();
    private int _apiCalls;
    private CompatibilityQueryParams? _lastQuery;

    private static int Ids() => Interlocked.Add(ref _nextId, 10);

    public async ValueTask InitializeAsync()
    {
        _db = new DatabaseService(Path.Combine(_temp.Path, "susmodder.db"));
        await _db.InitializeAsync();
        _sqlite = new CompatibilityCacheRepository(_db);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        _temp.Dispose();
    }

    private CompatibilityService Service(bool withSqlite = true) =>
        new(new Support.NullDiagnosticsOutput(), _api.Object, withSqlite ? _sqlite : null);

    private void ApiReturns(Func<SusModderApiResult<CompatibilityDataDto>> response) =>
        _api.Setup(a => a.GetCompatibilityAsync(It.IsAny<CompatibilityQueryParams>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((CompatibilityQueryParams q, string? _, CancellationToken _) =>
            {
                _apiCalls++;
                _lastQuery = q;
                return Task.FromResult(response());
            });

    private static SusModderApiResult<CompatibilityDataDto> Ok(params CompatibilityEntry[] entries) =>
        new() { StatusCode = 200, Data = new CompatibilityDataDto { Compatibilities = entries.ToList() } };

    private static CompatibilityEntry Entry(int id, string status, int dll, int full, string dllVersion = "1.0", bool current = true) =>
        new()
        {
            Id = id,
            Status = status,
            IsCurrentVersion = current,
            DllMod = new CompatibilityModInfo { Id = dll, Version = dllVersion },
            FullMod = new CompatibilityModInfo { Id = full }
        };

    [Fact]
    public async Task Check_ApiHit_ReturnsEntryAndSecondCallIsServedFromMemory()
    {
        int dll = Ids(), full = Ids();
        ApiReturns(() => Ok(Entry(1, "W", dll, full)));
        var svc = Service();

        var first = await svc.CheckCompatibilityAsync(dll, full, TestContext.Current.CancellationToken);
        var second = await svc.CheckCompatibilityAsync(dll, full, TestContext.Current.CancellationToken);

        Assert.Equal(CompatibilityStatus.Works, first!.Status);
        Assert.Same(first, second);
        Assert.Equal(1, _apiCalls);
    }

    [Fact]
    public async Task Check_WhitespaceVersionsAreSentToApiAsNull()
    {
        int dll = Ids(), full = Ids();
        ApiReturns(() => Ok(Entry(1, "F", dll, full)));

        await Service().CheckCompatibilityAsync(dll, "  ", full, "", TestContext.Current.CancellationToken);

        Assert.Null(_lastQuery!.DllModVersion);
        Assert.Null(_lastQuery.FullModVersion);
        Assert.Equal(dll, _lastQuery.DllModId);
        Assert.Equal(full, _lastQuery.FullModId);
    }

    [Fact]
    public async Task Check_SqliteHit_DoesNotCallApi()
    {
        int dll = Ids(), full = Ids();
        _sqlite.SaveSnapshot([new CompatibilityCacheEntry { FullModId = full, FullModVersion = "2.0", DllModId = dll, DllModVersion = "1.0", Status = "NW" }], "r", DateTime.UtcNow);
        ApiReturns(() => throw new InvalidOperationException("nie powinno być wywołane"));

        var result = await Service().CheckCompatibilityAsync(dll, "1.0", full, "2.0", TestContext.Current.CancellationToken);

        Assert.Equal(CompatibilityStatus.NotWork, result!.Status);
        Assert.Equal(0, _apiCalls);
    }

    [Fact]
    public async Task Check_SqliteHasOtherVersion_FallsThroughToApi()
    {
        int dll = Ids(), full = Ids();
        _sqlite.SaveSnapshot([new CompatibilityCacheEntry { FullModId = full, FullModVersion = "2.0", DllModId = dll, DllModVersion = "0.9", Status = "F" }], "r", DateTime.UtcNow);
        ApiReturns(() => Ok(Entry(5, "NW", dll, full, "1.0")));

        var result = await Service().CheckCompatibilityAsync(dll, "1.0", full, "2.0", TestContext.Current.CancellationToken);

        Assert.Equal(CompatibilityStatus.NotWork, result!.Status);
        Assert.Equal(1, _apiCalls);
    }

    [Fact]
    public async Task Check_ExactDllVersionEntryWinsOverCurrentOne()
    {
        int dll = Ids(), full = Ids();
        ApiReturns(() => Ok(
            Entry(1, "F", dll, full, "1.3.0", current: false),
            Entry(2, "NW", dll, full, "1.3.2", current: true)));

        var result = await Service(false).CheckCompatibilityAsync(dll, "1.3.0", full, null, TestContext.Current.CancellationToken);

        Assert.Equal(CompatibilityStatus.Favorite, result!.Status);
    }

    [Fact]
    public async Task Check_NoCurrentEntry_ReturnsNullInsteadOfStaleStatus()
    {
        int dll = Ids(), full = Ids();
        ApiReturns(() => Ok(Entry(1, "F", dll, full, current: false)));

        Assert.Null(await Service(false).CheckCompatibilityAsync(dll, full, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Check_EntriesForOtherPairAreIgnored_WhenPairEntryExists()
    {
        int dll = Ids(), full = Ids();
        ApiReturns(() => Ok(
            Entry(1, "F", dll + 1, full),   // inna para
            Entry(2, "NW", dll, full)));

        var result = await Service(false).CheckCompatibilityAsync(dll, full, TestContext.Current.CancellationToken);

        Assert.Equal(CompatibilityStatus.NotWork, result!.Status);
    }

    [Fact]
    public async Task Check_OnlyEntriesForOtherPair_CharacterizesFallbackToAllEntries()
    {
        // BUG?: gdy API zwróci wyłącznie wpisy innej pary, serwis wybiera najlepszy z nich (relevant.Count == 0 -> wszystkie)
        // i raportuje status cudzej pary jako status zapytanej. Charakteryzujemy obecne zachowanie.
        int dll = Ids(), full = Ids();
        ApiReturns(() => Ok(Entry(1, "F", dll + 1, full + 1)));

        var result = await Service(false).CheckCompatibilityAsync(dll, full, TestContext.Current.CancellationToken);

        Assert.Equal(CompatibilityStatus.Favorite, result!.Status);
    }

    [Fact]
    public async Task Check_EntryWithoutModInfo_MatchesAnyPair()
    {
        int dll = Ids(), full = Ids();
        ApiReturns(() => Ok(new CompatibilityEntry { Id = 1, Status = "W", IsCurrentVersion = true }));

        var result = await Service(false).CheckCompatibilityAsync(dll, full, TestContext.Current.CancellationToken);

        Assert.Equal(CompatibilityStatus.Works, result!.Status);
    }

    [Fact]
    public async Task Check_ApiFailure_ReturnsNullWithoutCaching()
    {
        int dll = Ids(), full = Ids();
        var fail = true;
        ApiReturns(() => fail ? new SusModderApiResult<CompatibilityDataDto> { StatusCode = 500 } : Ok(Entry(1, "W", dll, full)));
        var svc = Service(false);

        Assert.Null(await svc.CheckCompatibilityAsync(dll, full, TestContext.Current.CancellationToken));
        fail = false;
        var retry = await svc.CheckCompatibilityAsync(dll, full, TestContext.Current.CancellationToken);

        Assert.Equal(CompatibilityStatus.Works, retry!.Status);
        Assert.Equal(2, _apiCalls);
    }

    [Fact]
    public async Task Check_ApiThrows_ReturnsNull()
    {
        int dll = Ids(), full = Ids();
        _api.Setup(a => a.GetCompatibilityAsync(It.IsAny<CompatibilityQueryParams>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("down"));

        Assert.Null(await Service().CheckCompatibilityAsync(dll, full, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Check_CallerCancellation_CharacterizesSwallowedAsNull()
    {
        // BUG?: anulowanie przez wywołującego jest połykane i zwraca null (UI nie odróżnia "brak danych" od "anulowano").
        int dll = Ids(), full = Ids();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        _api.Setup(a => a.GetCompatibilityAsync(It.IsAny<CompatibilityQueryParams>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((CompatibilityQueryParams _, string? _, CancellationToken ct) => Task.FromCanceled<SusModderApiResult<CompatibilityDataDto>>(ct));

        Assert.Null(await Service().CheckCompatibilityAsync(dll, full, cts.Token));
    }

    [Fact]
    public async Task Matrix_ForDll_PrefersSqliteExactEntryOverNonExact()
    {
        int dll = Ids(), fullA = Ids(), fullB = Ids();
        _sqlite.SaveSnapshot(
        [
            new CompatibilityCacheEntry { FullModId = fullA, FullModVersion = "1", DllModId = dll, DllModVersion = "1.0", Status = "NW", IsExactVersion = false },
            new CompatibilityCacheEntry { FullModId = fullA, FullModVersion = "2", DllModId = dll, DllModVersion = "1.0", Status = "F", IsExactVersion = true },
            new CompatibilityCacheEntry { FullModId = fullB, FullModVersion = "1", DllModId = dll, DllModVersion = "1.0", Status = "W", IsExactVersion = false }
        ], "r", DateTime.UtcNow);
        ApiReturns(() => throw new InvalidOperationException("nie powinno być wywołane"));

        var matrix = await Service().GetCompatibilityMatrixAsync(dll, "1.0", TestContext.Current.CancellationToken);

        // dopasowanie po wersji pełnego moda w kluczu SQLite jest "" dla zapytania bez wersji FULL; tu zapytanie ma wersję DLL
        Assert.Equal(0, _apiCalls);
        Assert.True(matrix.ContainsKey(fullA) && matrix.ContainsKey(fullB));
        Assert.Equal(CompatibilityStatus.Favorite, matrix[fullA].Status);
        Assert.Equal(CompatibilityStatus.Works, matrix[fullB].Status);
    }

    [Fact]
    public async Task Matrix_ForDll_ApiFailureWithEmptySqlite_ReturnsEmptyAndRetriesLater()
    {
        int dll = Ids();
        ApiReturns(() => new SusModderApiResult<CompatibilityDataDto> { StatusCode = 503 });
        var svc = Service();

        Assert.Empty(await svc.GetCompatibilityMatrixAsync(dll, TestContext.Current.CancellationToken));
        Assert.Empty(await svc.GetCompatibilityMatrixAsync(dll, TestContext.Current.CancellationToken));
        Assert.Equal(2, _apiCalls);
    }

    [Fact]
    public async Task Matrix_ForDll_ApiResultIsGroupedByFullModAndCached()
    {
        int dll = Ids(), fullA = Ids(), fullB = Ids();
        ApiReturns(() => Ok(Entry(1, "F", dll, fullA), Entry(2, "NW", dll, fullB), Entry(3, "W", dll, fullB, current: false)));
        var svc = Service(false);

        var matrix = await svc.GetCompatibilityMatrixAsync(dll, TestContext.Current.CancellationToken);
        var again = await svc.GetCompatibilityMatrixAsync(dll, TestContext.Current.CancellationToken);

        Assert.Equal(2, matrix.Count);
        Assert.Equal(CompatibilityStatus.NotWork, matrix[fullB].Status);
        Assert.Same(matrix, again);
        Assert.Equal(1, _apiCalls);
        Assert.Null(_lastQuery!.FullModId);
    }

    [Fact]
    public async Task Matrix_ForFull_ApiResultIsGroupedByDllMod()
    {
        int dllA = Ids(), dllB = Ids(), full = Ids();
        ApiReturns(() => Ok(Entry(1, "F", dllA, full), Entry(2, "W", dllB, full)));

        var matrix = await Service(false).GetCompatibilityMatrixForFullModAsync(full, TestContext.Current.CancellationToken);

        Assert.Equal(CompatibilityStatus.Favorite, matrix[dllA].Status);
        Assert.Equal(CompatibilityStatus.Works, matrix[dllB].Status);
        Assert.Null(_lastQuery!.DllModId);
        Assert.Equal(full, _lastQuery.FullModId);
    }

    [Fact]
    public async Task Matrix_ForFull_ThrowingApiAndThrowingLog_StillReturnsSqliteMatrixOrEmpty()
    {
        int full = Ids();
        _api.Setup(a => a.GetCompatibilityAsync(It.IsAny<CompatibilityQueryParams>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("down"));
        var throwingLog = new Mock<SUSModder.Core.Diagnostics.IDiagnosticsOutput>();
        throwingLog.Setup(l => l.Write(It.IsAny<string>())).Throws(new InvalidOperationException("log"));
        var svc = new CompatibilityService(throwingLog.Object, _api.Object, _sqlite);

        Assert.Empty(await svc.GetCompatibilityMatrixForFullModAsync(full, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ShouldShowWarning_OnlyForNotWorkAndNotTested()
    {
        Assert.False(CompatibilityService.ShouldShowWarning(null));
        Assert.True(CompatibilityService.ShouldShowWarning(new CompatibilityInfo { StatusCode = "NW" }));
        Assert.True(CompatibilityService.ShouldShowWarning(new CompatibilityInfo { StatusCode = "NT" }));
        Assert.False(CompatibilityService.ShouldShowWarning(new CompatibilityInfo { StatusCode = "W" }));
        Assert.False(CompatibilityService.ShouldShowWarning(new CompatibilityInfo { StatusCode = "F" }));
    }

    [Fact]
    public void ShouldBlockInstallation_NeverBlocks()
    {
        // Obecny kontrakt: kompatybilność jest ostrzeżeniem, nigdy blokadą instalacji.
        Assert.False(CompatibilityService.ShouldBlockInstallation(null));
        Assert.False(CompatibilityService.ShouldBlockInstallation(new CompatibilityInfo { StatusCode = "NW" }));
    }
}
