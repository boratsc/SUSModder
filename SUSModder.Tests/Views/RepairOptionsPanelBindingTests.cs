namespace SUSModder.Tests.Views;

/// <summary>
/// SUS-46: RepairOptionsPanel ma korzystać z kompilowanych bindingów (x:CompileBindings="True")
/// z jawnym x:DataType, a wszystkie użyte ścieżki muszą istnieć jako publiczne elementy
/// MainWindowViewModel. Test nie uruchamia operacji naprawy ani pętli Avalonii.
/// </summary>
public sealed class RepairOptionsPanelBindingTests
{
    private static readonly string PanelPath = Path.Combine(
        RepoRoot(), "SUSModder", "Views", "RepairOptionsPanel.axaml");

    [Fact]
    public void PanelUsesCompiledBindingsWithMainWindowViewModelDataType()
    {
        var xaml = File.ReadAllText(PanelPath);

        Assert.Contains("xmlns:vm=\"using:SUSModder.ViewModels\"", xaml);
        Assert.Contains("x:DataType=\"vm:MainWindowViewModel\"", xaml);
        Assert.Contains("x:CompileBindings=\"True\"", xaml);
        Assert.DoesNotContain("x:CompileBindings=\"False\"", xaml);
    }

    [Fact]
    public void PanelDoesNotOverrideDataContext()
    {
        // Panel dziedziczy kontekst z MainWindow (osadzony bez własnego DataContext).
        var xaml = File.ReadAllText(PanelPath);
        Assert.DoesNotContain("DataContext=", xaml);
        Assert.DoesNotContain("d:DataContext", xaml);
    }

    [Fact]
    public void EveryBoundPathExistsAsPublicMemberOnMainWindowViewModel()
    {
        var paths = ExtractBindingPaths(File.ReadAllText(PanelPath));

        Assert.Contains("ExecuteRepairOptionCommand", paths);
        Assert.Contains("IsRepairSteamPlatform", paths);
        Assert.Contains("IsRepairEpicPlatform", paths);

        var vmType = typeof(SUSModder.ViewModels.MainWindowViewModel);
        foreach (var path in paths)
        {
            Assert.NotNull(vmType.GetProperty(path, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance));
        }
    }

    private static IReadOnlyList<string> ExtractBindingPaths(string xaml)
    {
        var paths = new List<string>();
        var marker = "{Binding ";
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

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Views", "MainWindow.axaml"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
