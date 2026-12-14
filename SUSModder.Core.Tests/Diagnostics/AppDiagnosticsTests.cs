using SUSModder.Core.Diagnostics;

namespace SUSModder.Core.Tests.Diagnostics;

/// <summary>SUS-38 faza 3: statyczny punkt wejścia diagnostyki dla klas bez DI.</summary>
[Collection("AppDiagnosticsStatic")]
public class AppDiagnosticsTests : IDisposable
{
    private readonly IDiagnosticsOutput? _previous = AppDiagnostics.Current;

    public void Dispose() => AppDiagnostics.Current = _previous;

    [Fact]
    public void Write_WithSink_DeliversLine()
    {
        var sink = new BufferingDiagnosticsOutput();
        AppDiagnostics.Current = sink;

        AppDiagnostics.Write("[Test] wpis");

        Assert.Contains("[Test] wpis", sink.Lines);
    }

    [Fact]
    public void Current_SetAndReset_ReturnsSameInstance()
    {
        var sink = new BufferingDiagnosticsOutput();
        AppDiagnostics.Current = sink;
        Assert.Same(sink, AppDiagnostics.Current);
    }

    [Fact]
    public void Write_WithoutSink_DoesNotThrow()
    {
        AppDiagnostics.Current = null;
        Assert.Null(Record.Exception(() => AppDiagnostics.Write("x")));
    }

    [Fact]
    public void Write_SinkThrows_DoesNotPropagate()
    {
        AppDiagnostics.Current = new ThrowingSink();
        Assert.Null(Record.Exception(() => AppDiagnostics.Write("x")));
    }

    [Fact]
    public void StaticClass_UsesSink_WhenVersionFileLoaded()
    {
        var sink = new BufferingDiagnosticsOutput();
        AppDiagnostics.Current = sink;
        var dir = Path.Combine(Path.GetTempPath(), "appdiag-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "version.json"), "{\"currentVersion\":\"9.9.9\"}");

            var version = SUSModder.Core.Utilities.AppVersionResolver.Resolve(candidateDirectories: [dir]);

            Assert.Equal("9.9.9", version);
            Assert.Contains(sink.Lines, l => l.Contains("[AppVersion] Loaded version from") && l.Contains("9.9.9"));
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class ThrowingSink : IDiagnosticsOutput
    {
        public void Write(string line) => throw new InvalidOperationException("boom");
    }
}
