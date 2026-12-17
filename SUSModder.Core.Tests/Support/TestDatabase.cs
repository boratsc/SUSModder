using SUSModder.Core.Data;

namespace SUSModder.Core.Tests.Support;

internal static class TestDatabase
{
    public static async Task<DatabaseService> CreateInitializedDatabaseAsync(string root, string? dbPath = null)
    {
        var db = new DatabaseService(dbPath ?? Path.Combine(root, Guid.NewGuid().ToString("N"), "susmodder.db"));
        await db.InitializeAsync();
        return db;
    }
}
