using System.Diagnostics;
using SUSModder.Core.Diagnostics.Launch;
using SUSModder.Core.Tests.Support;

namespace SUSModder.Core.Tests.Diagnostics.Launch;

/// <summary>
/// SUS-72: nadzorca uruchomienia gry (<see cref="LaunchSupervisor"/>). Start procesu i obserwacja są wirtualne,
/// więc testujemy klasyfikację bez uruchamiania gry. Jedyny dodany szew produkcyjny to wirtualna
/// <c>GameProcessName</c> (domyślnie "Among Us"), żeby tory "zewnętrznego launchu" nie zależały od tego,
/// czy na maszynie testowej akurat działa prawdziwa gra.
/// </summary>
public sealed class LaunchSupervisorTests : IDisposable
{
    private readonly TempDirectory _install = new("launch-supervisor");

    public void Dispose() => _install.Dispose();

    private LaunchContext Context(string modType = "full", int modId = 7, string modName = "Town of Us") => new()
    {
        ModId = modId, ModName = modName, ModType = modType, PlatformMode = "steam",
        InstallPath = _install.Path, ExePath = Path.Combine(_install.Path, "Among Us.exe")
    };

    // Log musi powstać po starcie próby (inaczej analizator uzna go za przeterminowany), więc piszemy go w "starcie procesu".
    private Func<Task<Process?>> WriteLogThenStart(string content) => async () =>
    {
        var bepinex = Directory.CreateDirectory(Path.Combine(_install.Path, "BepInEx"));
        var log = Path.Combine(bepinex.FullName, "LogOutput.log");
        await File.WriteAllTextAsync(log, content);
        // Gruboziarnisty zegar systemu plików bywa za zegarem procesu: ustawiamy mtime jawnie, bez zależności od czasu.
        File.SetLastWriteTimeUtc(log, DateTime.UtcNow.AddMinutes(1));
        return Process.GetCurrentProcess();
    };

    private sealed class TestSupervisor : LaunchSupervisor
    {
        public Func<Task<Process?>> Start { get; set; } = () => Task.FromResult<Process?>(Process.GetCurrentProcess());
        public Func<TimeSpan, CancellationToken, Task<bool>> Observe { get; set; } = (_, _) => Task.FromResult(false);
        public Func<Task>? Before { get; set; }
        public string ProcessName { get; set; } = "sus-test-no-such-process-" + Guid.NewGuid().ToString("N");
        public List<string> Calls { get; } = [];
        public TimeSpan? ObservedWindow { get; private set; }

        protected override string GameProcessName => ProcessName;

        protected override async Task OnBeforeLaunchAsync(LaunchContext context, CancellationToken ct)
        {
            Calls.Add("before");
            if (Before is not null) await Before();
        }

        protected override Task<Process?> StartProcessAsync(LaunchContext context, CancellationToken ct)
        {
            Calls.Add("start");
            return Start();
        }

        protected override Task<bool> ObserveProcessAsync(Process process, TimeSpan window, CancellationToken ct)
        {
            Calls.Add("observe");
            ObservedWindow = window;
            return Observe(window, ct);
        }

        // Zdarzenia Defendera to osobna, Windows-only odpowiedzialność; tutaj nie mogą zmienić wyniku.
        protected override void CollectWindowsSecurityEvents(LaunchAttempt attempt, LaunchResult result) { }
    }

    // --- start procesu ---

    [Fact]
    public async Task StartThrows_ReportsProcessStartFailed_AndNeverObserves()
    {
        var sup = new TestSupervisor { Start = () => throw new InvalidOperationException("Access denied") };

        var result = await sup.LaunchAndObserveAsync(Context(), TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccessful);
        Assert.Equal(DiagnosisSeverity.Critical, result.Severity);
        Assert.Equal([DiagnosisCode.ProcessStartFailed], result.DiagnosisCodes);
        Assert.Contains("Access denied", result.TechnicalSummary);
        Assert.Equal(["before", "start"], sup.Calls);
        Assert.Null(result.Attempt.ProcessId);
    }

    [Fact]
    public async Task StartReturnsNull_ReportsProcessStartFailed()
    {
        var sup = new TestSupervisor { Start = () => Task.FromResult<Process?>(null) };

        var result = await sup.LaunchAndObserveAsync(Context(), TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccessful);
        Assert.Equal([DiagnosisCode.ProcessStartFailed], result.DiagnosisCodes);
        Assert.Contains("null", result.TechnicalSummary);
        Assert.DoesNotContain("observe", sup.Calls);
    }

    // --- wczesne wyjście procesu ---

    [Fact]
    public async Task ProcessExitsEarly_IsCritical_AndMarksAttempt()
    {
        var sup = new TestSupervisor { Observe = (_, _) => Task.FromResult(true) };

        var result = await sup.LaunchAndObserveAsync(Context(), TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccessful);
        Assert.Equal(DiagnosisSeverity.Critical, result.Severity);
        Assert.Contains(DiagnosisCode.ProcessExitedEarly, result.DiagnosisCodes);
        Assert.True(result.Attempt.ExitedWithinObservationWindow);
        Assert.Equal(System.Environment.ProcessId, result.Attempt.ProcessId);
        Assert.Equal(["before", "start", "observe"], sup.Calls);
    }

    [Fact]
    public async Task ProcessExitsEarly_StaysCritical_EvenWhenLogsLookFine()
    {
        var plugins = Directory.CreateDirectory(Path.Combine(_install.Path, "BepInEx"));
        await File.WriteAllTextAsync(Path.Combine(plugins.FullName, "LogOutput.log"), "[Message:   BepInEx] loaded\n[Info   :   BepInEx] ok\n", TestContext.Current.CancellationToken);
        var sup = new TestSupervisor { Observe = (_, _) => Task.FromResult(true) };

        var result = await sup.LaunchAndObserveAsync(Context(), TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccessful);
        Assert.Equal(DiagnosisSeverity.Critical, result.Severity);
    }

    [Fact]
    public async Task StableProcess_WithFreshCleanLog_IsSuccessful_WithoutCriticalCodes()
    {
        var sup = new TestSupervisor { Start = WriteLogThenStart("[Message:   BepInEx] loaded\n[Info   :   BepInEx] ok\n") };

        var result = await sup.LaunchAndObserveAsync(Context(), TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccessful);
        Assert.True(result.Severity < DiagnosisSeverity.Critical);
        Assert.DoesNotContain(DiagnosisCode.ProcessExitedEarly, result.DiagnosisCodes);
        Assert.False(result.Attempt.ExitedWithinObservationWindow);
        Assert.Equal(BepInExLogStatus.Updated, result.Attempt.BepInExLogStatus);
    }

    [Fact]
    public async Task StableProcess_WithoutBepInExDirectory_IsOnlyAWarning()
    {
        var sup = new TestSupervisor();

        var result = await sup.LaunchAndObserveAsync(Context(), TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccessful);
        Assert.Equal(DiagnosisSeverity.Warning, result.Severity);
        Assert.Contains(DiagnosisCode.BepInExLogMissing, result.DiagnosisCodes);
        Assert.Equal(BepInExLogStatus.Missing, result.Attempt.BepInExLogStatus);
    }

    [Fact]
    public async Task StableProcess_WithPluginLoadFailureInLog_IsCriticalDespiteRunning()
    {
        var sup = new TestSupervisor
        {
            Start = WriteLogThenStart(
                "[Message:   BepInEx] start\n[Error  :   BepInEx] System.IO.FileNotFoundException: Could not load file or assembly 'Missing.dll'\n[Info   :   BepInEx] end\n")
        };

        var result = await sup.LaunchAndObserveAsync(Context(), TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccessful);
        Assert.Equal(DiagnosisSeverity.Critical, result.Severity);
        Assert.Contains(DiagnosisCode.BepInExPluginLoadFailed, result.DiagnosisCodes);
        Assert.NotEmpty(result.BepInExCriticalLines);
    }

    [Fact]
    public async Task CriticalLogLineWithoutKnownExceptionName_IsRecordedButDoesNotFailLaunch()
    {
        // BUG?: ClassifyLine uznaje "Could not load file or assembly" za krytyczne, ale MapLineToCode nie ma dla
        // niego kodu (tylko dla nazw wyjątków), więc sama taka linia nie daje diagnozy ani Critical.
        var sup = new TestSupervisor
        {
            Start = WriteLogThenStart("[Error  :   BepInEx] Could not load file or assembly 'Missing.dll'\n")
        };

        var result = await sup.LaunchAndObserveAsync(Context(), TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.NotEmpty(result.BepInExCriticalLines);
        Assert.DoesNotContain(DiagnosisCode.BepInExPluginLoadFailed, result.DiagnosisCodes);
        Assert.True(result.IsSuccessful);
    }

    // --- vanilla ---

    [Theory]
    [InlineData("Vanilla", 5, "Among Us")]
    [InlineData("vanilla", 5, "Among Us")]
    [InlineData("full", 0, "AmongUs")]
    public async Task Vanilla_SkipsBepInExLogDiagnostics(string modType, int modId, string modName)
    {
        var sup = new TestSupervisor();

        var result = await sup.LaunchAndObserveAsync(Context(modType, modId, modName), TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccessful);
        Assert.DoesNotContain(DiagnosisCode.BepInExLogMissing, result.DiagnosisCodes);
        Assert.Equal(BepInExLogStatus.Unknown, result.Attempt.BepInExLogStatus);
    }

    [Fact]
    public async Task NonVanillaModWithIdZero_ButOtherName_StillCollectsBepInExLogs()
    {
        var sup = new TestSupervisor();

        var result = await sup.LaunchAndObserveAsync(Context("full", 0, "Custom"), TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Contains(DiagnosisCode.BepInExLogMissing, result.DiagnosisCodes);
    }

    [Fact]
    public async Task PluginSnapshot_ListsFilesFromPluginsDirectory()
    {
        var plugins = Directory.CreateDirectory(Path.Combine(_install.Path, "BepInEx", "plugins"));
        await File.WriteAllBytesAsync(Path.Combine(plugins.FullName, "a.dll"), [1, 2, 3], TestContext.Current.CancellationToken);
        var sup = new TestSupervisor();

        var result = await sup.LaunchAndObserveAsync(Context(), TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        var snapshot = Assert.Single(result.PluginSnapshot);
        Assert.Equal("a.dll", snapshot.FileName);
        Assert.Equal(3, snapshot.SizeBytes);
    }

    // --- okno obserwacji ---

    [Fact]
    public async Task ObservationWindow_IsPassedThrough_AndDefaultsToSixtySeconds()
    {
        var custom = new TestSupervisor();
        await custom.LaunchAndObserveAsync(Context(), TimeSpan.FromSeconds(7), TestContext.Current.CancellationToken);
        var defaulted = new TestSupervisor();
        await defaulted.LaunchAndObserveAsync(Context(), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(TimeSpan.FromSeconds(7), custom.ObservedWindow);
        Assert.Equal(TimeSpan.FromSeconds(60), defaulted.ObservedWindow);
    }

    // --- anulowanie ---

    [Fact]
    public async Task CancelledDuringObservation_ReturnsWarning_NotSuccessAndNotException()
    {
        using var cts = new CancellationTokenSource();
        var sup = new TestSupervisor
        {
            Observe = (_, _) =>
            {
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            }
        };

        var result = await sup.LaunchAndObserveAsync(Context(), TimeSpan.FromSeconds(30), cts.Token);

        Assert.False(result.IsSuccessful);
        Assert.Equal(DiagnosisSeverity.Warning, result.Severity);
        Assert.Equal([DiagnosisCode.Unknown], result.DiagnosisCodes);
        Assert.Contains("cancelled", result.TechnicalSummary);
    }

    [Fact]
    public async Task CancelledBeforeStart_ReturnsWarning_AndDoesNotStartProcess()
    {
        using var cts = new CancellationTokenSource();
        var sup = new TestSupervisor { Before = () => throw new OperationCanceledException(cts.Token) };

        var result = await sup.LaunchAndObserveAsync(Context(), TimeSpan.FromSeconds(30), cts.Token);

        Assert.Equal(DiagnosisSeverity.Warning, result.Severity);
        Assert.DoesNotContain("start", sup.Calls);
    }

    [Fact]
    public async Task PreLaunchHookFailure_Propagates_NotConvertedToResult()
    {
        // BUG?: wyjątek z OnBeforeLaunchAsync (np. pusty InstallPath w Steam albo brak zapisu steam_appid.txt)
        // nie jest łapany: LaunchAndObserveAsync rzuca zamiast zwrócić ProcessStartFailed, więc wywołujący musi
        // sam go obsłużyć. Charakteryzujemy obecne zachowanie.
        var sup = new TestSupervisor { Before = () => throw new InvalidOperationException("InstallPath cannot be empty.") };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sup.LaunchAndObserveAsync(Context(), TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
        Assert.DoesNotContain("start", sup.Calls);
    }

    [Fact]
    public async Task SteamSupervisor_EmptyInstallPath_ThrowsFromPreLaunchHook()
    {
        // Ta sama luka na prawdziwym SteamLaunchSupervisor (jego OnBeforeLaunchAsync rzuca dla pustej ścieżki).
        var sup = new SteamLaunchSupervisor();

        await Assert.ThrowsAsync<InvalidOperationException>(() => sup.LaunchAndObserveAsync(
            new LaunchContext { InstallPath = "", ExePath = "x" }, TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SteamSupervisor_MissingExe_ReportsProcessStartFailed_WithoutLaunchingSteam()
    {
        var sup = new SteamLaunchSupervisor();
        var context = Context();
        context.ExePath = Path.Combine(_install.Path, "missing", "Among Us.exe");

        var result = await sup.LaunchAndObserveAsync(context, TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccessful);
        Assert.Equal([DiagnosisCode.ProcessStartFailed], result.DiagnosisCodes);
        // Hook zapisał steam_appid.txt tylko w katalogu tymczasowym.
        Assert.Equal("945360", await File.ReadAllTextAsync(Path.Combine(_install.Path, "steam_appid.txt"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EpicSupervisor_DirectStart_IsNotSupported_AndReportedAsStartFailure()
    {
        var sup = new EpicLaunchSupervisor();

        var result = await sup.LaunchAndObserveAsync(Context(), TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);

        Assert.Equal([DiagnosisCode.ProcessStartFailed], result.DiagnosisCodes);
        Assert.Contains("ObserveExternalLaunchAsync", result.TechnicalSummary);
    }

    // --- zewnętrzny launch (Epic/Legendary) ---

    [Fact(Timeout = 30000)]
    public async Task External_LaunchFailsAndNoProcessAppears_PrefersLaunchError()
    {
        var sup = new TestSupervisor();

        var result = await sup.ObserveExternalLaunchAsync(
            Context(),
            _ => Task.FromException(new InvalidOperationException("legendary exited with 1")),
            processAppearTimeout: TimeSpan.FromMilliseconds(300),
            observationWindow: TimeSpan.FromSeconds(1),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccessful);
        Assert.Equal([DiagnosisCode.ProcessStartFailed], result.DiagnosisCodes);
        Assert.Contains("External launch failed: legendary exited with 1", result.TechnicalSummary);
        Assert.Null(result.Attempt.ProcessId);
    }

    [Fact(Timeout = 30000)]
    public async Task External_LaunchSucceedsButGameNeverAppears_IsStartFailure()
    {
        var sup = new TestSupervisor();

        var result = await sup.ObserveExternalLaunchAsync(
            Context(),
            _ => Task.CompletedTask,
            processAppearTimeout: TimeSpan.FromMilliseconds(300),
            observationWindow: TimeSpan.FromSeconds(1),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.IsSuccessful);
        Assert.Equal([DiagnosisCode.ProcessStartFailed], result.DiagnosisCodes);
        Assert.Contains("did not appear", result.TechnicalSummary);
    }

    [Fact(Timeout = 30000)]
    public async Task External_GameRunningDespiteLaunchError_IsObservedNotFailed()
    {
        // Proces o tej nazwie istnieje (testhost), więc błąd samego launchera nie jest błędem gry.
        var sup = new TestSupervisor { ProcessName = Process.GetCurrentProcess().ProcessName };

        var result = await sup.ObserveExternalLaunchAsync(
            Context("Vanilla", 0, "AmongUs"),
            _ => Task.FromException(new InvalidOperationException("late failure")),
            processAppearTimeout: TimeSpan.FromSeconds(5),
            observationWindow: TimeSpan.FromMilliseconds(500),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.IsSuccessful);
        Assert.NotNull(result.Attempt.ProcessId);
        Assert.False(result.Attempt.ExitedWithinObservationWindow);
        Assert.Equal(["before"], sup.Calls);
    }

    [Fact(Timeout = 30000)]
    public async Task External_Cancelled_ReturnsWarningResult()
    {
        using var cts = new CancellationTokenSource();
        var sup = new TestSupervisor();

        var result = await sup.ObserveExternalLaunchAsync(
            Context(),
            _ =>
            {
                cts.Cancel();
                return Task.CompletedTask;
            },
            processAppearTimeout: TimeSpan.FromSeconds(20),
            observationWindow: TimeSpan.FromSeconds(1),
            cancellationToken: cts.Token);

        Assert.False(result.IsSuccessful);
        Assert.Equal(DiagnosisSeverity.Warning, result.Severity);
        Assert.Contains("cancelled", result.TechnicalSummary);
    }

    [Fact(Timeout = 30000)]
    public async Task External_LaunchActionThatCancels_DoesNotAbortAsStartFailure()
    {
        // Wyjątek anulowania z launchera nie może zostać zamieniony w "External launch failed".
        using var cts = new CancellationTokenSource();
        var sup = new TestSupervisor { ProcessName = Process.GetCurrentProcess().ProcessName };

        var result = await sup.ObserveExternalLaunchAsync(
            Context(),
            _ =>
            {
                cts.Cancel();
                return Task.FromCanceled(cts.Token);
            },
            processAppearTimeout: TimeSpan.FromSeconds(5),
            observationWindow: TimeSpan.FromSeconds(1),
            cancellationToken: cts.Token);

        Assert.DoesNotContain(DiagnosisCode.ProcessStartFailed, result.DiagnosisCodes);
        Assert.Contains("cancelled", result.TechnicalSummary);
    }
}
