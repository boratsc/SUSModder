using System.Xml.Linq;

namespace SUSModder.Tests.Views;

/// <summary>
/// SUS-51: trzy listy katalogu (mody, DLL, zestawy) korzystają ze wspólnego wiersza (Controls/CatalogRowSummary)
/// z własnym tytułem, podtytułem i plakietką; gwiazdka ulubionych (Controls/CatalogRowFavoriteStar) jest wspólna
/// dla modów i DLL; nagłówki szczegółów korzystają ze wspólnych klas stylu catalog-detail-title/subtitle.
/// </summary>
public sealed class CatalogRowTemplateBindingTests
{
    private static readonly XNamespace Avalonia = "https://github.com/avaloniaui";
    private const string Controls = "using:SUSModder.Controls";

    [Theory]
    [InlineData("ModsListBox", "vm:ModItem", "{Binding Name}", "{Binding CatalogRowSubtitle}", "{Binding CatalogTypeBadge}", "{Binding IsBulkEligible}", true)]
    [InlineData("DllModsListBox", "vm:ModItem", "{Binding Name}", "{Binding CatalogRowSubtitle}", "{Binding CatalogTypeBadge}", "{Binding IsDllBulkEligible}", true)]
    [InlineData("PackInstancesListBox", "vm:ModInstanceItem", "{Binding DisplayName}", "{Binding PackRowSubtitle}", "{Binding PackStatusBadge}", "{Binding IsBulkEligible}", false)]
    public void ListRowUsesSharedSummaryWithOwnTexts(string listName, string dataType, string title, string subtitle,
        string badge, string bulkEnabled, bool hasStar)
    {
        var template = Template(listName);
        Assert.Equal(dataType, (string?)template.Attribute(XName.Get("DataType", "http://schemas.microsoft.com/winfx/2006/xaml")));

        var summary = Assert.Single(template.Descendants(XName.Get("CatalogRowSummary", Controls)));
        Assert.Equal(title, (string?)summary.Attribute("Title"));
        Assert.Equal(subtitle, (string?)summary.Attribute("Subtitle"));
        Assert.Equal(badge, (string?)summary.Attribute("Badge"));

        Assert.Equal(hasStar ? 1 : 0, template.Descendants(XName.Get("CatalogRowFavoriteStar", Controls)).Count());

        var row = template.Descendants(Avalonia + "Border").First(b => (string?)b.Attribute("Classes") == "catalog-row");
        Assert.Equal("{Binding IsCheckedForBulk}", (string?)row.Attribute("Classes.bulk-checked"));
        var bulk = Assert.Single(template.Descendants(Avalonia + "CheckBox"));
        Assert.Equal("{Binding IsCheckedForBulk}", (string?)bulk.Attribute("IsChecked"));
        Assert.Equal(bulkEnabled, (string?)bulk.Attribute("IsEnabled"));
        Assert.Contains("IsBulkSelectionMode", (string?)bulk.Attribute("IsVisible"));

        // Wiersz nie powtarza już ikony ani kropek statusu - są tylko we wspólnej kontrolce.
        Assert.Empty(template.Descendants(Avalonia + "Ellipse"));
        Assert.DoesNotContain(template.Descendants(Avalonia + "Border"), b => (string?)b.Attribute("Classes") == "catalog-row-icon");
    }

    [Fact]
    public void SummaryBindsIconAndAllStatusDotsOfTheBaseType()
    {
        var view = ReadText("Controls", "CatalogRowSummary.axaml");

        Assert.Contains("x:DataType=\"vm:CatalogRowItem\"", view);
        Assert.Contains("{Binding IconSourceKey, Converter={StaticResource StringToBitmapConverter}}", view);
        var dots = XDocument.Parse(view).Descendants(Avalonia + "Ellipse")
            .Select(e => ((string?)e.Attribute("Fill"), (string?)e.Attribute("IsVisible")));
        Assert.Equal(new (string?, string?)[]
        {
            ("{DynamicResource StatusBusyBrush}", "{Binding ShowStatusBusy}"),
            ("{DynamicResource StatusUpdateBrush}", "{Binding ShowStatusUpdate}"),
            ("{DynamicResource StatusInstalledBrush}", "{Binding ShowStatusInstalled}"),
            ("{DynamicResource StatusNotInstalledBrush}", "{Binding ShowStatusNotInstalled}")
        }, dots);
        Assert.Contains("Classes=\"catalog-row-title\" Text=\"{Binding Title, ElementName=Root}\"", view);
        Assert.Contains("Classes=\"catalog-row-subtitle\" Text=\"{Binding Subtitle, ElementName=Root}\"", view);
        Assert.Contains("Text=\"{Binding Badge, ElementName=Root}\"", view);
    }

    [Fact]
    public void FavoriteStarKeepsCommandAndVisibilityRule()
    {
        var view = ReadText("Controls", "CatalogRowFavoriteStar.axaml");

        Assert.Contains("x:DataType=\"vm:ModItem\"", view);
        Assert.Contains("DataContext).ToggleFavoriteCommand}", view);
        Assert.Contains("CommandParameter=\"{Binding}\"", view);
        Assert.Contains("<Binding Path=\"CanFavorite\"/>", view);
        Assert.Contains("<Binding Path=\"$parent[ListBoxItem].IsPointerOver\"/>", view);
        Assert.Contains("<Binding Path=\"$parent[ListBoxItem].IsKeyboardFocusWithin\"/>", view);
    }

    [Theory]
    [InlineData("ModDetailDrawer.axaml", "{Binding Name}", "{Binding Description}")]
    [InlineData("PackInstanceDetailDrawer.axaml", "{Binding DisplayName}", "{Binding Subtitle}")]
    [InlineData("DllAddonInspector.axaml", "{Binding SelectedDllModName}", "{Binding SelectedDllDescription}")]
    public void DetailHeaderUsesSharedClasses(string file, string title, string subtitle)
    {
        var view = ReadText("Views", file);
        Assert.Contains($"<TextBlock Classes=\"catalog-detail-title\" Text=\"{title}\"/>", view);
        Assert.Contains($"<TextBlock Classes=\"catalog-detail-subtitle\" Text=\"{subtitle}\"", view);
        Assert.Contains("Classes=\"catalog-detail-icon\"", view);
    }

    [Fact]
    public void DetailHeaderStylesKeepTypography()
    {
        var style = ReadText("Styles", "CatalogListStyle.axaml");
        Assert.Contains("<Style Selector=\"Border.catalog-detail-icon > Image\">", style);
        Assert.Contains("<Style Selector=\"TextBlock.catalog-detail-title\">", style);
        Assert.Contains("<Style Selector=\"TextBlock.catalog-detail-subtitle\">", style);
        var title = style[style.IndexOf("TextBlock.catalog-detail-title", StringComparison.Ordinal)..];
        title = title[..title.IndexOf("</Style>", StringComparison.Ordinal)];
        Assert.Contains("<Setter Property=\"FontSize\" Value=\"26\"/>", title);
        Assert.Contains("<Setter Property=\"FontWeight\" Value=\"Bold\"/>", title);
        Assert.Contains("TextPrimaryBrush", title);
    }

    private static XElement Template(string listName)
    {
        var doc = XDocument.Load(Path.Combine(RepoRoot(), "SUSModder", "Views", "MainWindow.axaml"));
        var list = doc.Descendants(Avalonia + "ListBox")
            .Single(e => (string?)e.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) == listName);
        return list.Descendants(Avalonia + "DataTemplate").First();
    }

    private static string ReadText(string dir, string file) =>
        File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", dir, file));

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Views", "MainWindow.axaml"))) return dir.FullName;
        throw new DirectoryNotFoundException("Nie znaleziono katalogu repozytorium.");
    }
}
