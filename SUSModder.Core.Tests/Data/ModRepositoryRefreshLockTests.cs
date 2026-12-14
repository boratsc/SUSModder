using System.Reflection;
using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;

namespace SUSModder.Core.Tests.Data;

public class ModRepositoryRefreshLockTests
{
    [Fact]
    public async Task Refresh_NonEmptyCatalog_HoldsSemaphoreDuringFetch_AndDoesNotReenterIt()
    {
        var path = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"), "catalog.db");
        var db = new DatabaseService(path);
        var api = new Mock<ISUSModderApiClient>(MockBehavior.Strict);
        var repo = new ModRepository(db, api.Object);
        var gate = GetRefreshLock(repo);
        int? countDuringFetch = null;
        api.Setup(x => x.GetCatalogAsModConfigurationsAsync(It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                // Asercja w callbacku zostałaby połknięta przez FetchFromApiAsync - zapisujemy stan.
                countDuringFetch = gate.CurrentCount;
                return Task.FromResult(new List<ModConfiguration> { new() { Id = 1 } });
            });

        try
        {
            // No schema: applying reaches GetAllMods and fails before legacy HTTP access.
            var refresh = repo.RefreshFromApiAsync();
            Assert.Same(refresh, await Task.WhenAny(refresh, Task.Delay(TimeSpan.FromSeconds(3))));
            Assert.False(await refresh);
            Assert.Equal(0, countDuringFetch);
            Assert.Equal(1, gate.CurrentCount);
            api.Verify(x => x.GetCatalogAsModConfigurationsAsync(It.IsAny<CancellationToken>()), Times.Once);
        }
        finally
        {
            await db.DisposeAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(Path.GetDirectoryName(path)!, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task EmptyCatalog_LeavesDatabaseUntouched_AndReleasesSemaphore()
    {
        var path = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"), "catalog.db");
        var db = new DatabaseService(path);
        var api = new Mock<ISUSModderApiClient>(MockBehavior.Strict);
        api.Setup(x => x.GetCatalogAsModConfigurationsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<ModConfiguration>());
        var repo = new ModRepository(db, api.Object);

        try
        {
            Assert.False(await repo.RefreshFromApiAsync());
            Assert.False(await repo.ApplyRemoteCatalogAsync(new List<ModConfiguration>()));
            Assert.Equal(1, GetRefreshLock(repo).CurrentCount);
            Assert.False(File.Exists(path));
            api.Verify(x => x.GetCatalogAsModConfigurationsAsync(It.IsAny<CancellationToken>()), Times.Once);
        }
        finally
        {
            await db.DisposeAsync();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(Path.GetDirectoryName(path)!, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static SemaphoreSlim GetRefreshLock(ModRepository repo) =>
        (SemaphoreSlim)typeof(ModRepository).GetField("_refreshLock", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(repo)!;
}
