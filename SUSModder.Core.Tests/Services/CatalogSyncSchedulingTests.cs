using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Api.Models;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Core.Tests.Support;
using Xunit;

namespace SUSModder.Core.Tests.Services;

/// <summary>
/// SUS-72: harmonogram, backoff i walidacja katalogu w CatalogSyncService.
/// Zegar serwisu to DateTime.UtcNow (brak wstrzykiwanego zegara i szwu), dlatego stan harmonogramu
/// ustawiamy w SQLite z marginesem co najmniej doby, a nie sekund: testy nie zależą od czasu ani strefy.
/// </summary>
internal sealed class SyncHarness : IAsyncDisposable
{
    private readonly TempDirectory _temp = new("sync-sched");
    public DatabaseService Db { get; private set; } = null!;
    public CatalogSyncStateRepository State { get; private set; } = null!;
    public CompatibilityCacheRepository CompatCache { get; private set; } = null!;
    public Mock<ISUSModderApiClient> Api { get; } = new();
    public Mock<IModRepository> Repo { get; } = new();
    public List<ModConfiguration> Local { get; set; } = [];
    public int ApplyCount { get; private set; }
    public int CatalogCalls { get; private set; }
    public int SnapshotCalls { get; private set; }
    public List<string?> CatalogEtags { get; } = [];
    public List<string?> SnapshotEtags { get; } = [];
    public CatalogSyncService Service { get; private set; } = null!;

    public static async Task<SyncHarness> CreateAsync()
    {
        var h = new SyncHarness();
        h.Db = new DatabaseService(Path.Combine(h._temp.Path, "susmodder.db"));
        await h.Db.InitializeAsync();
        h.State = new CatalogSyncStateRepository(h.Db);
        h.CompatCache = new CompatibilityCacheRepository(h.Db);
        h.Api.Setup(a => a.BaseUrl).Returns("https://example.test/v2");
        h.Api.Setup(a => a.StaticAssetsBaseUrl).Returns("https://example.test");
        h.Api.Setup(a => a.BuildModDownloadUrl(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .Returns("https://example.test/dl");
        h.Api.Setup(a => a.GetCatalogPopularityAsync(It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SusModderApiResult<List<CatalogPopularityItemDto>> { StatusCode = 404 });
        h.Repo.Setup(r => r.GetAllMods()).Returns(() => h.Local);
        h.Repo.Setup(r => r.ApplyRemoteCatalogAsync(It.IsAny<List<ModConfiguration>>()))
            .Returns((List<ModConfiguration> mods) => { h.ApplyCount++; h.Local = mods; return Task.FromResult(true); });
        h.Service = new CatalogSyncService(h.Api.Object, h.Repo.Object, h.State, h.CompatCache, new Support.NullDiagnosticsOutput());
        return h;
    }

    public void CatalogReturns(Func<SusModderApiResult<List<CatalogItemDto>>> response) =>
        Api.Setup(a => a.GetCatalogAsync(It.IsAny<CatalogQuery?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((CatalogQuery? _, string? etag, CancellationToken _) =>
            {
                CatalogCalls++;
                CatalogEtags.Add(etag);
                return Task.FromResult(response());
            });

    public void CatalogThrows(Exception ex) =>
        Api.Setup(a => a.GetCatalogAsync(It.IsAny<CatalogQuery?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((CatalogQuery? _, string? etag, CancellationToken _) =>
            {
                CatalogCalls++;
                CatalogEtags.Add(etag);
                throw ex;
            });

    public void SnapshotReturns(Func<SusModderApiResult<CompatibilitySnapshotDto>> response) =>
        Api.Setup(a => a.GetCompatibilitySnapshotAsync(It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns((bool _, string? etag, CancellationToken _) =>
            {
                SnapshotCalls++;
                SnapshotEtags.Add(etag);
                return Task.FromResult(response());
            });

    public static SusModderApiResult<List<CatalogItemDto>> Ok(params CatalogItemDto[] items) =>
        new() { StatusCode = 200, ETag = "\"v2\"", Data = items.ToList() };

    public static CatalogItemDto Full(int id, string name = "Mod", string version = "1.0") =>
        new() { Id = id, Name = name + id, Type = "full", CurrentVersion = version };

    public static ModConfiguration LocalMod(int id) =>
        new() { Id = id, ModName = "Local" + id, ModType = "full", ModVersion = "1", GitHubRepoOrLink = "https://example.test/x" };

    public async ValueTask DisposeAsync()
    {
        await Db.DisposeAsync();
        _temp.Dispose();
    }
}

public class CatalogSyncSchedulingTests
{
    private static readonly string Catalog = CatalogSyncService.CatalogStateKey;
    private static readonly string Compat = CatalogSyncService.CompatibilityStateKey;

    [Fact]
    public async Task ActiveBackoff_SkipsRequestWithoutForce()
    {
        await using var h = await SyncHarness.CreateAsync();
        h.Local = [SyncHarness.LocalMod(1)];
        h.CatalogReturns(() => SyncHarness.Ok(SyncHarness.Full(1)));
        h.State.SaveFailure(Catalog, "EXCEPTION", DateTime.UtcNow, DateTime.UtcNow.AddDays(2));

        var result = await h.Service.RefreshCatalogIfDueAsync(false, TestContext.Current.CancellationToken);

        Assert.Equal(CatalogSyncStatus.SkippedBackoff, result.Status);
        Assert.Equal(0, h.CatalogCalls);
        Assert.Equal(1, result.ModCount);
        Assert.Equal(0, h.ApplyCount);
    }

    [Fact]
    public async Task ActiveBackoff_ForceBypassesAndSuccessClearsFailureState()
    {
        await using var h = await SyncHarness.CreateAsync();
        h.CatalogReturns(() => SyncHarness.Ok(SyncHarness.Full(1)));
        h.State.SaveFailure(Catalog, "EXCEPTION", DateTime.UtcNow, DateTime.UtcNow.AddDays(2));

        var result = await h.Service.RefreshCatalogIfDueAsync(true, TestContext.Current.CancellationToken);

        Assert.Equal(CatalogSyncStatus.Updated, result.Status);
        var state = h.State.Get(Catalog)!;
        Assert.Equal(0, state.FailureCount);
        Assert.Null(state.NextAllowedAttemptUtc);
        Assert.Equal("\"v2\"", state.ETag);
    }

    [Fact]
    public async Task ExpiredBackoffAndOldSuccess_AllowsRequestAndSendsStoredEtag()
    {
        await using var h = await SyncHarness.CreateAsync();
        h.CatalogReturns(() => new SusModderApiResult<List<CatalogItemDto>> { StatusCode = 304, ETag = "\"old\"" });
        h.Local = [SyncHarness.LocalMod(1)];
        h.State.SaveSuccess(Catalog, "\"old\"", null, DateTime.UtcNow.AddDays(-2));
        h.State.SaveFailure(Catalog, "EXCEPTION", DateTime.UtcNow.AddDays(-2), DateTime.UtcNow.AddDays(-2));

        var result = await h.Service.RefreshCatalogIfDueAsync(false, TestContext.Current.CancellationToken);

        Assert.Equal(CatalogSyncStatus.NotModified, result.Status);
        Assert.Equal(["\"old\""], h.CatalogEtags);
        Assert.Equal(1, result.ModCount);
    }

    [Fact]
    public async Task NoPriorState_IsDueAndSendsNoEtag()
    {
        await using var h = await SyncHarness.CreateAsync();
        h.CatalogReturns(() => SyncHarness.Ok(SyncHarness.Full(1)));

        var result = await h.Service.RefreshCatalogIfDueAsync(false, TestContext.Current.CancellationToken);

        Assert.Equal(CatalogSyncStatus.Updated, result.Status);
        Assert.Equal([(string?)null], h.CatalogEtags);
    }

    [Fact]
    public async Task RecentSuccess_NotDue_ReturnsNotModifiedWithoutRequest()
    {
        await using var h = await SyncHarness.CreateAsync();
        h.Local = [SyncHarness.LocalMod(1), SyncHarness.LocalMod(2)];
        h.CatalogReturns(() => SyncHarness.Ok(SyncHarness.Full(1)));
        // Sukces "w przyszłości" (>1 doba) jest nie-wymagalny w każdej strefie czasowej.
        h.State.SaveSuccess(Catalog, "\"e\"", null, DateTime.UtcNow.AddDays(1));

        var result = await h.Service.RefreshCatalogIfDueAsync(false, TestContext.Current.CancellationToken);

        Assert.Equal(CatalogSyncStatus.NotModified, result.Status);
        Assert.Equal(0, h.CatalogCalls);
        Assert.Equal(2, result.ModCount);
        Assert.Equal("\"e\"", result.ETag);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 5)]
    [InlineData(4, 15)]
    [InlineData(5, 15)]
    [InlineData(9, 15)]
    public async Task ConsecutiveFailures_BackoffLadderIsCappedAt15Minutes(int failures, int expectedMinutes)
    {
        await using var h = await SyncHarness.CreateAsync();
        h.Local = [SyncHarness.LocalMod(1)];
        h.CatalogThrows(new HttpRequestException("down"));

        DateTime before = default;
        for (var i = 0; i < failures; i++)
        {
            before = DateTime.UtcNow;
            var r = await h.Service.RefreshCatalogIfDueAsync(true, TestContext.Current.CancellationToken);
            Assert.Equal(CatalogSyncStatus.OfflineUsingCache, r.Status);
        }

        var state = h.State.Get(Catalog)!;
        Assert.Equal(failures, state.FailureCount);
        // Opóźnienie = drabinka + jitter 0..29 s; porównujemy chwile bezwzględne, więc strefa nie ma znaczenia.
        var delay = state.NextAllowedAttemptUtc!.Value.ToUniversalTime() - before;
        Assert.InRange(delay.TotalSeconds, expectedMinutes * 60 - 1, expectedMinutes * 60 + 29 + 30);
    }

    [Fact]
    public async Task SuccessAfterFailures_ResetsLadder()
    {
        await using var h = await SyncHarness.CreateAsync();
        h.Local = [SyncHarness.LocalMod(1)];
        h.CatalogThrows(new HttpRequestException("down"));
        for (var i = 0; i < 3; i++)
            await h.Service.RefreshCatalogIfDueAsync(true, TestContext.Current.CancellationToken);
        Assert.Equal(3, h.State.Get(Catalog)!.FailureCount);

        h.Api.Reset();
        h.Api.Setup(a => a.BaseUrl).Returns("https://example.test/v2");
        h.Api.Setup(a => a.StaticAssetsBaseUrl).Returns("https://example.test");
        h.Api.Setup(a => a.BuildModDownloadUrl(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>())).Returns("https://example.test/dl");
        h.CatalogReturns(() => SyncHarness.Ok(SyncHarness.Full(1)));
        await h.Service.RefreshCatalogIfDueAsync(true, TestContext.Current.CancellationToken);
        Assert.Equal(0, h.State.Get(Catalog)!.FailureCount);

        h.CatalogThrows(new HttpRequestException("down"));
        var before = DateTime.UtcNow;
        await h.Service.RefreshCatalogIfDueAsync(true, TestContext.Current.CancellationToken);
        var delay = h.State.Get(Catalog)!.NextAllowedAttemptUtc!.Value.ToUniversalTime() - before;
        Assert.InRange(delay.TotalSeconds, 59, 60 + 29 + 30); // znów 1 minuta
    }

    [Fact]
    public async Task FailureWithoutLocalCatalog_ReturnsFailedAndStillRecordsBackoff()
    {
        await using var h = await SyncHarness.CreateAsync();
        h.CatalogThrows(new HttpRequestException("down"));

        var result = await h.Service.RefreshCatalogIfDueAsync(true, TestContext.Current.CancellationToken);

        Assert.Equal(CatalogSyncStatus.Failed, result.Status);
        Assert.False(result.IsSuccess);
        Assert.Equal("EXCEPTION", ReadErrorCode(h, Catalog));
        Assert.NotNull(h.State.Get(Catalog)!.NextAllowedAttemptUtc);
    }

    [Fact]
    public async Task SyncState_RoundTripKeepsTheSameInstant()
    {
        await using var h = await SyncHarness.CreateAsync();
        var success = new DateTime(2026, 6, 1, 12, 0, 0, DateTimeKind.Utc);
        h.State.SaveSuccess(Catalog, "\"e\"", null, success);
        h.State.SaveFailure(Catalog, "X", success, success.AddMinutes(7));

        var state = h.State.Get(Catalog)!;

        Assert.Equal(success, state.LastSuccessUtc!.Value.ToUniversalTime());
        Assert.Equal(success.AddMinutes(7), state.NextAllowedAttemptUtc!.Value.ToUniversalTime());
    }

    [Fact]
    public async Task ExpiredBackoffMinutesAgo_InNonUtcZone_CharacterizesLocalKindSkew()
    {
        // BUG?: CatalogSyncStateRepository.Get robi DateTime.Parse(...) na zapisanym ISO "...Z" i zwraca Kind=Local,
        // a CatalogSyncService porównuje to z DateTime.UtcNow (porównanie samych ticków). W strefie UTC+N backoff
        // i okno "due" wydłużają się o N godzin (np. 1 min backoffu = ok. 61 min w CET), w UTC-N skracają się.
        // Test charakteryzuje OBECNE zachowanie w dowolnej strefie: oczekiwanie liczone jest z przesunięcia lokalnego.
        await using var h = await SyncHarness.CreateAsync();
        h.Local = [SyncHarness.LocalMod(1)];
        h.CatalogReturns(() => SyncHarness.Ok(SyncHarness.Full(1)));
        var now = DateTime.UtcNow;
        h.State.SaveFailure(Catalog, "EXCEPTION", now, now.AddMinutes(-30)); // backoff wygasł 30 min temu

        var parsed = h.State.Get(Catalog)!.NextAllowedAttemptUtc!.Value;
        var offset = TimeZoneInfo.Local.GetUtcOffset(parsed);
        var result = await h.Service.RefreshCatalogIfDueAsync(false, TestContext.Current.CancellationToken);

        var treatedAsActive = offset > TimeSpan.FromMinutes(30);
        Assert.Equal(DateTimeKind.Local, parsed.Kind);
        Assert.Equal(treatedAsActive ? CatalogSyncStatus.SkippedBackoff : CatalogSyncStatus.Updated, result.Status);
    }

    [Fact]
    public async Task CompatibilityBackoff_SkipsUnlessForced()
    {
        await using var h = await SyncHarness.CreateAsync();
        h.SnapshotReturns(() => new SusModderApiResult<CompatibilitySnapshotDto> { StatusCode = 200, Data = new CompatibilitySnapshotDto { Revision = "r1" } });
        h.State.SaveFailure(Compat, "HTTP_500", DateTime.UtcNow, DateTime.UtcNow.AddDays(2));

        var skipped = await h.Service.RefreshCompatibilityIfDueAsync(false, TestContext.Current.CancellationToken);
        Assert.Equal(CatalogSyncStatus.SkippedBackoff, skipped.Status);
        Assert.Equal(0, h.SnapshotCalls);

        var forced = await h.Service.RefreshCompatibilityIfDueAsync(true, TestContext.Current.CancellationToken);
        Assert.Equal(CatalogSyncStatus.Updated, forced.Status);
        Assert.Equal(1, h.SnapshotCalls);
    }

    [Fact]
    public async Task CompatibilityNotDueButEmptyCache_StillFetches()
    {
        await using var h = await SyncHarness.CreateAsync();
        h.SnapshotReturns(() => new SusModderApiResult<CompatibilitySnapshotDto> { StatusCode = 200, ETag = "\"c1\"", Data = new CompatibilitySnapshotDto { Revision = "r1" } });
        h.State.SaveSuccess(Compat, "\"c0\"", null, DateTime.UtcNow.AddDays(1));

        var result = await h.Service.RefreshCompatibilityIfDueAsync(false, TestContext.Current.CancellationToken);

        Assert.Equal(CatalogSyncStatus.Updated, result.Status);
        Assert.Equal(["\"c0\""], h.SnapshotEtags);
    }

    [Fact]
    public async Task CompatibilityNotDueWithCache_ReturnsNotModifiedWithoutRequest()
    {
        await using var h = await SyncHarness.CreateAsync();
        h.SnapshotReturns(() => throw new InvalidOperationException("nie powinno być wywołane"));
        h.CompatCache.SaveSnapshot([new CompatibilityCacheEntry { FullModId = 1, DllModId = 2, Status = "F" }], "r0", DateTime.UtcNow);
        h.State.SaveSuccess(Compat, "\"c0\"", null, DateTime.UtcNow.AddDays(1));

        var result = await h.Service.RefreshCompatibilityIfDueAsync(false, TestContext.Current.CancellationToken);

        Assert.Equal(CatalogSyncStatus.NotModified, result.Status);
        Assert.Equal(0, h.SnapshotCalls);
        Assert.Equal(1, result.ModCount);
    }

    [Fact]
    public async Task CompatibilityHttpError_KeepsCacheAndRecordsHttpCode()
    {
        await using var h = await SyncHarness.CreateAsync();
        h.CompatCache.SaveSnapshot([new CompatibilityCacheEntry { FullModId = 1, DllModId = 2, Status = "F" }], "r0", DateTime.UtcNow);
        h.SnapshotReturns(() => new SusModderApiResult<CompatibilitySnapshotDto> { StatusCode = 503 });

        var result = await h.Service.RefreshCompatibilityIfDueAsync(true, TestContext.Current.CancellationToken);

        Assert.Equal(CatalogSyncStatus.OfflineUsingCache, result.Status);
        Assert.Equal(1, h.CompatCache.Count());
        Assert.Equal("HTTP_503", ReadErrorCode(h, Compat));
        Assert.Equal(1, h.State.Get(Compat)!.FailureCount);
    }

    [Fact]
    public async Task CompatibilityHttpErrorWithoutCache_Fails()
    {
        await using var h = await SyncHarness.CreateAsync();
        h.SnapshotReturns(() => new SusModderApiResult<CompatibilitySnapshotDto> { StatusCode = 500 });

        var result = await h.Service.RefreshCompatibilityIfDueAsync(true, TestContext.Current.CancellationToken);

        Assert.Equal(CatalogSyncStatus.Failed, result.Status);
        Assert.Equal("HTTP 500", result.ErrorMessage);
    }

    [Fact]
    public async Task CompatibilitySuccess_ReplacesSnapshotAndNormalizesStatus()
    {
        await using var h = await SyncHarness.CreateAsync();
        h.CompatCache.SaveSnapshot([new CompatibilityCacheEntry { FullModId = 9, DllModId = 9, Status = "F" }], "old", DateTime.UtcNow);
        h.SnapshotReturns(() => new SusModderApiResult<CompatibilitySnapshotDto>
        {
            StatusCode = 200,
            ETag = "\"c2\"",
            Data = new CompatibilitySnapshotDto
            {
                Revision = "r2",
                Entries = [new CompatibilitySnapshotEntryDto { FullModId = 1, FullModVersion = "1.0", DllModId = 2, DllModVersion = "3.0", Status = "NW" }]
            }
        });

        var result = await h.Service.RefreshCompatibilityIfDueAsync(true, TestContext.Current.CancellationToken);

        Assert.Equal(CatalogSyncStatus.Updated, result.Status);
        Assert.Equal(1, h.CompatCache.Count());
        Assert.Null(h.CompatCache.GetPair(9, string.Empty, 9, string.Empty));
        Assert.Equal("NW", h.CompatCache.GetPair(1, "1.0", 2, "3.0")!.Status);
        Assert.Equal("\"c2\"", h.State.Get(Compat)!.ETag);
    }

    [Fact]
    public async Task CompatibilityException_FallsBackToCacheAndBacksOff()
    {
        await using var h = await SyncHarness.CreateAsync();
        h.CompatCache.SaveSnapshot([new CompatibilityCacheEntry { FullModId = 1, DllModId = 2 }], "r0", DateTime.UtcNow);
        h.Api.Setup(a => a.GetCompatibilitySnapshotAsync(It.IsAny<bool>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("down"));

        var result = await h.Service.RefreshCompatibilityIfDueAsync(true, TestContext.Current.CancellationToken);

        Assert.Equal(CatalogSyncStatus.OfflineUsingCache, result.Status);
        Assert.Equal("EXCEPTION", ReadErrorCode(h, Compat));
        Assert.NotNull(h.State.Get(Compat)!.NextAllowedAttemptUtc);
    }

    private static string? ReadErrorCode(SyncHarness h, string key)
    {
        var conn = h.Db.GetConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT last_error_code FROM sync_state WHERE key = @k;";
        cmd.Parameters.AddWithValue("@k", key);
        return cmd.ExecuteScalar() as string;
    }
}

public class CatalogSyncValidationTests
{
    private static async Task<(CatalogSyncResult Result, SyncHarness H)> SyncAsync(
        IEnumerable<CatalogItemDto> items, List<ModConfiguration>? local = null, Action<SyncHarness>? tweak = null)
    {
        var h = await SyncHarness.CreateAsync();
        h.Local = local ?? [];
        tweak?.Invoke(h);
        var list = items.ToArray();
        h.CatalogReturns(() => SyncHarness.Ok(list));
        var result = await h.Service.RefreshCatalogIfDueAsync(true, TestContext.Current.CancellationToken);
        return (result, h);
    }

    [Fact]
    public async Task ValidCatalog_IsApplied()
    {
        var (result, h) = await SyncAsync([SyncHarness.Full(1), SyncHarness.Full(2)]);
        await using var _ = h;
        Assert.Equal(CatalogSyncStatus.Updated, result.Status);
        Assert.Equal(1, h.ApplyCount);
        Assert.Equal(2, h.Local.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    public async Task NonPositiveIdOfNonVanillaMod_IsRejected(int id)
    {
        var (result, h) = await SyncAsync([SyncHarness.Full(id), SyncHarness.Full(5)]);
        await using var _ = h;
        Assert.Equal(CatalogSyncStatus.InvalidResponse, result.Status);
        Assert.Contains("Id", result.ErrorMessage);
        Assert.Equal(0, h.ApplyCount);
    }

    [Fact]
    public async Task VanillaEntry_MayHaveIdZeroAndNoVersionOrLink()
    {
        var vanilla = new CatalogItemDto { Id = 0, Name = "AmongUs", Type = "Vanilla", CurrentVersion = "" };
        var (result, h) = await SyncAsync([vanilla, SyncHarness.Full(1)], tweak: x =>
            x.Api.Setup(a => a.BuildModDownloadUrl(0, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>())).Returns(""));
        await using var _ = h;
        Assert.Equal(CatalogSyncStatus.Updated, result.Status);
        Assert.Equal(2, h.Local.Count);
    }

    [Fact]
    public async Task VanillaRecognizedByNameEvenWithOtherType_ButTypeStillMustBeAllowed()
    {
        // IsVanilla: nazwa "AmongUs" (bez względu na wielkość liter) albo typ "Vanilla".
        // Typ spoza {full, dll, Vanilla} jest odrzucany także dla vanilli rozpoznanej po nazwie.
        var (result, h) = await SyncAsync([new CatalogItemDto { Id = 0, Name = "amongus", Type = "other", CurrentVersion = "" }, SyncHarness.Full(1)]);
        await using var _ = h;
        Assert.Equal(CatalogSyncStatus.InvalidResponse, result.Status);
        Assert.Contains("ModType", result.ErrorMessage);
    }

    [Fact]
    public async Task DuplicateIds_AreRejectedAndLocalCatalogKept()
    {
        var local = new List<ModConfiguration> { SyncHarness.LocalMod(1), SyncHarness.LocalMod(2) };
        var (result, h) = await SyncAsync([SyncHarness.Full(1), SyncHarness.Full(1)], local);
        await using var _ = h;
        Assert.Equal(CatalogSyncStatus.OfflineUsingCache, result.Status);
        Assert.Contains("Duplikat", result.ErrorMessage);
        Assert.Equal(0, h.ApplyCount);
        Assert.Same(local, h.Local);
        Assert.Equal(1, h.State.Get(CatalogSyncService.CatalogStateKey)!.FailureCount);
        Assert.NotNull(h.State.Get(CatalogSyncService.CatalogStateKey)!.NextAllowedAttemptUtc);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task BlankName_IsRejected(string name)
    {
        var (result, h) = await SyncAsync([new CatalogItemDto { Id = 1, Name = name, Type = "full", CurrentVersion = "1" }]);
        await using var _ = h;
        Assert.Equal(CatalogSyncStatus.InvalidResponse, result.Status);
        Assert.Contains("ModName", result.ErrorMessage);
    }

    [Theory]
    [InlineData("zip")]
    [InlineData("")]
    [InlineData("FULL")] // porównanie typu jest wrażliwe na wielkość liter: API zwraca małe litery, inne wartości odrzucamy
    [InlineData("vanilla")]
    public async Task UnknownOrWronglyCasedType_IsRejected(string type)
    {
        var (result, h) = await SyncAsync([new CatalogItemDto { Id = 1, Name = "M", Type = type, CurrentVersion = "1" }]);
        await using var _ = h;
        Assert.Equal(CatalogSyncStatus.InvalidResponse, result.Status);
        Assert.Contains("ModType", result.ErrorMessage);
    }

    [Theory]
    [InlineData("full")]
    [InlineData("dll")]
    public async Task FullOrDllWithoutVersion_IsRejected(string type)
    {
        var (result, h) = await SyncAsync([new CatalogItemDto { Id = 1, Name = "M", Type = type, CurrentVersion = " " }]);
        await using var _ = h;
        Assert.Equal(CatalogSyncStatus.InvalidResponse, result.Status);
        Assert.Contains("ModVersion", result.ErrorMessage);
    }

    [Theory]
    [InlineData("full")]
    [InlineData("dll")]
    public async Task FullOrDllWithoutDownloadLink_IsRejected(string type)
    {
        var (result, h) = await SyncAsync([new CatalogItemDto { Id = 1, Name = "M", Type = type, CurrentVersion = "1" }], tweak: x =>
            x.Api.Setup(a => a.BuildModDownloadUrl(1, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>())).Returns(" "));
        await using var _ = h;
        Assert.Equal(CatalogSyncStatus.InvalidResponse, result.Status);
        Assert.Contains("linku", result.ErrorMessage);
        Assert.Equal(0, h.ApplyCount);
    }

    [Fact]
    public async Task CatalogShrinkingBelowHalfOfLocal_IsRejected()
    {
        var local = Enumerable.Range(1, 10).Select(SyncHarness.LocalMod).ToList();
        var (result, h) = await SyncAsync(Enumerable.Range(1, 4).Select(i => SyncHarness.Full(i)), local);
        await using var _ = h;
        Assert.Equal(CatalogSyncStatus.OfflineUsingCache, result.Status);
        Assert.Contains("spadek", result.ErrorMessage);
        Assert.Equal(10, h.Local.Count);
        Assert.Equal(0, h.ApplyCount);
    }

    [Fact]
    public async Task CatalogShrinkingToExactlyHalfOfLocal_IsAccepted()
    {
        var local = Enumerable.Range(1, 10).Select(SyncHarness.LocalMod).ToList();
        var (result, h) = await SyncAsync(Enumerable.Range(1, 5).Select(i => SyncHarness.Full(i)), local);
        await using var _ = h;
        Assert.Equal(CatalogSyncStatus.Updated, result.Status);
        Assert.Equal(5, h.Local.Count);
    }

    [Fact]
    public async Task SmallLocalCatalog_SingleEntryIsNeverAShrinkage()
    {
        var local = new List<ModConfiguration> { SyncHarness.LocalMod(1), SyncHarness.LocalMod(2), SyncHarness.LocalMod(3) };
        var (result, h) = await SyncAsync([SyncHarness.Full(1), SyncHarness.Full(2)], local);
        await using var _ = h;
        Assert.Equal(CatalogSyncStatus.Updated, result.Status);
    }

    [Fact]
    public async Task EmptyCatalogWithLocalData_NeverWipesLocalCatalog()
    {
        var local = new List<ModConfiguration> { SyncHarness.LocalMod(1) };
        var (result, h) = await SyncAsync([], local);
        await using var _ = h;
        Assert.Equal(CatalogSyncStatus.OfflineUsingCache, result.Status);
        Assert.Equal(0, h.ApplyCount);
        Assert.Equal("EMPTY_RESPONSE", ReadCode(h));
    }

    [Fact]
    public async Task InvalidCatalogWithoutLocalData_IsInvalidResponseAndNotApplied()
    {
        var (result, h) = await SyncAsync([SyncHarness.Full(1), SyncHarness.Full(1)]);
        await using var _ = h;
        Assert.Equal(CatalogSyncStatus.InvalidResponse, result.Status);
        Assert.False(result.IsSuccess);
        Assert.Equal("INVALID_RESPONSE", ReadCode(h));
    }

    private static string? ReadCode(SyncHarness h)
    {
        using var cmd = h.Db.GetConnection().CreateCommand();
        cmd.CommandText = "SELECT last_error_code FROM sync_state WHERE key = 'catalog.config';";
        return cmd.ExecuteScalar() as string;
    }
}
