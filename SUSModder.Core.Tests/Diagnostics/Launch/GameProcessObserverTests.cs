using System.Diagnostics;
using SUSModder.Core.Diagnostics.Launch;

namespace SUSModder.Core.Tests.Diagnostics.Launch;

/// <summary>
/// SUS-72: obserwator procesu gry (restart bootstrappera Unity/BepInEx, wczesne wyjście, timeout pojawienia się).
/// Nie zależy od prawdziwej gry: szukamy procesu po nazwie, więc "gra, która się restartuje" to proces testowy
/// (zawsze działa), a "gra, której nie ma" to losowa nazwa. Okna czasowe są rzędu sekundy.
/// </summary>
public sealed class GameProcessObserverTests
{
    private static string MissingName() => "sus-no-such-process-" + Guid.NewGuid().ToString("N");

    /// <summary>Proces, który już się zakończył (<c>dotnet --version</c>); pominięcie, gdy hosta dotnet nie ma w PATH.</summary>
    private static async Task<Process> ExitedProcessAsync()
    {
        Process process;
        try
        {
            process = Process.Start(new ProcessStartInfo(
                System.Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", "--version")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            })!;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Assert.Skip("Wymaga hosta dotnet w PATH, żeby dostać krótkotrwały proces potomny.");
            throw;
        }

        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return process;
    }

    [Fact(Timeout = 30000)]
    public async Task Observe_ExitedProcessNeverRestarts_IsEarlyExit()
    {
        using var exited = await ExitedProcessAsync();

        var early = await GameProcessObserver.ObserveWithRestartGraceAsync(
            exited, MissingName(), null, TimeSpan.FromSeconds(10), TimeSpan.FromMilliseconds(200),
            TestContext.Current.CancellationToken);

        Assert.True(early);
    }

    [Fact(Timeout = 30000)]
    public async Task Observe_ExitedProcessRestartsWithinGrace_IsNotEarlyExit()
    {
        using var exited = await ExitedProcessAsync();
        // Proces testowy działa przez cały test, więc "restart pod tą samą nazwą" zawsze się znajduje.
        var restartedName = Process.GetCurrentProcess().ProcessName;

        var early = await GameProcessObserver.ObserveWithRestartGraceAsync(
            exited, restartedName, null, TimeSpan.FromMilliseconds(1500), TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.False(early);
    }

    [Fact(Timeout = 30000)]
    public async Task Observe_RunningProcessSurvivingTheWindow_IsNotEarlyExit()
    {
        using var self = Process.GetCurrentProcess();

        var early = await GameProcessObserver.ObserveWithRestartGraceAsync(
            self, MissingName(), null, TimeSpan.FromMilliseconds(1200), TimeSpan.FromMilliseconds(100),
            TestContext.Current.CancellationToken);

        Assert.False(early);
    }

    [Fact]
    public async Task Observe_ZeroWindow_ReturnsImmediatelyWithoutEarlyExit()
    {
        using var exited = await ExitedProcessAsync();

        var early = await GameProcessObserver.ObserveWithRestartGraceAsync(
            exited, MissingName(), null, TimeSpan.Zero, TimeSpan.FromMilliseconds(100),
            TestContext.Current.CancellationToken);

        // Okno zerowe nie sprawdza niczego: nawet zakończony proces nie jest wczesnym wyjściem.
        Assert.False(early);
    }

    [Fact]
    public async Task Observe_PreCancelled_Throws()
    {
        using var self = Process.GetCurrentProcess();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GameProcessObserver.ObserveWithRestartGraceAsync(
            self, MissingName(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(1), cts.Token));
    }

    [Fact(Timeout = 30000)]
    public async Task Observe_CancelDuringWindow_Throws_AndDoesNotHang()
    {
        using var self = Process.GetCurrentProcess();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GameProcessObserver.ObserveWithRestartGraceAsync(
            self, MissingName(), null, TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(1), cts.Token));
    }

    [Fact(Timeout = 30000)]
    public async Task WaitForAppear_NoProcess_ReturnsNullAfterTimeout()
    {
        var process = await GameProcessObserver.WaitForProcessAppearAsync(
            MissingName(), null, TimeSpan.FromMilliseconds(300), abortWhenCompleted: null,
            postAbortGrace: TimeSpan.FromMinutes(3), TestContext.Current.CancellationToken);

        Assert.Null(process);
    }

    [Fact(Timeout = 30000)]
    public async Task WaitForAppear_LauncherFinishedAndNoProcess_GivesUpAfterGrace_NotFullTimeout()
    {
        var started = DateTimeOffset.UtcNow;

        var process = await GameProcessObserver.WaitForProcessAppearAsync(
            MissingName(), null, TimeSpan.FromMinutes(15), abortWhenCompleted: Task.CompletedTask,
            postAbortGrace: TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);

        Assert.Null(process);
        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromMinutes(1));
    }

    [Fact(Timeout = 30000)]
    public async Task WaitForAppear_ProcessPresent_IsReturnedImmediately()
    {
        var process = await GameProcessObserver.WaitForProcessAppearAsync(
            Process.GetCurrentProcess().ProcessName, null, TimeSpan.FromSeconds(10), abortWhenCompleted: null,
            postAbortGrace: TimeSpan.FromMinutes(3), TestContext.Current.CancellationToken);

        Assert.NotNull(process);
        process.Dispose();
    }

    [Fact]
    public async Task WaitForAppear_PreCancelled_Throws()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GameProcessObserver.WaitForProcessAppearAsync(
            MissingName(), null, TimeSpan.FromMinutes(15), null, TimeSpan.FromMinutes(3), cts.Token));
    }
}
