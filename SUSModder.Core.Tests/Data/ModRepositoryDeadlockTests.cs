using Moq;
using SUSModder.Core.Api;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;

namespace SUSModder.Core.Tests.Data;

public class ModRepositoryDeadlockTests
{
    [Fact]
    public async Task Bootstrap_DoesNotBlockSave_OrOverwriteConcurrentData()
    {
        var path = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"), "catalog.db");
        await using var db = new DatabaseService(path);
        await db.InitializeAsync();
        using (var cmd = db.GetConnection().CreateCommand())
        {
            cmd.CommandText = "DELETE FROM mods;";
            cmd.ExecuteNonQuery();
        }
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<List<ModConfiguration>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new Mock<ISUSModderApiClient>(MockBehavior.Strict);
        api.Setup(x => x.GetCatalogAsModConfigurationsAsync(It.IsAny<CancellationToken>()))
            .Returns(() => { entered.TrySetResult(); return gate.Task; });
        var repo = new ModRepository(db, api.Object);
        var load = Task.Run(repo.GetAllMods);
        Task? save = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            save = Task.Run(() => repo.SaveAllMods(new List<ModConfiguration>
            {
                new() { Id = 99, ModName = "Local", ModType = "full", InstallPath = "local-path" }
            }));
            await save.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            gate.TrySetResult(new List<ModConfiguration> { new() { Id = 99, ModName = "Remote", ModType = "full" }, new() { Id = 1, ModName = "Remote other", ModType = "full" } });
        }

        var mods = await load.WaitAsync(TimeSpan.FromSeconds(5));
        var local = Assert.Single(mods);
        Assert.Equal(99, local.Id);
        Assert.Equal("local-path", local.InstallPath);
        repo.ClearCache();
        Assert.Equal("local-path", Assert.Single(repo.GetAllMods()).InstallPath);
    }

    [Fact]
    public async Task NonEmptyDatabase_DoesNotFetchApi()
    {
        var path = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"), "catalog.db");
        await using var db = new DatabaseService(path);
        await db.InitializeAsync();
        using (var cmd = db.GetConnection().CreateCommand())
        {
            cmd.CommandText = "DELETE FROM mods;";
            cmd.ExecuteNonQuery();
        }
        var api = new Mock<ISUSModderApiClient>(MockBehavior.Strict);
        var repo = new ModRepository(db, api.Object);
        repo.SaveAllMods(new List<ModConfiguration> { new() { Id = 99, ModName = "Local", ModType = "full" } });
        repo.ClearCache();

        Assert.Equal(99, Assert.Single(repo.GetAllMods()).Id);
        api.Verify(x => x.GetCatalogAsModConfigurationsAsync(It.IsAny<CancellationToken>()), Times.Never);
    }
}
