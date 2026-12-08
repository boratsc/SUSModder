using SUSModder.Core.Services;
using Xunit;

namespace SUSModder.Core.Tests.Services;

public sealed class UserInteractionServiceTests
{
    [Fact]
    public async Task ShowInfo_SyncAndAsync_PassTitleBeforeMessageToHost()
    {
        var calls = new List<(string Title, string Message)>();
        var service = new UserInteractionService(
            (_, _) => Task.FromResult(false),
            (title, message) => { calls.Add((title, message)); return Task.CompletedTask; },
            (_, _) => Task.CompletedTask,
            (_, _) => Task.FromResult<string?>(null),
            (_, _) => Task.FromResult<string?>(null));

        service.ShowInfo("sync message", "sync title");
        await service.ShowInfoAsync("async message", "async title");

        Assert.Equal(new[] { ("sync title", "sync message"), ("async title", "async message") }, calls);
    }
}
