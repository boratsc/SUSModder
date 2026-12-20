using Xunit.Sdk;
using Xunit.v3;
using System.Diagnostics;
using System.Text;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Tools;
using FlaUI.UIA3;

// SUSModder is single-instance: a second exe hands off to the first and exits, so UI tests must run one at a time.
[assembly: Parallelization(Mode = ParallelMode.None)]

namespace SUSModder.UI.E2E.Tests;

/// <summary>
/// Uruchamia zbudowany SUSModder.exe z osobnym katalogiem danych (SUSMODDER_DATA_ROOT i APPDATA w katalogu przebiegu),
/// więc dane konta Windows (%APPDATA%\SUSModder, %APPDATA%\Among Us - Mody) zostają nietknięte.
/// SUSMODDER_UI_E2E_EXE wskazuje exe, SUSMODDER_UI_E2E_ROOT katalog przebiegów (domyślnie %TEMP%\SUSModder-UI-E2E).
/// </summary>
public sealed class AppSession : IDisposable
{
    public Application App { get; private set; }
    public UIA3Automation Automation { get; } = new();
    public string RunDir { get; }
    public string DataRoot { get; }

    /// <param name="exe">Inny exe niż SUSMODDER_UI_E2E_EXE (np. zainstalowana aplikacja).</param>
    /// <param name="isolated">false: prawdziwe dane konta Windows (tylko izolowana VM, np. test instalatora).</param>
    /// <param name="dataRoot">Trwały katalog danych zamiast katalogu przebiegu (pierwsza konfiguracja tylko za pierwszym razem).</param>
    /// <param name="realEpicSession">true: legendary używa prawdziwej sesji Epic konta (testy trybu Epic na vm201, decyzja 2026-12-18).</param>
    public AppSession(string name, IReadOnlyDictionary<string, string>? environment = null, string? exe = null, bool isolated = true,
        bool realEpicSession = false, string? dataRoot = null, string? arguments = null)
    {
        exe ??= Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_EXE")
                ?? throw new InvalidOperationException("SUSMODDER_UI_E2E_EXE is not set");
        var root = Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_ROOT")
                   ?? Path.Combine(Path.GetTempPath(), "SUSModder-UI-E2E");
        RunDir = Path.Combine(Path.GetFullPath(root), $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{name}");
        // dataRoot spoza katalogu przebiegu przetrwa runner (np. tokeny właściciela zestawów testowych).
        DataRoot = dataRoot ?? Path.Combine(RunDir, "data");
        Directory.CreateDirectory(RunDir); // zrzuty i artefakty także przy trwałym dataRoot
        var roaming = Path.Combine(DataRoot, "Roaming");
        Directory.CreateDirectory(roaming);
        Directory.CreateDirectory(Path.Combine(DataRoot, "Local"));

        if (Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)).Length > 0)
            throw new InvalidOperationException("SUSModder is already running: close it before UI E2E (single-instance app)");

        var psi = new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = false, Arguments = arguments ?? "" };
        if (isolated)
        {
            psi.Environment["SUSMODDER_DATA_ROOT"] = DataRoot;
            psi.Environment["APPDATA"] = roaming; // domyślna ścieżka modów to %APPDATA%\Among Us - Mody (ExpandEnvironmentVariables)
            // legendary (Epic) trzyma sesję w %USERPROFILE%\.config\legendary: test nie może widzieć ani zmieniać prawdziwego logowania.
            if (!realEpicSession)
                psi.Environment["LEGENDARY_CONFIG_PATH"] = Path.Combine(DataRoot, "legendary");
            // Po pierwszej konfiguracji aplikacja uruchamia prawdziwą grę przez steam:// (test logowania): nie w testach.
            psi.Environment["SUSMODDER_E2E_SKIP_STEAM_LOGIN_CHECK"] = "1";
        }
        foreach (var (key, value) in environment ?? new Dictionary<string, string>())
            psi.Environment[key] = value;
        _startInfo = psi;
        App = Application.Launch(psi);
    }

    private readonly ProcessStartInfo _startInfo;

    /// <summary>
    /// Zamyka aplikację i uruchamia ją ponownie na tych samych danych; zwraca okno główne (bez pierwszej konfiguracji).
    /// whileClosed zmienia dane aplikacji, gdy proces nie działa.
    /// </summary>
    public Window Restart(Action? whileClosed = null)
    {
        App.Close();
        // Zamknięcie okna może schować aplikację do zasobnika zamiast ją zakończyć: wtedy dobijamy proces.
        Retry.WhileFalse(() => App.HasExited, TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(500), ignoreException: true);
        if (!App.HasExited) App.Kill();
        App.Dispose();
        whileClosed?.Invoke();
        App = Application.Launch(_startInfo);
        return Retry.WhileNull(() => TopLevelWindows().FirstOrDefault(w => w.ClassName == "MainWindow"),
                   TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(1), ignoreException: true).Result
               ?? throw new TimeoutException($"MainWindow did not appear after restart\n{DumpAll()}");
    }

    public Window MainWindow(TimeSpan? timeout = null) =>
        App.GetMainWindow(Automation, timeout ?? TimeSpan.FromSeconds(60))
        ?? throw new TimeoutException("SUSModder main window did not appear");

    /// <summary>
    /// Po restarcie wykonanym przez samą aplikację (np. reset fabryczny): czeka na koniec starego procesu
    /// i podpina sesję pod nowy proces z tego samego exe.
    /// </summary>
    public void AttachRestartedApp(TimeSpan? timeout = null)
    {
        var oldId = App.ProcessId;
        var exe = _startInfo.FileName;
        Retry.WhileFalse(() => App.HasExited, timeout ?? TimeSpan.FromSeconds(60), TimeSpan.FromMilliseconds(500), ignoreException: true);
        var next = Retry.WhileNull(() => Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)).FirstOrDefault(p =>
                    {
                        // Tylko proces z oknem: Velopack po aktualizacji uruchamia exe na chwilę z argumentami hooków.
                        try { return p.Id != oldId && p.MainWindowHandle != IntPtr.Zero
                                     && string.Equals(p.MainModule?.FileName, exe, StringComparison.OrdinalIgnoreCase); }
                        catch { return false; }
                    }),
                timeout ?? TimeSpan.FromSeconds(60), TimeSpan.FromMilliseconds(500), ignoreException: true).Result
            ?? throw new TimeoutException("the app did not start again after its own restart");
        App.Dispose();
        App = Application.Attach(next);
    }

    /// <summary>Drugie uruchomienie tego samego exe z tym samym otoczeniem (np. deep link); zwraca proces.</summary>
    public Process StartSecondInstance(string arguments)
    {
        var psi = new ProcessStartInfo(_startInfo.FileName, arguments) { WorkingDirectory = _startInfo.WorkingDirectory, UseShellExecute = false };
        foreach (var (key, value) in _startInfo.Environment) psi.Environment[key] = value;
        return Process.Start(psi)!;
    }

    /// <summary>Okna najwyższego poziomu aplikacji (główne i dialogi jako osobne okna).</summary>
    public Window[] TopLevelWindows() => App.GetAllTopLevelWindows(Automation);

    /// <summary>Domyślna ścieżka modów aplikacji (%APPDATA%\Among Us - Mody), przekierowana do katalogu przebiegu.</summary>
    public string ModsRoot => Path.Combine(DataRoot, "Roaming", "Among Us - Mody");

    /// <summary>
    /// Pierwsze uruchomienie: język, platforma, okno główne; odrzuca propozycję testu środowiska.
    /// languageId null: dialog języka zamknięty bez wyboru (jak Alt+F4).
    /// </summary>
    public Window CompleteFirstRun(string? languageId = "LanguagePolish", string platformId = "PlatformSteam", bool runEnvironmentCheck = false)
    {
        var splash = MainWindow();
        var language = WaitFor(splash, languageId ?? "LanguagePolish", TimeSpan.FromSeconds(60));
        if (languageId == null) CloseWindowOf(language);
        else language.AsButton().Invoke();
        WaitFor(splash, platformId, TimeSpan.FromSeconds(60)).AsButton().Invoke();
        var main = Retry.WhileNull(() => TopLevelWindows().FirstOrDefault(w => w.ClassName == "MainWindow"),
                       TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(1), ignoreException: true).Result
                   ?? throw new TimeoutException($"MainWindow did not appear\n{DumpAll()}");
        // Po pierwszej konfiguracji aplikacja proponuje test środowiska (EnvironmentCheckProposalDialog).
        Retry.WhileNull(() => main.FindFirstDescendant(cf => cf.ByAutomationId(runEnvironmentCheck ? "CheckButton" : "SkipButton")),
            TimeSpan.FromSeconds(20), TimeSpan.FromMilliseconds(500), ignoreException: true).Result?.AsButton().Invoke();
        return main;
    }

    /// <summary>Szuka we wszystkich oknach aplikacji: menu, flyouty i część dialogów to osobne okna najwyższego poziomu.</summary>
    public AutomationElement WaitForAny(string automationId, TimeSpan? timeout = null) =>
        Retry.WhileNull(() => TopLevelWindows().Select(w => w.FindFirstDescendant(cf => cf.ByAutomationId(automationId)))
                    .FirstOrDefault(e => e != null),
                timeout ?? TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(250), ignoreException: true).Result
        ?? throw new TimeoutException($"element '{automationId}' not found in any window\n{DumpAll()}");

    /// <summary>Wszystkie elementy o danym id we wszystkich oknach aplikacji (np. pozycje listy w otwartym flyoucie).</summary>
    public AutomationElement[] FindAllAny(string automationId)
    {
        try { return TopLevelWindows().SelectMany(w => w.FindAllDescendants(cf => cf.ByAutomationId(automationId))).ToArray(); }
        catch (System.Runtime.InteropServices.COMException) { return []; } // okno albo element zniknął w trakcie przeglądania
    }

    public string DumpAll()
    {
        var sb = new StringBuilder();
        try
        {
            foreach (var w in TopLevelWindows())
                sb.AppendLine($"=== window \"{w.Title}\" class={w.ClassName}").Append(DumpTree(w));
        }
        catch (Exception e) { sb.AppendLine($"(dump failed: {e.Message})"); }
        return sb.ToString();
    }

    public AutomationElement WaitFor(AutomationElement scope, string automationId, TimeSpan? timeout = null) =>
        Retry.WhileNull(() => scope.FindFirstDescendant(cf => cf.ByAutomationId(automationId)),
                timeout ?? TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(250), ignoreException: true).Result
        ?? throw new TimeoutException($"element '{automationId}' not found\n{DumpTree(scope)}");

    public string Artifact(string fileName, string content)
    {
        var path = Path.Combine(RunDir, fileName);
        File.WriteAllText(path, content, Encoding.UTF8);
        return path;
    }

    public static string DumpTree(AutomationElement element, int maxDepth = 40)
    {
        var sb = new StringBuilder();
        Dump(element, 0, maxDepth, sb);
        return sb.ToString();
    }

    private static void Dump(AutomationElement e, int depth, int maxDepth, StringBuilder sb)
    {
        string Safe(Func<string?> get) { try { return get() ?? ""; } catch { return "?"; } }
        sb.Append(' ', depth * 2)
          .Append(Safe(() => e.Properties.ControlType.ValueOrDefault.ToString()))
          .Append(" id=").Append(Safe(() => e.Properties.AutomationId.ValueOrDefault))
          .Append(" name=\"").Append(Safe(() => e.Properties.Name.ValueOrDefault)).Append('"')
          .Append(" class=").Append(Safe(() => e.Properties.ClassName.ValueOrDefault))
          .Append(Safe(() => e.Properties.IsOffscreen.ValueOrDefault ? " offscreen" : ""))
          .AppendLine();
        if (depth >= maxDepth) return;
        AutomationElement[] children;
        try { children = e.FindAllChildren(); } catch { return; }
        foreach (var c in children) Dump(c, depth + 1, maxDepth, sb);
    }

    /// <summary>
    /// Zamyka okno zawierające element tak jak Alt+F4 (WM_CLOSE): dialogi pierwszego startu nie mają przycisku zamknięcia.
    /// </summary>
    public static void CloseWindowOf(AutomationElement element)
    {
        var walker = element.Automation.TreeWalkerFactory.GetControlViewWalker();
        for (var e = element; e != null; e = walker.GetParent(e))
        {
            var handle = e.Properties.NativeWindowHandle.ValueOrDefault;
            if (handle != IntPtr.Zero && e.Properties.ControlType.ValueOrDefault == ControlType.Window)
            {
                Native.PostMessage(handle, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                return;
            }
        }
        throw new InvalidOperationException($"no native window above '{element.Properties.AutomationId.ValueOrDefault}'");
    }

    public void Dispose()
    {
        try { App.Close(); } catch { /* aplikacja mogła już się zamknąć */ }
        try { if (!App.HasExited) App.Kill(); } catch { }
        App.Dispose();
        Automation.Dispose();
    }
}

/// <summary>Win32 tam, gdzie UIA Avalonii nie daje wzorca (zamknięcie dialogu bez przycisku, minimalizacja).</summary>
internal static class Native
{
    public const uint WM_CLOSE = 0x0010;
    public const int SW_MINIMIZE = 6;
    public const int SW_RESTORE = 9;
    public const uint SWP_NOMOVE = 0x0002, SWP_NOZORDER = 0x0004;
    private const uint CF_UNICODETEXT = 13;

    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    public static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    public static extern bool IsIconic(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool CloseClipboard();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool EmptyClipboard();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint format);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr hMem);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr hMem);

    /// <summary>Tekst ze schowka (null: pusty albo zajęty przez inny proces).</summary>
    public static string? ReadClipboardText() => WithClipboard(() =>
    {
        var data = GetClipboardData(CF_UNICODETEXT);
        if (data == IntPtr.Zero) return null;
        var ptr = GlobalLock(data);
        try { return ptr == IntPtr.Zero ? null : System.Runtime.InteropServices.Marshal.PtrToStringUni(ptr); }
        finally { GlobalUnlock(data); }
    });

    public static void ClearClipboard() => WithClipboard<object?>(() => { EmptyClipboard(); return null; });

    private static T? WithClipboard<T>(Func<T?> action)
    {
        // Schowek otwiera naraz jeden proces: ponawiamy, gdy trzyma go aplikacja.
        for (var i = 0; i < 50; i++)
        {
            if (OpenClipboard(IntPtr.Zero))
                try { return action(); } finally { CloseClipboard(); }
            Thread.Sleep(100);
        }
        throw new InvalidOperationException("clipboard is locked by another process");
    }
}
