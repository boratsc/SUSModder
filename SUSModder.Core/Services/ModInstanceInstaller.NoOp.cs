using SUSModder.Core.Diagnostics;
using SUSModder.Core.Utilities;

namespace SUSModder.Core.Services
{
    public sealed partial class ModInstanceInstaller
    {
        private sealed class NoOpProgressReporter : IProgressReporter
        {
            public static readonly NoOpProgressReporter Instance = new();
            public void Report(int percent, string? message = null) { }
        }

        private sealed class NoOpDiagnosticsOutput : IDiagnosticsOutput
        {
            public static readonly NoOpDiagnosticsOutput Instance = new();
            public void Write(string line) { }
        }
    }
}
