using System.Text.RegularExpressions;
using Xunit;

namespace SUSModder.Core.Tests.Diagnostics;

/// <summary>
/// SUS-38: kod aplikacji loguje przez AppDiagnostics / IDiagnosticsOutput, nie przez Debug.WriteLine
/// (ten ginie w Release), ani Console.WriteLine (nie trafia do pliku logu). Wyjątki: sinki zapasowe oznaczone komentarzem "diag-fallback".
/// </summary>
public class NoDebugWriteLineTests
{
    private static readonly Regex Call = new(@"\b(?:Debug\.WriteLine|Console\.(?:Error\.)?Write(?:Line)?)\s*\(", RegexOptions.Compiled);
    private const string FallbackMarker = "diag-fallback";

    [Fact]
    public void ProductionCodeDoesNotCallDebugOrConsoleWriteLine()
    {
        var root = RepoRoot();
        var offenders = new List<string>();
        foreach (var project in new[] { "SUSModder", "SUSModder.Core" })
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(root, file);
                var sep = Path.DirectorySeparatorChar;
                if (rel.Contains($"{sep}obj{sep}") || rel.Contains($"{sep}bin{sep}")) continue;

                var lines = File.ReadAllLines(file);
                for (var i = 0; i < lines.Length; i++)
                {
                    var line = lines[i];
                    if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                    if (!Call.IsMatch(line) || line.Contains(FallbackMarker, StringComparison.Ordinal)) continue;
                    offenders.Add($"{rel}:{i + 1}");
                }
            }
        }

        Assert.True(offenders.Count == 0,
            "Użyj AppDiagnostics.Write (albo wstrzykniętego IDiagnosticsOutput) zamiast Debug.WriteLine / Console.WriteLine:\n" + string.Join("\n", offenders));
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder.sln"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
