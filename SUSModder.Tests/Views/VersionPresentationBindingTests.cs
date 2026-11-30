namespace SUSModder.Tests.Views;

/// <summary>
/// Widoki katalogu i zestawów muszą korzystać z rozwiązanego źródła wersji,
/// a nie z surowych pól bieżącej bety lub zapisanego wpisu zestawu.
/// </summary>
public sealed class VersionPresentationBindingTests
{
    [Fact]
    public void CatalogDrawerUsesResolvedVersionDetails()
    {
        var view = ReadView("ModDetailDrawer.axaml");

        Assert.Contains("{Binding DisplayVersion}", view);
        Assert.Contains("Binding DisplayAmongVersion", view);
        Assert.Contains("Binding InstalledAmongVersion", view);
        Assert.Contains("Binding RequiredAmongVersion", view);
        Assert.Contains("{Binding HasGameVersionMismatch}", view);
        Assert.Contains("<StackPanel IsVisible=\"{Binding ShowLastUpdatedDetails}\">", view);
        Assert.Contains("<StackPanel IsVisible=\"{Binding ShowRepositoryDetails}\">", view);
        Assert.Contains("{Binding RepositoryDetails}", view);
    }

    [Fact]
    public void CatalogTooltipUsesResolvedVersionDetails()
    {
        var view = ReadView("MainWindow.axaml");

        Assert.Contains("{Binding DisplayVersion}", view);
        Assert.Contains("Binding DisplayAmongVersion", view);
        Assert.DoesNotContain("{Binding ModVersion", view);
        Assert.DoesNotContain("{Binding AmongVersion", view);
    }

    [Fact]
    public void PackDrawerUsesVerifiedStatusAndResolvedVersionDetails()
    {
        var view = ReadView("PackInstanceDetailDrawer.axaml");

        Assert.Contains("{Binding DisplayVersion}", view);
        Assert.Contains("Binding DisplayAmongVersion", view);
        Assert.Contains("Binding InstalledAmongVersion", view);
        Assert.Contains("Binding RequiredAmongVersion", view);
        Assert.Contains("{Binding HasGameVersionMismatch}", view);
        Assert.Contains("<StackPanel IsVisible=\"{Binding HasDisplayVersion}\">", view);
        Assert.Contains("<StackPanel IsVisible=\"{Binding ShowGameVersionDetails}\">", view);
        Assert.Contains("{Binding PackCompatIsReady}", view);
        Assert.Contains("{Binding PackCompatHasMismatch}", view);
        Assert.Contains("{Binding ShowPackCompatUnknown}", view);
        Assert.Contains("{Binding ShowPackCompatCheckFailed}", view);
        Assert.Contains("UI.Inspector.CompatCheckFailed", view);
        Assert.DoesNotContain("{Binding AmongVersion", view);
    }

    private static string ReadView(string fileName) =>
        File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "Views", fileName));

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Views", "MainWindow.axaml"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
