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

    [Fact]
    public void Confirm_Sync_PassesMessageThenTitleAndReturnsHostResult()
    {
        var calls = new List<(string Message, string Title)>();
        var service = new UserInteractionService(
            (message, title) => { calls.Add((message, title)); return Task.FromResult(true); },
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            (_, _) => Task.FromResult<string?>(null),
            (_, _) => Task.FromResult<string?>(null));

        var result = service.Confirm("Delete mod? (PL)", "Confirm (EN)");

        Assert.True(result);
        Assert.Equal(new[] { ("Delete mod? (PL)", "Confirm (EN)") }, calls);
    }

    [Fact]
    public async Task ShowConfirmAsync_PassesMessageThenTitleAndReturnsHostResult()
    {
        var calls = new List<(string Message, string Title)>();
        var service = new UserInteractionService(
            (message, title) => { calls.Add((message, title)); return Task.FromResult(false); },
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            (_, _) => Task.FromResult<string?>(null),
            (_, _) => Task.FromResult<string?>(null));

        var result = await service.ShowConfirmAsync("Czy usunąć? (PL)", "Confirm (EN)");

        Assert.False(result);
        Assert.Equal(new[] { ("Czy usunąć? (PL)", "Confirm (EN)") }, calls);
    }

    [Fact]
    public void ShowError_Sync_PassesMessageThenTitleToHost()
    {
        var calls = new List<(string Message, string Title)>();
        var service = new UserInteractionService(
            (_, _) => Task.FromResult(false),
            (_, _) => Task.CompletedTask,
            (message, title) => { calls.Add((message, title)); return Task.CompletedTask; },
            (_, _) => Task.FromResult<string?>(null),
            (_, _) => Task.FromResult<string?>(null));

        service.ShowError("Błąd zapisu (PL)", "Error (EN)");

        Assert.Equal(new[] { ("Błąd zapisu (PL)", "Error (EN)") }, calls);
    }

    [Fact]
    public async Task ShowErrorAsync_PassesMessageThenTitleToHost()
    {
        var calls = new List<(string Message, string Title)>();
        var service = new UserInteractionService(
            (_, _) => Task.FromResult(false),
            (_, _) => Task.CompletedTask,
            (message, title) => { calls.Add((message, title)); return Task.CompletedTask; },
            (_, _) => Task.FromResult<string?>(null),
            (_, _) => Task.FromResult<string?>(null));

        await service.ShowErrorAsync("Nie udało się (PL)", "Error (EN)");

        Assert.Equal(new[] { ("Nie udało się (PL)", "Error (EN)") }, calls);
    }

    [Fact]
    public void Prompt_Sync_PassesMessageThenTitleAndReturnsHostResult()
    {
        var calls = new List<(string Message, string Title)>();
        var service = new UserInteractionService(
            (_, _) => Task.FromResult(false),
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            (message, title) => { calls.Add((message, title)); return Task.FromResult<string?>("input (PL)"); },
            (_, _) => Task.FromResult<string?>(null));

        var result = service.Prompt("Podaj nazwę (PL)", "Prompt (EN)");

        Assert.Equal("input (PL)", result);
        Assert.Equal(new[] { ("Podaj nazwę (PL)", "Prompt (EN)") }, calls);
    }

    [Fact]
    public async Task ShowPromptAsync_PassesMessageThenTitleAndReturnsHostResult()
    {
        var calls = new List<(string Message, string Title)>();
        var service = new UserInteractionService(
            (_, _) => Task.FromResult(false),
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            (message, title) => { calls.Add((message, title)); return Task.FromResult<string?>(null); },
            (_, _) => Task.FromResult<string?>(null));

        var result = await service.ShowPromptAsync("Podaj hasło (PL)", "Prompt (EN)");

        Assert.Null(result);
        Assert.Equal(new[] { ("Podaj hasło (PL)", "Prompt (EN)") }, calls);
    }

    [Fact]
    public void SelectFile_Sync_PassesFilterThenInitialDirectoryAndReturnsHostResult()
    {
        var calls = new List<(string Filter, string InitialDirectory)>();
        var service = new UserInteractionService(
            (_, _) => Task.FromResult(false),
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            (_, _) => Task.FromResult<string?>(null),
            (filter, initial) => { calls.Add((filter, initial)); return Task.FromResult<string?>(@"C:\picked.zip"); });

        var result = service.SelectFile("Archives (*.zip)|*.zip (PL)", @"C:\Games\Among Us (PL)");

        Assert.Equal(@"C:\picked.zip", result);
        Assert.Equal(new[] { ("Archives (*.zip)|*.zip (PL)", @"C:\Games\Among Us (PL)") }, calls);
    }

    [Fact]
    public async Task ShowSelectFileDialogAsync_PassesFilterThenInitialDirectoryAndReturnsHostResult()
    {
        var calls = new List<(string Filter, string InitialDirectory)>();
        var service = new UserInteractionService(
            (_, _) => Task.FromResult(false),
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            (_, _) => Task.FromResult<string?>(null),
            (filter, initial) => { calls.Add((filter, initial)); return Task.FromResult<string?>(null); });

        var result = await service.ShowSelectFileDialogAsync("Installer (*.exe)|*.exe (PL)", @"D:\Temp (EN)");

        Assert.Null(result);
        Assert.Equal(new[] { ("Installer (*.exe)|*.exe (PL)", @"D:\Temp (EN)") }, calls);
    }

    [Fact]
    public void DefaultArguments_AreForwardedAsEmptyStrings()
    {
        var confirmCalls = new List<(string Message, string Title)>();
        var promptCalls = new List<(string Message, string Title)>();
        var fileCalls = new List<(string Filter, string InitialDirectory)>();
        var service = new UserInteractionService(
            (message, title) => { confirmCalls.Add((message, title)); return Task.FromResult(true); },
            (_, _) => Task.CompletedTask,
            (_, _) => Task.CompletedTask,
            (message, title) => { promptCalls.Add((message, title)); return Task.FromResult<string?>(null); },
            (filter, initial) => { fileCalls.Add((filter, initial)); return Task.FromResult<string?>(null); });

        service.Confirm("msg");
        service.Prompt("prompt");
        service.SelectFile("filter");

        Assert.Equal(new[] { ("msg", "") }, confirmCalls);
        Assert.Equal(new[] { ("prompt", "") }, promptCalls);
        Assert.Equal(new[] { ("filter", "") }, fileCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HostFailure_PropagatesThroughSyncAndAsyncCalls(bool async)
    {
        var expected = new InvalidOperationException("host failure");
        var service = new UserInteractionService(
            (_, _) => throw expected,
            (_, _) => throw expected,
            (_, _) => throw expected,
            (_, _) => throw expected,
            (_, _) => throw expected);

        Assert.Same(expected, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            async ? service.ShowConfirmAsync("m", "t") : Task.Run(() => service.Confirm("m", "t"))));
        Assert.Same(expected, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            async ? service.ShowErrorAsync("m", "t") : Task.Run(() => service.ShowError("m", "t"))));
        Assert.Same(expected, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            async ? service.ShowPromptAsync("m", "t") : Task.Run(() => service.Prompt("m", "t"))));
        Assert.Same(expected, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            async ? service.ShowSelectFileDialogAsync("f", "d") : Task.Run(() => service.SelectFile("f", "d"))));
    }
}
