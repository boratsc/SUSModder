using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace SUSModder.Tests.ViewModels;

public sealed class InstallationConcurrencyWiringTests
{
    private static string DirectoryPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "SUSModder.sln")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        return Path.Combine(directory!.FullName, "SUSModder", "ViewModels");
    }

    private static string Method(string source, string start, string end)
    {
        int first = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(first >= 0);
        int last = source.IndexOf(end, first + start.Length, StringComparison.Ordinal);
        Assert.True(last > first);
        return source[first..last];
    }

    [Fact]
    public void CounterMutationsAreInterlockedAcrossAllViewModelParts()
    {
        var sources = Directory.GetFiles(DirectoryPath(), "MainWindowViewModel*.cs")
            .Select(File.ReadAllText).ToArray();
        var references = sources.SelectMany(s => s.Split('\n'))
            .Where(line => line.Contains("_activeInstallationsCount", StringComparison.Ordinal))
            .ToArray();
        Assert.Equal(3, references.Count(line => line.Contains("Interlocked.Increment(ref _activeInstallationsCount)", StringComparison.Ordinal)));
        Assert.Equal(3, references.Count(line => line.Contains("Interlocked.Decrement(ref _activeInstallationsCount)", StringComparison.Ordinal)));
        Assert.DoesNotContain(references, line => Regex.IsMatch(line, @"(?:\+\+|--)\s*_activeInstallationsCount|_activeInstallationsCount\s*(?:\+\+|--|[+*/%-]=|=(?!=))") && !line.Contains("private int _activeInstallationsCount = 0", StringComparison.Ordinal));
    }

    [Fact]
    public void InstallationGuardIsSetBeforeAwaitAndClearedInFinally()
    {
        var source = File.ReadAllText(Path.Combine(DirectoryPath(), "MainWindowViewModel.ModOperations.cs"));
        var method = Method(source, "internal async Task<bool> InstallModItemAsync(", "private async Task InstallWithVersionSelection()");

        // Check-then-set musi być ATOMOWY i NA WĄTKU UI: obie operacje w jednym
        // Dispatcher.UIThread.InvokeAsync przed try (metoda bywa wołana z wątku puli przez bulk).
        int dispatch = method.IndexOf("await Dispatcher.UIThread.InvokeAsync", StringComparison.Ordinal);
        int tryBlock = method.IndexOf("try\n", StringComparison.Ordinal);
        if (tryBlock < 0) tryBlock = method.IndexOf("try\r\n", StringComparison.Ordinal);
        Assert.True(dispatch >= 0 && dispatch < tryBlock);
        var dispatched = method[dispatch..tryBlock];
        Assert.Contains("if (currentSelectedMod.IsInstalling)", dispatched);
        Assert.Contains("currentSelectedMod.IsInstalling = true;", dispatched);

        // Reset w finally, dekrement licznika tylko gdy inkrementowano.
        int finallyBlock = method.IndexOf("finally", StringComparison.Ordinal);
        int reset = method.IndexOf("currentSelectedMod.IsInstalling = false;", StringComparison.Ordinal);
        Assert.True(finallyBlock > tryBlock && reset > finallyBlock);
        Assert.Contains("if (counted)", method[finallyBlock..]);
    }

    [Fact]
    public void InstallSpecificVersionGuardIsAtomicOnUiThreadAndCounterInsideTry()
    {
        var source = File.ReadAllText(Path.Combine(DirectoryPath(), "MainWindowViewModel.ModOperations.cs"));
        var method = Method(source, "private async Task InstallSpecificVersionAsync(", "private async Task<ModInstallResult> InstallEpicModAsync(");

        int dispatch = method.IndexOf("await Dispatcher.UIThread.InvokeAsync", StringComparison.Ordinal);
        int tryBlock = method.IndexOf("try\n", StringComparison.Ordinal);
        if (tryBlock < 0) tryBlock = method.IndexOf("try\r\n", StringComparison.Ordinal);
        Assert.True(dispatch >= 0 && dispatch < tryBlock);
        var dispatched = method[dispatch..tryBlock];
        Assert.Contains("if (modItem.IsInstalling)", dispatched);
        Assert.Contains("modItem.IsInstalling = true;", dispatched);

        // Inkrement licznika wewnątrz try (za try), dekrement w finally tylko gdy counted.
        int increment = method.IndexOf("Interlocked.Increment(ref _activeInstallationsCount)", StringComparison.Ordinal);
        Assert.True(increment > tryBlock);
        int finallyBlock = method.IndexOf("finally", StringComparison.Ordinal);
        Assert.True(finallyBlock > increment);
        Assert.Contains("if (counted)", method[finallyBlock..]);
        Assert.Contains("modItem.IsInstalling = false;", method[finallyBlock..]);
    }

    [Fact]
    public void RefreshSnapshotsOnUiThreadBeforeBackgroundWork()
    {
        var source = File.ReadAllText(Path.Combine(DirectoryPath(), "MainWindowViewModel.Helpers.cs"));
        var method = Method(source, "private async Task RefreshModsListAsync(", "public async Task RefreshAfterSettingsChangeAsync()");
        int snapshot = method.IndexOf("var modsSnapshot = await Dispatcher.UIThread.InvokeAsync(() => Mods.ToList());", StringComparison.Ordinal);
        int task = method.IndexOf("_ = Task.Run(async () =>", StringComparison.Ordinal);
        int end = method.IndexOf("// Odśwież licznik dostępnych aktualizacji", task, StringComparison.Ordinal);
        Assert.True(snapshot >= 0 && task > snapshot && end > task);
        var background = method[task..end];
        Assert.Contains("foreach (var mod in modsSnapshot)", background);
        Assert.DoesNotContain("Mods.ToList()", background);
    }
}
