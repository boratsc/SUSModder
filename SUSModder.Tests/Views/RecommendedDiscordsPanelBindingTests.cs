using System.Collections;
using System.Reflection;
using System.Xml.Linq;
using Xunit;

namespace SUSModder.Tests.Views;

/// <summary>
/// SUS-46: RecommendedDiscordsPanel ma korzystać z kompilowanych bindingów (x:CompileBindings="True").
/// Panel ma DWIE granice kontekstu: sam UserControl dziedziczy okno (MainWindowViewModel - tylko IsVisible
/// z MainWindow.axaml), a wewnętrzna siatka Root dostaje własne DataContext (RecommendedDiscordsViewModel
/// - listy i komendy). Szablon wiersza typowany na DiscordServerViewModel.
/// Test parsuje AXAML jako XML (wzorzec: DllManagementPanelBindingTests) - nie uruchamia Avalonii,
/// Discord ani żadnej instalacji. Kompilację XAML (AVLN) egzekwuje build projektu UI; ten test pilnuje
/// semantyki typów/kontekstów i kluczowych komend oraz tego, że Root nie dostaje nowego runtime DataContext.
/// </summary>
public sealed class RecommendedDiscordsPanelBindingTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly string PanelPath = Path.Combine(
        RepoRoot(), "SUSModder", "Views", "RecommendedDiscordsPanel.axaml");
    private static readonly string CodeBehindPath = Path.Combine(
        RepoRoot(), "SUSModder", "Views", "RecommendedDiscordsPanel.axaml.cs");

    private static Type VmType => typeof(SUSModder.ViewModels.RecommendedDiscordsViewModel);
    private static Type ItemType => typeof(SUSModder.ViewModels.DiscordServerViewModel);
    private const BindingFlags PublicFlags = BindingFlags.Public | BindingFlags.Instance;

    [Fact]
    public void PanelUsesCompiledBindingsWithoutReflectionBinding()
    {
        var root = XDocument.Load(PanelPath).Root!;

        Assert.Equal("True", (string?)root.Attribute(X + "CompileBindings"));

        var xaml = File.ReadAllText(PanelPath);
        Assert.Contains("xmlns:vm=\"using:SUSModder.ViewModels\"", xaml);
        Assert.DoesNotContain("x:CompileBindings=\"False\"", xaml);
        Assert.DoesNotContain("{ReflectionBinding", xaml);
        // Sam UserControl NIE typujemy na VM listy - dziedziczy okno (IsVisible z MainWindow.axaml).
        Assert.Null(root.Attribute(X + "DataType"));
    }

    [Fact]
    public void InnerRootGridIsTypedForItsRuntimeViewModel()
    {
        var doc = XDocument.Load(PanelPath);
        var rootGrid = Assert.Single(doc.Descendants()
            .Where(e => e.Name.LocalName == "Grid" && (string?)e.Attribute(X + "Name") == "Root"));

        // Granica kontekstu listy: typujemy dokładnie tę siatkę, której DataContext ustawia code-behind.
        Assert.Equal("vm:RecommendedDiscordsViewModel", (string?)rootGrid.Attribute(X + "DataType"));

        // Code-behind ustawia DataContext właśnie na tej siatce (Root.DataContext = _viewModel) - bez nowego runtime DataContext.
        var code = File.ReadAllText(CodeBehindPath);
        Assert.Contains("Root.DataContext = _viewModel", code);

        // Szablon wiersza typowany na DiscordServerViewModel.
        var template = Assert.Single(doc.Descendants().Where(e => e.Name.LocalName == "DataTemplate"));
        Assert.Equal("vm:DiscordServerViewModel", (string?)template.Attribute(X + "DataType"));
        Assert.Contains(rootGrid, template.Ancestors());
    }

    [Fact]
    public void EveryBindingPathResolvesOnItsOwnDataType()
    {
        var doc = XDocument.Load(PanelPath);

        // Kontekst: wnętrze DataTemplate = DiscordServerViewModel, wnętrze typed Root = RecommendedDiscordsViewModel.
        var checks = doc.Descendants()
            .SelectMany(e => BindingSites(e).Select(s => (Element: s.Element, Path: (string?)s.Binding.Attribute("Path"))))
            .Where(c => c.Path is { Length: > 0 } p && !p.StartsWith('#') && !p.StartsWith('$') && !p.StartsWith('{'))
            // Unary '!' (np. !IsPackBusy) to negacja na bool - osobny test; tu sprawdzamy samą ścieżkę.
            .Select(c => (Path: c.Path!.TrimStart('!'), InTemplate: InItemTemplate(c.Element)))
            .ToList();

        Assert.NotEmpty(checks);
        Assert.Contains(checks, c => c.InTemplate);
        Assert.Contains(checks, c => !c.InTemplate);

        Assert.All(checks, c =>
        {
            var type = c.InTemplate ? ItemType : VmType;
            Assert.True(ResolvePath(type, c.Path)?.GetGetMethod() is not null, $"'{c.Path}' nie istnieje na {type.Name}");
        });
    }

    [Fact]
    public void UnaryNotVisibilityBindsBooleanOnItemViewModel()
    {
        var template = Assert.Single(XDocument.Load(PanelPath).Descendants().Where(e => e.Name.LocalName == "DataTemplate"));

        // "Dołącz" jest aktywny, gdy trwa instalacja/aktualizacja jest wyłączona: {Binding !IsPackBusy}.
        var join = Assert.Single(template.Descendants()
            .Where(e => e.Name.LocalName == "Button" &&
                        (string?)e.Attribute("Command") == "{Binding #Root.DataContext.OpenDiscordLinkCommand}"));
        Assert.Equal("{Binding !IsPackBusy}", (string?)join.Attribute("IsEnabled"));
        Assert.Equal(typeof(bool), ResolvePath(ItemType, "IsPackBusy")!.PropertyType);
    }

    [Fact]
    public void RowCommandsTargetParentViewModelCommandsWithItemParameter()
    {
        var template = Assert.Single(XDocument.Load(PanelPath).Descendants().Where(e => e.Name.LocalName == "DataTemplate"));

        // "Dołącz" woła komendę VM listy z linkiem zaproszenia (string).
        var join = Assert.Single(template.Descendants()
            .Where(e => e.Name.LocalName == "Button" &&
                        (string?)e.Attribute("Command") == "{Binding #Root.DataContext.OpenDiscordLinkCommand}"));
        Assert.Equal("{Binding InviteLink}", (string?)join.Attribute("CommandParameter"));
        var joinCommand = ResolvePath(VmType, "OpenDiscordLinkCommand")!;
        Assert.True(typeof(System.Windows.Input.ICommand).IsAssignableFrom(joinCommand.PropertyType));
        Assert.Equal(typeof(string), joinCommand.PropertyType.GetGenericArguments()[0]);
        Assert.Equal(typeof(string), ResolvePath(ItemType, "InviteLink")!.PropertyType);

        // Zainstaluj/Zaktualizuj zestaw wołają PackActionCommand z parametrem = sam wiersz (DiscordServerViewModel).
        var pack = template.Descendants()
            .Where(e => e.Name.LocalName == "Button" &&
                        (string?)e.Attribute("Command") == "{Binding #Root.DataContext.PackActionCommand}")
            .ToList();
        Assert.Equal(2, pack.Count);
        Assert.All(pack, b => Assert.Equal("{Binding}", (string?)b.Attribute("CommandParameter")));

        var packCommand = ResolvePath(VmType, "PackActionCommand")!;
        Assert.True(typeof(System.Windows.Input.ICommand).IsAssignableFrom(packCommand.PropertyType));
        Assert.Equal(ItemType, packCommand.PropertyType.GetGenericArguments()[0]);
    }

    // == pomocnicze ==========================================================

    private static bool InItemTemplate(XElement element) => element.AncestorsAndSelf()
        .Any(a => a.Name.LocalName == "DataTemplate" &&
                  a.Attributes().Any(attr => attr.Name.LocalName == "DataType" &&
                                              attr.Value == "vm:DiscordServerViewModel"));

    private static IEnumerable<(XElement Element, XElement Binding)> BindingSites(XElement root) =>
        root.DescendantsAndSelf()
            .SelectMany(e => e.Attributes()
                .Where(a => a.Value.StartsWith("{Binding", StringComparison.Ordinal))
                .Select(a =>
                {
                    var value = a.Value;
                    var inner = value["{Binding".Length..];
                    var comma = inner.IndexOf(',');
                    if (comma >= 0) inner = inner[..comma];
                    inner = inner.Trim('}', ' ', '\t');
                    var path = inner.Split(',')[0].Trim();
                    var binding = new XElement("Binding", new XAttribute("Path", path));
                    return (Element: e, Binding: binding);
                }))
            .Concat(root.Descendants()
                .Where(e => e.Name.LocalName == "Binding")
                .Select(e => (Element: e, Binding: e)))
            .Where(s => !string.IsNullOrEmpty((string?)s.Binding.Attribute("Path")));

    private static PropertyInfo? ResolvePath(Type type, string path)
    {
        PropertyInfo? current = null;
        foreach (var segment in path.Split('.'))
        {
            var index = segment.IndexOf('[');
            var name = index >= 0 ? segment[..index] : segment;
            var target = current is null
                ? type
                : index >= 0
                    ? ElementType(current.PropertyType)
                    : current.PropertyType;
            current = target.GetProperty(name, PublicFlags);
            if (current is null) return null;
        }
        return current;
    }

    private static Type ElementType(Type type)
    {
        if (type.IsArray) return type.GetElementType()!;
        var generic = type.GetInterfaces()
            .Concat(type.IsInterface ? [type] : [])
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        return generic?.GetGenericArguments()[0] ?? typeof(object);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Views", "MainWindow.axaml"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
