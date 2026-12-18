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
    public Application App { get; }
    public UIA3Automation Automation { get; } = new();
    public string RunDir { get; }
    public string DataRoot { get; }

    public AppSession(string name)
    {
        var exe = Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_EXE")
                  ?? throw new InvalidOperationException("SUSMODDER_UI_E2E_EXE is not set");
        var root = Environment.GetEnvironmentVariable("SUSMODDER_UI_E2E_ROOT")
                   ?? Path.Combine(Path.GetTempPath(), "SUSModder-UI-E2E");
        RunDir = Path.Combine(Path.GetFullPath(root), $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{name}");
        DataRoot = Path.Combine(RunDir, "data");
        var roaming = Path.Combine(DataRoot, "Roaming");
        Directory.CreateDirectory(roaming);
        Directory.CreateDirectory(Path.Combine(DataRoot, "Local"));

        if (Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)).Length > 0)
            throw new InvalidOperationException("SUSModder is already running: close it before UI E2E (single-instance app)");

        var psi = new ProcessStartInfo(exe) { WorkingDirectory = Path.GetDirectoryName(exe)!, UseShellExecute = false };
        psi.Environment["SUSMODDER_DATA_ROOT"] = DataRoot;
        psi.Environment["APPDATA"] = roaming; // domyślna ścieżka modów to %APPDATA%\Among Us - Mody (ExpandEnvironmentVariables)
        App = Application.Launch(psi);
    }

    public Window MainWindow(TimeSpan? timeout = null) =>
        App.GetMainWindow(Automation, timeout ?? TimeSpan.FromSeconds(60))
        ?? throw new TimeoutException("SUSModder main window did not appear");

    /// <summary>Okna najwyższego poziomu aplikacji (główne i dialogi jako osobne okna).</summary>
    public Window[] TopLevelWindows() => App.GetAllTopLevelWindows(Automation);

    public AutomationElement WaitFor(AutomationElement scope, string automationId, TimeSpan? timeout = null) =>
        Retry.WhileNull(() => scope.FindFirstDescendant(cf => cf.ByAutomationId(automationId)),
                timeout ?? TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(250)).Result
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

    public void Dispose()
    {
        try { App.Close(); } catch { /* aplikacja mogła już się zamknąć */ }
        try { if (!App.HasExited) App.Kill(); } catch { }
        App.Dispose();
        Automation.Dispose();
    }
}
