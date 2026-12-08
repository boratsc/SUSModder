using SUSModder.Core.Diagnostics;

namespace SUSModder.Core.Tests.Support;

/// <summary>
/// Wyjście diagnostyczne, które wszystko wyrzuca. Zastępuje powtarzane w klasach testowych
/// puste implementacje <c>IDiagnosticsOutput</c> (SUS-42).
/// </summary>
public sealed class NullDiagnosticsOutput : IDiagnosticsOutput
{
    public void Write(string line)
    {
    }
}

/// <summary>
/// Wyjście diagnostyczne zbierające linie do asercji. Odpowiednik prywatnych kopii
/// <c>RecordingDiagnosticsOutput</c> z poszczególnych klas testowych (SUS-42).
/// </summary>
public sealed class RecordingDiagnosticsOutput : IDiagnosticsOutput
{
    public List<string> Lines { get; } = new();

    public void Write(string line) => Lines.Add(line);
}
