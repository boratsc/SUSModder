using System;
using System.IO;
using Xunit;

namespace SUSModder.Tests.ViewModels;

public sealed class FullModUpdateGuardTests
{
    private static string Source(string file)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "SUSModder.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory!.FullName, "SUSModder", "ViewModels", file));
    }

    [Fact]
    public void GuardPrecedesManualAndSharedUpdateWork()
    {
        var manual = Source("MainWindowViewModel.ModOperations.cs");
        manual = manual[manual.IndexOf("private async void Update()", StringComparison.Ordinal)..];
        Assert.True(manual.IndexOf("BlockInstalledModUpdate()", StringComparison.Ordinal) < manual.IndexOf("new ConfigService()", StringComparison.Ordinal));
        Assert.Contains("if (BlockInstalledModUpdate())\n                return;", manual.Replace("\r\n", "\n"));

        var shared = Source("MainWindowViewModel.Updates.cs");
        shared = shared[shared.IndexOf("private async Task<bool> UpdateSingleModWithDialogAsync(", StringComparison.Ordinal)..];
        Assert.Contains("if (BlockInstalledModUpdate())\n                return false;", shared.Replace("\r\n", "\n"));
        Assert.True(shared.IndexOf("BlockInstalledModUpdate(", StringComparison.Ordinal) < shared.IndexOf("new ConfigService()", StringComparison.Ordinal));
    }

    [Fact]
    public void GuardBlocksInstalledFullAndUnknownTypesAndUsesLocalizedMessage()
    {
        var source = Source("MainWindowViewModel.Updates.cs");
        Assert.Contains("private bool BlockInstalledModUpdate()", source);
        Assert.Contains("Updates.FullModTemporarilyUnavailable", source);
        Assert.Contains("return await UpdateSingleModWithDialogAsync(", source);
        Assert.Contains("await UpdateSingleModWithDialogAsync(", Source("MainWindowViewModel.BulkOperations.cs"));
    }
}
