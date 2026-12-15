using Microsoft.Data.Sqlite;
using SUSModder.Core.Data;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Data;

/// <summary>
/// SUS-72 (harmonogram i backoff synchronizacji): tabela sync_state z ETagiem, czasem ostatniego
/// sukcesu, licznikiem błędów i najwcześniejszą kolejną próbą.
/// </summary>
public class CatalogSyncStateRepositoryTests : IAsyncLifetime
{
    private static readonly DateTime T0 = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    private readonly TempDirectory _temp = new("sync-state");
    private DatabaseService _db = null!;
    private CatalogSyncStateRepository _repo = null!;

    public async ValueTask InitializeAsync()
    {
        _db = new DatabaseService(Path.Combine(_temp.Path, "susmodder.db"));
        await _db.InitializeAsync();
        _repo = new CatalogSyncStateRepository(_db);
    }

    public async ValueTask DisposeAsync()
    {
        await _db.DisposeAsync();
        SqliteConnection.ClearAllPools();
        _temp.Dispose();
    }

    private string? RawColumn(string key, string column)
    {
        using var cmd = _db.GetConnection().CreateCommand();
        cmd.CommandText = $"SELECT {column} FROM sync_state WHERE key = @k;";
        cmd.Parameters.AddWithValue("@k", key);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value);
    }

    private int RowCount(string key)
    {
        using var cmd = _db.GetConnection().CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM sync_state WHERE key = @k;";
        cmd.Parameters.AddWithValue("@k", key);
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    [Fact]
    public void Get_UnknownKey_ReturnsNull() => Assert.Null(_repo.Get("catalog"));

    [Fact]
    public void SaveSuccess_ThenGet_ReturnsAllFields()
    {
        _repo.SaveSuccess("catalog", "\"etag-1\"", "Mon, 01 Dec 2026 10:00:00 GMT", T0, schemaVersion: 3);

        var state = _repo.Get("catalog")!;

        Assert.Equal("catalog", state.Key);
        Assert.Equal("\"etag-1\"", state.ETag);
        Assert.Equal("Mon, 01 Dec 2026 10:00:00 GMT", state.LastModified);
        Assert.Equal(T0, state.LastSuccessUtc);
        Assert.Equal(DateTimeKind.Utc, state.LastSuccessUtc!.Value.Kind);
        Assert.Equal(0, state.FailureCount);
        Assert.Null(state.NextAllowedAttemptUtc);
        Assert.Equal(3, state.SchemaVersion);
    }

    [Fact]
    public void SaveSuccess_DefaultSchemaVersionIsZero()
    {
        _repo.SaveSuccess("catalog", null, null, T0);

        Assert.Equal(0, _repo.Get("catalog")!.SchemaVersion);
    }

    [Fact]
    public void SaveSuccess_NullEtagAndLastModified_AreReadAsNull()
    {
        _repo.SaveSuccess("catalog", null, null, T0);

        var state = _repo.Get("catalog")!;
        Assert.Null(state.ETag);
        Assert.Null(state.LastModified);
    }

    [Fact]
    public void SaveSuccess_Twice_KeepsOneRowWithTheNewerValues()
    {
        _repo.SaveSuccess("catalog", "e1", null, T0);
        _repo.SaveSuccess("catalog", "e2", null, T0.AddHours(1));

        Assert.Equal(1, RowCount("catalog"));
        var state = _repo.Get("catalog")!;
        Assert.Equal("e2", state.ETag);
        Assert.Equal(T0.AddHours(1), state.LastSuccessUtc);
    }

    [Fact]
    public void SaveSuccess_WithNullEtag_ErasesThePreviousEtag()
    {
        _repo.SaveSuccess("catalog", "e1", "lm", T0);

        _repo.SaveSuccess("catalog", null, null, T0.AddHours(1));

        var state = _repo.Get("catalog")!;
        Assert.Null(state.ETag);
        Assert.Null(state.LastModified);
    }

    [Fact]
    public void SaveSuccess_ResetsFailureCountAndBackoff()
    {
        _repo.SaveFailure("catalog", "http-500", T0, T0.AddMinutes(10));
        _repo.SaveFailure("catalog", "http-500", T0.AddMinutes(1), T0.AddMinutes(20));

        _repo.SaveSuccess("catalog", "e1", null, T0.AddMinutes(30));

        var state = _repo.Get("catalog")!;
        Assert.Equal(0, state.FailureCount);
        Assert.Null(state.NextAllowedAttemptUtc);
        Assert.Null(RawColumn("catalog", "last_error_code"));
    }

    [Fact]
    public void SaveFailure_FirstFailureOnNewKey_CreatesRowWithCountOneAndNoSuccess()
    {
        _repo.SaveFailure("catalog", "timeout", T0, T0.AddMinutes(5));

        var state = _repo.Get("catalog")!;
        Assert.Equal(1, state.FailureCount);
        Assert.Null(state.LastSuccessUtc);
        Assert.Null(state.ETag);
        Assert.Equal(T0.AddMinutes(5), state.NextAllowedAttemptUtc);
        Assert.Equal("timeout", RawColumn("catalog", "last_error_code"));
    }

    [Fact]
    public void SaveFailure_RepeatedFailures_IncrementTheCounter()
    {
        for (var i = 0; i < 4; i++)
            _repo.SaveFailure("catalog", "http-503", T0.AddMinutes(i), T0.AddMinutes(i + 5));

        Assert.Equal(4, _repo.Get("catalog")!.FailureCount);
    }

    [Fact]
    public void SaveFailure_KeepsEtagAndLastSuccessOfThePreviousSnapshot()
    {
        _repo.SaveSuccess("catalog", "e1", "lm", T0, schemaVersion: 2);

        _repo.SaveFailure("catalog", "http-500", T0.AddHours(2), T0.AddHours(3));

        var state = _repo.Get("catalog")!;
        Assert.Equal("e1", state.ETag);
        Assert.Equal("lm", state.LastModified);
        Assert.Equal(T0, state.LastSuccessUtc);
        Assert.Equal(2, state.SchemaVersion);
        Assert.Equal(1, state.FailureCount);
    }

    [Fact]
    public void SaveFailure_UpdatesBackoffAndErrorCodeToTheLatestAttempt()
    {
        _repo.SaveFailure("catalog", "http-500", T0, T0.AddMinutes(5));
        _repo.SaveFailure("catalog", "timeout", T0.AddMinutes(6), T0.AddMinutes(30));

        Assert.Equal(T0.AddMinutes(30), _repo.Get("catalog")!.NextAllowedAttemptUtc);
        Assert.Equal("timeout", RawColumn("catalog", "last_error_code"));
    }

    [Fact]
    public void SaveFailure_WithoutNextAttempt_ClearsTheBackoff()
    {
        _repo.SaveFailure("catalog", "http-500", T0, T0.AddMinutes(5));

        _repo.SaveFailure("catalog", "http-500", T0.AddMinutes(1), null);

        Assert.Null(_repo.Get("catalog")!.NextAllowedAttemptUtc);
    }

    [Fact]
    public void SaveFailure_NullErrorCode_IsStoredAsNull()
    {
        _repo.SaveFailure("catalog", null, T0, null);

        Assert.Null(RawColumn("catalog", "last_error_code"));
        Assert.Equal(1, _repo.Get("catalog")!.FailureCount);
    }

    [Fact]
    public void ClearFailure_ResetsCounterAndBackoffButKeepsSnapshotMetadata()
    {
        _repo.SaveSuccess("catalog", "e1", "lm", T0);
        _repo.SaveFailure("catalog", "http-500", T0.AddHours(1), T0.AddHours(2));

        _repo.ClearFailure("catalog");

        var state = _repo.Get("catalog")!;
        Assert.Equal(0, state.FailureCount);
        Assert.Null(state.NextAllowedAttemptUtc);
        Assert.Equal("e1", state.ETag);
        Assert.Equal(T0, state.LastSuccessUtc);
        Assert.Null(RawColumn("catalog", "last_error_code"));
    }

    [Fact]
    public void ClearFailure_UnknownKey_DoesNotCreateARow()
    {
        _repo.ClearFailure("catalog");

        Assert.Null(_repo.Get("catalog"));
        Assert.Equal(0, RowCount("catalog"));
    }

    [Fact]
    public void Keys_AreIndependent()
    {
        _repo.SaveSuccess("catalog", "e-cat", null, T0);
        _repo.SaveFailure("icons", "http-500", T0, T0.AddMinutes(5));

        Assert.Equal(0, _repo.Get("catalog")!.FailureCount);
        Assert.Equal(1, _repo.Get("icons")!.FailureCount);
        Assert.Null(_repo.Get("icons")!.ETag);
    }

    [Fact]
    public void LocalKindTimestamp_IsReadBackAsTheSameInstant()
    {
        var local = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Local);

        _repo.SaveSuccess("catalog", null, null, local);

        Assert.Equal(local.ToUniversalTime(), _repo.Get("catalog")!.LastSuccessUtc!.Value.ToUniversalTime());
    }

    [Fact]
    public void Timestamps_AreStoredInRoundTripFormat()
    {
        _repo.SaveSuccess("catalog", null, null, T0);

        Assert.Equal("2026-12-01T10:00:00.0000000Z", RawColumn("catalog", "last_success_utc"));
    }

    [Fact]
    public void Constructor_NullDatabase_Throws() =>
        Assert.Throws<ArgumentNullException>(() => new CatalogSyncStateRepository(null!));
}
