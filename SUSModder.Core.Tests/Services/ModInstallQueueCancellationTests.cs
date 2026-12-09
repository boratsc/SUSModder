using SUSModder.Core.Services;
using Xunit;

namespace SUSModder.Core.Tests.Services;

public sealed class ModInstallQueueCancellationTests
{
    [Fact]
    public async Task CancellationDuringLastItem_Propagates()
    {
        using var cts = new CancellationTokenSource();
        var items = new[] { new ModQueueItem { ModId = 1, ModName = "test", Operation = ModQueueOperation.Install } };
        var queue = new ModInstallQueue();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queue.RunAsync(items, (_, token) =>
        {
            cts.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new ModInstallQueueItemResult { ModName = "test", Success = true });
        }, cancellationToken: cts.Token));
    }

    [Fact]
    public async Task CancellationDuringFirstItem_DoesNotStartRemainingItems()
    {
        using var cts = new CancellationTokenSource();
        var items = Enumerable.Range(1, 3)
            .Select(id => new ModQueueItem { ModId = id, ModName = $"mod-{id}" }).ToArray();
        var processed = new List<int>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ModInstallQueue().RunAsync(items, (item, token) =>
        {
            processed.Add(item.ModId);
            cts.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new ModInstallQueueItemResult { ModName = item.ModName, Success = true });
        }, cancellationToken: cts.Token));

        Assert.Equal(new[] { 1 }, processed);
    }

    [Fact]
    public async Task UnrelatedCancellation_IsRecordedAndNextItemRuns()
    {
        var items = new[]
        {
            new ModQueueItem { ModId = 1, ModName = "one" },
            new ModQueueItem { ModId = 2, ModName = "two" }
        };
        var queue = new ModInstallQueue();
        var results = await queue.RunAsync(items, (item, _) => item.ModId == 1
            ? Task.FromException<ModInstallQueueItemResult>(new OperationCanceledException("other"))
            : Task.FromResult(new ModInstallQueueItemResult { ModName = item.ModName, Success = true }));

        Assert.False(results[0].Success);
        Assert.Equal("other", results[0].ErrorMessage);
        Assert.True(results[1].Success);
    }

    [Fact]
    public async Task CancellationBeforeStart_DoesNotProcessAnyItems()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var calls = 0;
        var queue = new ModInstallQueue();
        var items = new[] { new ModQueueItem { ModId = 1, ModName = "one" } };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => queue.RunAsync(items, (item, _) =>
        {
            calls++;
            return Task.FromResult(new ModInstallQueueItemResult { ModName = item.ModName });
        }, cancellationToken: cts.Token));
        Assert.Equal(0, calls);
    }
}
