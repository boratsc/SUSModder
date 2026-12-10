namespace SUSModder.Tests.Views;

/// <summary>
/// SUS-46: Okno podsumowania miejsca ma kompilowane bindingi (x:CompileBindings="True").
/// Okno bierze kontekst z <see cref="SUSModder.ViewModels.StorageOverviewViewModel"/>,
/// a szablon wiersza kategorii z <see cref="SUSModder.ViewModels.StorageOverviewCategoryRow"/>.
/// Test czyta XAML — nie uruchamia Avalonii ani skanowania dysku.
/// </summary>
public sealed class StorageOverviewDialogBindingTests
{
    private static readonly string DialogPath = Path.Combine(
        RepoRoot(), "SUSModder", "Views", "StorageOverviewDialog.axaml");

    private const string RowDataType = "<DataTemplate x:DataType=\"vm:StorageOverviewCategoryRow\">";

    // Właściwości wiązane w szablonie wiersza (kontekst = StorageOverviewCategoryRow).
    // IsMeasuring po szablonie dotyczy okna, nie wiersza.
    private static readonly HashSet<string> rowProperties = new(StringComparer.Ordinal)
    {
        "AutomationName", "Name", "CountText", "SizeText", "ClassificationText", "Explanation"
    };

    [Fact]
    public void DialogUsesCompiledBindingsWithViewModelDataType()
    {
        var xaml = File.ReadAllText(DialogPath);

        Assert.Contains("xmlns:vm=\"using:SUSModder.ViewModels\"", xaml);
        Assert.Contains("x:DataType=\"vm:StorageOverviewViewModel\"", xaml);
        Assert.Contains("x:CompileBindings=\"True\"", xaml);
        Assert.DoesNotContain("x:CompileBindings=\"False\"", xaml);
    }

    [Fact]
    public void CategoryRowTemplateDeclaresRowDataType()
    {
        var xaml = File.ReadAllText(DialogPath);

        Assert.Contains(RowDataType, xaml);
        // Każdy szablon wiersza musi mieć własny typ — inaczej kompilowany binding
        // rozwiązywałby ścieżki na ViewModelu okna.
        Assert.Equal(1, CountOccurrences(xaml, "<DataTemplate"));
        Assert.Equal(1, CountOccurrences(xaml, "<DataTemplate "));
    }

    [Fact]
    public void ViewModelPathsExistOnViewModel_AndRowPathsExistOnRow()
    {
        var xaml = File.ReadAllText(DialogPath);

        var rowStart = xaml.IndexOf(RowDataType, StringComparison.Ordinal);
        var rowPart = xaml[rowStart..];
        var rowPaths = ExtractBindingPaths(rowPart);

        // Ścieżki właściwości wiersza kategorii muszą istnieć na StorageOverviewCategoryRow.
        foreach (var path in rowPaths.Where(rowProperties.Contains))
            Assert.NotNull(PublicProperty(typeof(SUSModder.ViewModels.StorageOverviewCategoryRow), path));

        // Wszystko inne (także elementy po szablonie wiersza) to kontekst ViewModelu okna.
        foreach (var path in ExtractBindingPaths(xaml).Where(p => !rowProperties.Contains(p)))
            Assert.NotNull(PublicProperty(typeof(SUSModder.ViewModels.StorageOverviewViewModel), path));

        // Kluczowe ścieżki nie mogą zniknąć po drodze.
        Assert.Contains("AutomationName", rowPaths);
        Assert.Contains("SizeText", rowPaths);
        var allPaths = ExtractBindingPaths(xaml);
        Assert.Contains("Categories", allPaths);
        Assert.Contains("LastMeasuredText", allPaths);
        Assert.Contains("CancelCommand", allPaths);
        Assert.Contains("RefreshCommand", allPaths);
        Assert.Contains("CloseCommand", allPaths);
    }

    private static System.Reflection.PropertyInfo? PublicProperty(Type type, string name) =>
        type.GetProperty(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);

    private static IReadOnlyList<string> ExtractBindingPaths(string xaml)
    {
        var paths = new List<string>();
        const string marker = "{Binding ";
        var index = xaml.IndexOf(marker, StringComparison.Ordinal);
        while (index >= 0)
        {
            var start = index + marker.Length;
            var end = xaml.IndexOf('}', start);
            if (end < 0) break;
            var path = xaml[start..end].Split(',', StringSplitOptions.TrimEntries)[0];
            if (path.Length > 0) paths.Add(path);
            index = xaml.IndexOf(marker, end, StringComparison.Ordinal);
        }
        return paths;
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = text.IndexOf(value, StringComparison.Ordinal);
        while (index >= 0)
        {
            count++;
            index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal);
        }
        return count;
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Views", "MainWindow.axaml"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
