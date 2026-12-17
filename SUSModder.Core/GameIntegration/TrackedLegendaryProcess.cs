using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace SUSModder.Core.GameIntegration
{
    internal sealed class TrackedLegendaryProcess : IDisposable
    {
        public Process Process { get; }
        public TrackedLegendaryProcess(Process process)
        {
            Process = process;
        }

        public void Dispose() => _ = FinishAsync();

        private async Task FinishAsync()
        {
            try
            {
                if (!Process.HasExited)
                {
                    LegendaryProcessGuard.MarkUnfinished();
                    await Process.WaitForExitAsync();
                }

                LegendaryOperationGate.RegisterOperationEnd();
                Process.Dispose();
            }
            catch
            {
                // Bez potwierdzenia końca procesu licznik pozostaje aktywny (fail-closed).
                LegendaryProcessGuard.MarkUnfinished();
            }
        }
    }
}
