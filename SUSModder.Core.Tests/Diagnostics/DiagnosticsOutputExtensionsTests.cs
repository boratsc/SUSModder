using SUSModder.Core.Data;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.Models;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Diagnostics;

/// <summary>SUS-38 faza 1: błędy Core trafiają do IDiagnosticsOutput, a log nie zmienia przepływu.</summary>
public class DiagnosticsOutputExtensionsTests : IDisposable
{
    private readonly TempDirectory _temp = new("diag-ext");

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void TryWrite_SinkThrows_DoesNotPropagate()
    {
        var ex = Record.Exception(() => new ThrowingSink().TryWrite("x"));
        Assert.Null(ex);
    }

    [Fact]
    public void TryWrite_NullSink_DoesNotThrow()
    {
        IDiagnosticsOutput? sink = null;
        Assert.Null(Record.Exception(() => sink.TryWrite("x")));
    }

    [Fact]
    public async Task FavoriteModsRepository_StorageFailure_IsWrittenToDiagnostics()
    {
        await using var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var sink = new RecordingDiagnosticsOutput();
        var repo = new FavoriteModsRepository(db, sink);
        DropFavorites(db);

        var snapshot = repo.GetSnapshot();

        Assert.False(snapshot.IsLoaded);
        Assert.Contains(sink.Lines, l => l.Contains("[FavoriteModsRepository]") && l.Contains("Błąd odczytu"));
    }

    [Fact]
    public async Task FavoriteModsRepository_ThrowingSink_KeepsOriginalResult()
    {
        await using var db = await TestDatabase.CreateInitializedDatabaseAsync(_temp.Path);
        var repo = new FavoriteModsRepository(db, new ThrowingSink());
        DropFavorites(db);

        var snapshot = repo.GetSnapshot();

        Assert.False(snapshot.IsLoaded);
        Assert.Equal(FavoriteModsErrorCodes.StorageUnavailable, snapshot.ErrorCode);
    }

    private static void DropFavorites(DatabaseService db)
    {
        using var cmd = db.GetConnection().CreateCommand();
        cmd.CommandText = "DROP TABLE favorite_mods;";
        cmd.ExecuteNonQuery();
    }

    private sealed class ThrowingSink : IDiagnosticsOutput
    {
        public void Write(string line) => throw new InvalidOperationException("sink down");
    }
}
