using System.Text.RegularExpressions;
using Xunit;

namespace SUSModder.Tests.Views;

/// <summary>
/// SUS-46: bindingi w axaml są kompilowane (AvaloniaUseCompiledBindingsByDefault), więc literówkę w nazwie
/// właściwości łapie kompilator. Test pilnuje, żeby nikt nie wyłączył tego per plik ani nie dodał bindingu refleksyjnego.
/// </summary>
public class CompiledBindingsGuardTests
{
    private static readonly Regex XmlComment = new("<!--.*?-->", RegexOptions.Compiled | RegexOptions.Singleline);

    // Style CatalogListStyle ustawia AutomationProperties.Name na ListBoxItem; listy mają różne typy elementów
    // (ModItem, role, serwery Discord), więc binding po nazwie "Name" zostaje refleksyjny.
    private static readonly string[] ReflectionBindingAllowed = ["Styles/CatalogListStyle.axaml"];

    private static IEnumerable<(string Rel, string Xaml)> AxamlFiles()
    {
        var root = Path.Combine(RepoRoot(), "SUSModder");
        foreach (var path in Directory.EnumerateFiles(root, "*.axaml", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (rel.StartsWith("obj/", StringComparison.Ordinal) || rel.StartsWith("bin/", StringComparison.Ordinal)) continue;
            yield return (rel, XmlComment.Replace(File.ReadAllText(path), ""));
        }
    }

    [Fact]
    public void NoAxamlDisablesCompiledBindings()
    {
        var offenders = AxamlFiles()
            .Where(f => Regex.IsMatch(f.Xaml, "x:CompileBindings\\s*=\\s*\"[Ff]alse\""))
            .Select(f => f.Rel);
        Assert.Empty(offenders);
    }

    [Fact]
    public void ReflectionBindingsAreOnlyInAllowedFiles()
    {
        var offenders = AxamlFiles()
            .Where(f => f.Xaml.Contains("{ReflectionBinding", StringComparison.Ordinal)
                        && !ReflectionBindingAllowed.Contains(f.Rel, StringComparer.OrdinalIgnoreCase))
            .Select(f => f.Rel);
        Assert.Empty(offenders);
    }

    [Fact]
    public void EveryAxamlWithBindingDeclaresDataType()
    {
        var offenders = AxamlFiles()
            .Where(f => Regex.IsMatch(f.Xaml, "\\{Binding\\b") && !f.Xaml.Contains("x:DataType=", StringComparison.Ordinal))
            .Select(f => f.Rel);
        Assert.Empty(offenders);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
