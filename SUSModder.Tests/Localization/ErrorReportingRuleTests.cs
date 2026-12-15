using System.Text.RegularExpressions;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// SUS-43: reguła raportowania błędów. Użytkownik nie dostaje surowego ex.Message w oknie ani toaście
/// (zlokalizowany tekst, wyjątek do logu przez AppDiagnostics.Write), a Debug.WriteLine zastępuje AppDiagnostics.Write.
/// </summary>
public class ErrorReportingRuleTests
{
    // Wywołania pokazujące tekst użytkownikowi: ShowXxxAsync / ShowXxxDialog, delegaty _showXxxAsync, ToastService.ShowXxx.
    // ShowDetailedErrorDialogAsync (błąd startu) przyjmuje wyjątek i jest poza regułą.
    private static readonly Regex ShowCall = new(@"(?<![\w.])(?:_?[Ss]how(?!Detailed)\w*|ToastService\.Show\w+)\(", RegexOptions.Compiled);
    private static readonly Regex ExMessage = new(@"\b(?:ex|e|exception|\w*Ex)\.Message\b", RegexOptions.Compiled);

    private static IEnumerable<string> SourceFiles()
    {
        var root = Path.Combine(RepoRoot(), "SUSModder");
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
    }

    [Fact]
    public void NoDebugWriteLineOutsideDiagnosticsFallback()
    {
        var offenders = new List<string>();
        foreach (var path in SourceFiles())
        {
            var lines = File.ReadAllLines(path);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                // Jedyny wyjątek: sink diagnostyki nie może pisać sam do siebie (znacznik diag-fallback).
                if (line.Contains("Debug.WriteLine(", StringComparison.Ordinal) && !line.Contains("diag-fallback", StringComparison.Ordinal))
                    offenders.Add($"{Path.GetRelativePath(RepoRoot(), path)}:{i + 1}");
            }
        }
        Assert.Empty(offenders);
    }

    [Fact]
    public void UserFacingErrorTextNeverContainsRawExceptionMessage()
    {
        var offenders = new List<string>();
        foreach (var path in SourceFiles())
        {
            var source = File.ReadAllText(path);
            foreach (Match m in ShowCall.Matches(source))
            {
                var end = m.Index + m.Length;
                for (var depth = 1; end < source.Length && depth > 0; end++)
                    depth += source[end] == '(' ? 1 : source[end] == ')' ? -1 : 0;
                if (ExMessage.IsMatch(source.Substring(m.Index, end - m.Index)))
                    offenders.Add($"{Path.GetRelativePath(RepoRoot(), path)}:{source.Take(m.Index).Count(c => c == '\n') + 1}");
            }
        }
        Assert.Empty(offenders);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
