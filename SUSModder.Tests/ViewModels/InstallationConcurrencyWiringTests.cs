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
        // Jedyne mutacje licznika są w EnterInstallation/ExitInstallation (razem z InstallActivity).
        Assert.Equal(1, references.Count(line => line.Contains("Interlocked.Increment(ref _activeInstallationsCount)", StringComparison.Ordinal)));
        Assert.Equal(1, references.Count(line => line.Contains("Interlocked.Decrement(ref _activeInstallationsCount)", StringComparison.Ordinal)));
        var lines = sources.SelectMany(src => src.Split('\n')).ToArray();
        Assert.Equal(1, lines.Count(line => line.Contains("InstallActivity.Enter()", StringComparison.Ordinal)));
        Assert.Equal(1, lines.Count(line => line.Contains("InstallActivity.Exit()", StringComparison.Ordinal)));
        Assert.DoesNotContain(references, line => Regex.IsMatch(line, @"(?:\+\+|--)\s*_activeInstallationsCount|_activeInstallationsCount\s*(?:\+\+|--|[+*/%-]=|=(?!=))") && !line.Contains("private int _activeInstallationsCount = 0", StringComparison.Ordinal));
    }

    // SUS-49: atomowy check-then-set na wątku UI (rezerwacja + IsInstalling + licznik w jednym InvokeAsync) i sprzątanie
    // w finally robi OperationRunner; zachowanie sprawdzają SUSModder.Core.Tests/Utilities/OperationRunnerTests,
    // a wątek UI zapewnia delegat Dispatcher.UIThread.InvokeAsync w MainWindowViewModel.Operations.
    [Theory]
    [InlineData("internal async Task<bool> InstallModItemAsync(", "private async Task InstallWithVersionSelection()", "currentSelectedMod")]
    [InlineData("private async Task InstallSpecificVersionAsync(", "private async Task<ModInstallResult> InstallEpicModAsync(", "modItem")]
    public void InstallGoesThroughTheRunnerBeforeAnyWorkAndIsCounted(string start, string end, string mod)
    {
        var source = File.ReadAllText(Path.Combine(DirectoryPath(), "MainWindowViewModel.ModOperations.cs"));
        var method = Method(source, start, end);

        int run = method.IndexOf($"await Operations.RunAsync(new ModItemOperationTarget({mod})", StringComparison.Ordinal);
        int tryBlock = method.IndexOf("try\n", StringComparison.Ordinal);
        if (tryBlock < 0) tryBlock = method.IndexOf("try\r\n", StringComparison.Ordinal);
        Assert.True(run >= 0 && run < tryBlock);
        Assert.Contains("CountsAsInstallation = true", method[run..tryBlock]);
        // Ręczne flagi, rezerwacja i licznik zniknęły z metody (jedno miejsce: runner).
        Assert.DoesNotContain("TryReserveModOperation(", method);
        Assert.DoesNotContain("ReleaseModOperation(", method);
        Assert.DoesNotContain("EnterInstallation();", method);
        Assert.DoesNotContain("ExitInstallation();", method);
        Assert.DoesNotContain("IsInstalling = ", method);
    }

    [Fact]
    public void ViewModelRunnerMarshalsCardWritesToTheUiThreadAndUsesTheSharedCounter()
    {
        var source = File.ReadAllText(Path.Combine(DirectoryPath(), "MainWindowViewModel.cs"));
        var runner = Method(source, "private SUSModder.Core.Utilities.OperationRunner Operations", "AppDiagnostics.Write);");
        Assert.Contains("Dispatcher.UIThread.InvokeAsync(action)", runner);
        Assert.Contains("_modReservations", runner);
        Assert.Contains("EnterInstallation", runner);
        Assert.Contains("ExitInstallation", runner);
    }

    // SUS-49 C6: kolejka bulk woła instalację bez post-flow i ma pokazać tylko podsumowanie.
    [Fact]
    public void FailurePanelIsShownOnlyForInteractiveInstall()
    {
        var source = File.ReadAllText(Path.Combine(DirectoryPath(), "MainWindowViewModel.ModOperations.cs"));
        var method = Method(source, "internal async Task<bool> InstallModItemAsync(", "private async Task InstallWithVersionSelection()");
        Assert.Contains("else if (!success && showPostInstallFlow)", method);
        Assert.Contains("OnBusy = showPostInstallFlow", method);
    }

    [Fact]
    public void SharedUpdateGoesThroughTheRunnerAndRollsBackInsideTheReservation()
    {
        // SUS-49 etap 4: interaktywna, automatyczna i zbiorcza aktualizacja wchodzą tą samą obwiednią.
        // Rezerwacja, blokada karty i licznik w runnerze (zachowanie: OperationRunnerTests.IgnoreTargetBusy_*);
        // cofnięcie konfiguracji (FailAsync) jest w rdzeniu, czyli w ciele operacji, przed zwolnieniem rezerwacji.
        var source = File.ReadAllText(Path.Combine(DirectoryPath(), "MainWindowViewModel.Updates.cs"));
        var envelope = Method(source, "private async Task<bool> UpdateSingleModWithDialogAsync(", "private async Task<bool> UpdateModCoreAsync(");
        Assert.Contains("await Operations.RunAsync(new ModItemOperationTarget(modItem)", envelope);
        Assert.Contains("CountsAsInstallation = true", envelope);
        Assert.Contains("IgnoreTargetBusy = true", envelope);
        Assert.Contains("ShowProgress = progressDialog == null", envelope);
        Assert.Contains("OnBusy = () => RecordFailure(\"Updates.ModBusy\")", envelope);
        Assert.Contains("UpdateModCoreAsync(modItem, progressDialog,", envelope);
        Assert.Contains("After = _ => ShowPendingDllDialogsIfNeeded()", envelope);

        var core = Method(source, "private async Task<bool> UpdateModCoreAsync(", "private void UpdateModProgress(");
        Assert.Contains("await FailAsync(_localizationService.Get(\"Updates.TransactionNotStarted\"));", core);
        // Rdzeń nie zarządza ani rezerwacją, ani licznikiem, ani flagą karty: robi to wyłącznie runner.
        Assert.DoesNotContain("EnterInstallation(", core);
        Assert.DoesNotContain("ExitInstallation(", core);
        Assert.DoesNotContain("_modReservations", core);
        Assert.DoesNotContain("IsInstalling =", core);
    }

    [Fact]
    public void RefreshSnapshotsOnUiThreadBeforeBackgroundWork()
    {
        var source = File.ReadAllText(Path.Combine(DirectoryPath(), "MainWindowViewModel.Helpers.cs"));
        var method = Method(source, "private async Task RefreshModsListAsync(", "public async Task RefreshAfterSettingsChangeAsync()");
        int snapshot = method.IndexOf("var modsSnapshot = await Dispatcher.UIThread.InvokeAsync(() => Mods.ToList());", StringComparison.Ordinal);
        int task = method.IndexOf("ModProbesTask = Task.Run(async () =>", StringComparison.Ordinal);
        int end = method.IndexOf("// Odśwież licznik dostępnych aktualizacji", task, StringComparison.Ordinal);
        Assert.True(snapshot >= 0 && task > snapshot && end > task);
        var background = method[task..end];
        Assert.Contains("foreach (var mod in modsSnapshot)", background);
        Assert.DoesNotContain("Mods.ToList()", background);
    }
}
