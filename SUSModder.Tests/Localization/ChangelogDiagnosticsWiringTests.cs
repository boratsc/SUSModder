using SUSModder.Services;
using SUSModder.ViewModels.Helpers;
using Xunit;

namespace SUSModder.Tests.Localization;

// Regresja SUS-38: changelog logował przez _diagnosticsOutput, którego callback to samo
// Debug.WriteLine — w Release logi znikały. Test statyczny pilnuje realnego połączenia
// callsite -> UIDiagnosticsOutput -> ConsoleLogger.WriteWarning (bez Debug-only callbacku).
// Nie dotyka globalnego bufora konsoli (współdzielony z ConsoleLogBacklogTests).
public sealed class ChangelogDiagnosticsWiringTests
{
    private static string ReadSource(string relativePath)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "SUSModder.sln")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(dir!.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar)));
    }

    [Fact]
    public void ChangelogCallsiteRoutesThroughConsoleLoggerWriteWarning()
    {
        var callsite = ReadSource("SUSModder/ViewModels/MainWindowViewModel.Initialization.cs");

        // Callback deleguje do helpera, który woła ConsoleLogger.WriteWarning w lokalnym try/catch.
        Assert.Contains("new UIDiagnosticsOutput(WriteChangelogDiagnostics)", callsite);
        var helper = callsite.Split("void WriteChangelogDiagnostics(string message)")[1];
        Assert.Contains("ConsoleLogger.WriteWarning($\"[Changelog] {message}\")", helper);
        Assert.Contains("try", helper);
        Assert.Contains("catch", helper);
        Assert.DoesNotContain("ChangelogService(_diagnosticsOutput)", callsite);
    }

    [Fact]
    public void ConsoleLoggerWarningPathDoesNotDependOnDebug()
    {
        // WriteWarning -> WriteLine(..., Warning); WriteLine -> ConsoleWindow.WriteLog.
        // Ani jedna z tych metod nie używa Debug.WriteLine, więc log przetrwa w Release.
        var lines = ReadSource("SUSModder/Services/ConsoleLogger.cs").Split('\n');

        var warning = lines.First(l => l.Contains("WriteWarning") && l.Contains("=>"));
        Assert.Contains("WriteLine(message, LogLevel.Warning)", warning);

        var writeLine = lines.First(l => l.Contains("void WriteLine(string message"));
        var body = string.Join("\n", lines.Skip(Array.IndexOf(lines, writeLine)).Take(6));
        Assert.Contains("ConsoleWindow.WriteLog(message, level)", body);
        Assert.DoesNotContain("Debug.WriteLine(", body);
    }
}
