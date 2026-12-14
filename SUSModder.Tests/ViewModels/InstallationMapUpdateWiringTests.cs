using System;
using System.IO;
using Xunit;

namespace SUSModder.Tests.ViewModels;

public sealed class InstallationMapUpdateWiringTests
{
    [Theory]
    [InlineData("private async Task SaveDontShowPostInstallDialogAsync", "installPath", "installMap.FullMod.DontShowPostInstallDialog = true;")]
    [InlineData("public async Task ToggleAutoUpdateAsync", "modItem.InstallPath", "installMap.FullMod.AutoUpdateEnabled = enabled;")]
    public void MapChangesUseLockedMutation(string signature, string path, string assignment)
    {
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.ModOperations.cs"));
        var start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0);
        var end = source.IndexOf("\n        }", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var method = source[start..end];
        var update = method.IndexOf($"UpdateInstallationMapAsync({path}, installMap =>", StringComparison.Ordinal);
        var guard = method.IndexOf("if (installMap.FullMod == null)", StringComparison.Ordinal);
        var change = method.IndexOf(assignment, StringComparison.Ordinal);
        var finish = method.IndexOf("return true;", StringComparison.Ordinal);
        Assert.True(update >= 0 && update < guard && guard < change && change < finish);
        Assert.Contains("return false;", method[guard..change]);
        Assert.DoesNotContain("LoadInstallationMapAsync", method);
        Assert.DoesNotContain("SaveInstallationMapAsync", method);
    }

    [Fact]
    public void InstalledVersionStateIsPersistedInsideTransactionThroughCoreHelper()
    {
        // Mutacja mapy (z blokadą) żyje w Core: InstalledVersionState.PersistAndVerifyAsync.
        var source = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "ViewModels", "MainWindowViewModel.ModOperations.cs"));
        var persist = source[source.IndexOf("private async Task PersistInstalledVersionStateAsync", StringComparison.Ordinal)..];
        Assert.Contains("InstalledVersionState.PersistAndVerifyAsync(", persist[..persist.IndexOf("\n        }", StringComparison.Ordinal)]);

        // SUS-66: przypięcie wybranej wersji zapisane i sprawdzone w callbacku transakcji, przed
        // skasowaniem kopii; po zatwierdzeniu nie ma już osobnego zapisu.
        var start = source.IndexOf("private async Task InstallSpecificVersionAsync(", StringComparison.Ordinal);
        var method = source[start..source.IndexOf("private string InstallTransactionFailureMessage(", start, StringComparison.Ordinal)];
        var run = method.IndexOf(".RunAsync(target, async () =>", StringComparison.Ordinal);
        var owner = method.IndexOf("new ModInstallTransaction.ExpectedOwner(", StringComparison.Ordinal);
        var pin = method.IndexOf("return await InstalledVersionState.PersistAndVerifyAsync(", StringComparison.Ordinal);
        Assert.True(run >= 0 && run < pin && pin < owner);
        Assert.DoesNotContain("PersistInstalledVersionStateAsync(", method);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
