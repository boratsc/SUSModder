using System.Collections;
using System.Reflection;
using System.Xml.Linq;
using Xunit;

namespace SUSModder.Tests.Views;

/// <summary>
/// SUS-46: DllManagementPanel ma korzystać z kompilowanych bindingów (x:CompileBindings="True")
/// z jawnym typem root (MainWindowViewModel) oraz typem każdego szablonu (ModItem).
/// Test parsuje AXAML jako XML (wzorzec: RolesPanelEmptyStateTests), więc wiąże każdą ścieżkę
/// z konkretnym elementem, a nie tylko ze znalezionym tekstem. Nie uruchamia Avalonii ani
/// żadnej operacji DLL. Kompilację XAML (np. AVLN2000 dla nieistniejącej nazwy komendy)
/// egzekwuje build projektu UI — ten test pilnuje semantyki bindingów, nie kompilatora.
/// </summary>
public sealed class DllManagementPanelBindingTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly string PanelPath = Path.Combine(
        RepoRoot(), "SUSModder", "Views", "DllManagementPanel.axaml");

    // Typy realne z tego samego projektu — wartości wyliczane przy użyciu (bez static-init w polach).
    private static Type VmType => typeof(SUSModder.ViewModels.MainWindowViewModel);
    private static Type ItemType => typeof(SUSModder.ViewModels.ModItem);
    private const BindingFlags PublicFlags = BindingFlags.Public | BindingFlags.Instance;

    [Fact]
    public void PanelUsesCompiledBindingsWithMainWindowViewModelDataType()
    {
        var root = XDocument.Load(PanelPath).Root!;

        Assert.Equal("vm:MainWindowViewModel", (string?)root.Attribute(X + "DataType"));
        Assert.Equal("True", (string?)root.Attribute(X + "CompileBindings"));

        var xaml = File.ReadAllText(PanelPath);
        Assert.Contains("xmlns:vm=\"using:SUSModder.ViewModels\"", xaml);
        Assert.DoesNotContain("x:CompileBindings=\"False\"", xaml);
        Assert.DoesNotContain("{ReflectionBinding", xaml);
    }

    [Fact]
    public void EveryDataTemplateDeclaresModItemDataType()
    {
        // Trzy listy (DllMods / ModsWithoutDllInstalled / ModsWithDllInstalled) renderują ModItem.
        var templates = Templates().ToList();
        Assert.Equal(3, templates.Count);
        Assert.All(templates, t => Assert.Equal("vm:ModItem", (string?)t.Attribute(X + "DataType")));
    }

    [Fact]
    public void RootGridAnchorExistsForTemplateCommandBindings()
    {
        var doc = XDocument.Load(PanelPath);
        var itemTemplates = Templates(doc).ToList();
        Assert.Equal(3, itemTemplates.Count);

        // Kotwica: dokładnie jeden Grid x:Name="Root" i to przodek wszystkich szablonów.
        var rootGrid = Assert.Single(doc.Descendants()
            .Where(e => e.Name.LocalName == "Grid" && (string?)e.Attribute(X + "Name") == "Root"));
        Assert.All(itemTemplates, t => Assert.Contains(rootGrid, t.Ancestors()));

        // Bez tej kotwicy #Root.DataContext.* w szablonach nie rozwiąże się.
        var rooted = itemTemplates
            .SelectMany(t => t.Descendants().SelectMany(AttributeValues))
            .Where(v => v.Contains("#Root.DataContext.", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(4, rooted.Count);
    }

    [Fact]
    public void EveryBindingPathResolvesOnItsOwnDataType()
    {
        var doc = XDocument.Load(PanelPath);

        // Kontekst: wnętrze DataTemplate = ModItem, reszta pliku = MainWindowViewModel.
        var checks = doc.Descendants()
            .SelectMany(e => BindingSites(e).Select(s => (Element: s.Element, Path: (string?)s.Binding.Attribute("Path"))))
            .Where(c => c.Path is { Length: > 0 } p && !p.StartsWith('#') && !p.StartsWith('$') && !p.StartsWith('{'))
            .Select(c => (Path: c.Path!, InTemplate: InItemTemplate(c.Element)))
            .ToList();

        Assert.NotEmpty(checks);
        Assert.Contains(checks, c => c.InTemplate);
        Assert.Contains(checks, c => !c.InTemplate);

        // Bez nagłówka/gotowca w XAML: datatype jest wyznaczany z samych elementów i atrybutów — zła ścieżka
        // lub zły kontekst (ModItem vs MainWindowViewModel) wywala test.
        Assert.All(checks, c =>
        {
            var type = c.InTemplate ? ItemType : VmType;
            Assert.True(ResolvePath(type, c.Path)?.GetGetMethod() is not null, $"'{c.Path}' nie istnieje na {type.Name}");
        });
    }

    [Fact]
    public void RootVisibilityDialogAndCloseCommandBindCorrectly()
    {
        var doc = XDocument.Load(PanelPath);

        Assert.Equal(typeof(bool), ResolvePath(VmType, "IsDllModificationsVisible")!.PropertyType);
        Assert.Equal(typeof(bool), ResolvePath(VmType, "IsDllInstallDialogVisible")!.PropertyType);

        // Przycisk „Wróć do listy” zamyka dialog komendą root bez parametru.
        var close = Assert.Single(doc.Descendants()
            .Where(e => e.Name.LocalName == "Button" &&
                        (string?)e.Attribute("Command") == "{Binding CloseDllDialogCommand}"));
        Assert.Null(close.Attribute("CommandParameter"));
        var command = ResolvePath(VmType, "CloseDllDialogCommand")!;
        Assert.True(typeof(System.Windows.Input.ICommand).IsAssignableFrom(command.PropertyType));
        // ReactiveCommand<Unit, Unit> — komenda bez parametru.
        Assert.Equal(typeof(System.Reactive.Unit), command.PropertyType.GetGenericArguments()[0]);
    }

    [Fact]
    public void MultiBindingVisibilityChecksAllFourPathsWithConverters()
    {
        var doc = XDocument.Load(PanelPath);
        var multiBindings = doc.Descendants().Where(e => e.Name.LocalName == "MultiBinding").ToList();
        Assert.Equal(2, multiBindings.Count);

        // 1) Górny Panel: widoczny, gdy panel DLL jest otwarty I dialog instalacji jest zamknięty.
        var visible = multiBindings[0];
        Assert.Equal("{x:Static BoolConverters.And}", (string?)visible.Attribute("Converter"));
        var visibleItems = visible.Elements().Where(e => e.Name.LocalName == "Binding").ToList();
        Assert.Equal(2, visibleItems.Count);
        AssertBindingPath<bool>(visibleItems[0], "IsDllModificationsVisible", VmType);
        Assert.Null(visibleItems[0].Attribute("Converter"));
        AssertBindingPath<bool>(visibleItems[1], "IsDllInstallDialogVisible", VmType);
        Assert.Equal("{x:Static BoolConverters.Not}", (string?)visibleItems[1].Attribute("Converter"));

        // 2) Komunikat „brak modów”: obie listy mają Count równy zeru.
        var empty = multiBindings[1];
        Assert.Equal("{x:Static BoolConverters.And}", (string?)empty.Attribute("Converter"));
        var emptyItems = empty.Elements().Where(e => e.Name.LocalName == "Binding").ToList();
        Assert.Equal(2, emptyItems.Count);
        AssertCountEqualsZeroBinding(emptyItems[0], "ModsWithDllInstalled");
        AssertCountEqualsZeroBinding(emptyItems[1], "ModsWithoutDllInstalled");

        // Innych form elementowych <Binding> w pliku nie ma — komplet ścieżek MultiBinding to powyższe cztery.
        Assert.Empty(doc.Descendants().Where(e => e.Name.LocalName == "Binding").ToList().Skip(4));
    }

    [Fact]
    public void SectionVisibilityUsesCountOfTheRightCollection()
    {
        var doc = XDocument.Load(PanelPath);

        // Sekcja „Zainstaluj” tylko gdy jest co instalować; „Odinstaluj” — gdy jest co usuwać.
        var installSection = Assert.Single(doc.Descendants()
            .Where(e => (string?)e.Attribute("IsVisible") == "{Binding ModsWithoutDllInstalled.Count}"));
        var uninstallSection = Assert.Single(doc.Descendants()
            .Where(e => (string?)e.Attribute("IsVisible") == "{Binding ModsWithDllInstalled.Count}"));

        // Nagłówki sekcji nie są odwrócone.
        Assert.Contains("UI.DllManager.InstallIn", DescendantText(installSection, "TextBlock", "Text"));
        Assert.Contains("UI.DllManager.UninstallFrom", DescendantText(uninstallSection, "TextBlock", "Text"));
        Assert.DoesNotContain("UI.DllManager.UninstallFrom", DescendantText(installSection, "TextBlock", "Text"));

        // Count musi być liczbą (int) z listy ModItem — „IsVisible” na stringu dawałby zawsze prawdę.
        Assert.Equal(typeof(int), ResolvePath(VmType, "ModsWithoutDllInstalled.Count")!.PropertyType);
        Assert.Equal(typeof(int), ResolvePath(VmType, "ModsWithDllInstalled.Count")!.PropertyType);
        Assert.Equal(ItemType, ElementType(ResolvePath(VmType, "ModsWithDllInstalled")!.PropertyType));
        Assert.Equal(ItemType, ElementType(ResolvePath(VmType, "ModsWithoutDllInstalled")!.PropertyType));
    }

    [Fact]
    public void RowCommandsTargetParentCommandsWithItemParameter()
    {
        var itemTemplates = Templates().ToList();
        Assert.Equal(3, itemTemplates.Count);

        // DllMods: ToggleSwitch (auto-update) + Button (Wybór).
        var toggle = Assert.Single(itemTemplates[0].Descendants().Where(e => e.Name.LocalName == "ToggleSwitch"));
        AssertItemCommand(toggle, "ToggleDllAutoUpdateCommand");

        var select = Assert.Single(itemTemplates[0].Descendants().Where(e => e.Name.LocalName == "Button"));
        AssertItemCommand(select, "SelectDllModCommand");

        // ModsWithoutDllInstalled: Button (Instaluj).
        var install = Assert.Single(itemTemplates[1].Descendants().Where(e => e.Name.LocalName == "Button"));
        AssertItemCommand(install, "InstallDllToModCommand");

        // ModsWithDllInstalled: Button (Usuń).
        var uninstall = Assert.Single(itemTemplates[2].Descendants().Where(e => e.Name.LocalName == "Button"));
        AssertItemCommand(uninstall, "UninstallDllFromModCommand");
    }

    [Fact]
    public void IconBindingsUseStringToBitmapConverter()
    {
        var doc = XDocument.Load(PanelPath);
        var itemTemplates = Templates(doc).ToList();

        // Wiersz listy DLL: ikona z ModItem.IconSourceKey przez StringToBitmapConverter.
        var rowImage = Assert.Single(itemTemplates[0].Descendants().Where(e => e.Name.LocalName == "Image"));
        AssertIconBinding(rowImage, "IconSourceKey", ItemType);

        // Listy instalacji/odinstalowania też pokazują ikonę ModItem.IconSourceKey.
        foreach (var template in itemTemplates.Skip(1))
        {
            var icon = Assert.Single(template.Descendants().Where(e => e.Name.LocalName == "Image"));
            AssertIconBinding(icon, "IconSourceKey", ItemType);
        }

        // Nagłówek dialogu: SelectedDllModIconSourceKey z VM, z FallbackValue/TargetNullValue.
        var headerImage = Assert.Single(doc.Descendants()
            .Where(e => e.Name.LocalName == "Image" && !InItemTemplate(e) &&
                        ((string?)e.Attribute("Source"))?.StartsWith("{Binding SelectedDllModIconSourceKey", StringComparison.Ordinal) == true));
        AssertIconBinding(headerImage, "SelectedDllModIconSourceKey", VmType);
        var headerSource = (string)headerImage.Attribute("Source")!;
        Assert.Contains("FallbackValue={x:Null}", headerSource);
        Assert.Contains("TargetNullValue={x:Null}", headerSource);

        // Konwerter musi być zadeklarowany w resources panelu, inaczej StaticResource nie rozwiąże się w runtime.
        var converter = Assert.Single(doc.Descendants()
            .Where(e => e.Name.LocalName == "StringToBitmapConverter"));
        Assert.Equal("StringToBitmapConverter", (string?)converter.Attribute(X + "Key"));
        Assert.IsAssignableFrom<Avalonia.Data.Converters.IValueConverter>(
            new SUSModder.Converters.StringToBitmapConverter());
    }

    // ── pomocnicze ─────────────────────────────────────────────────────────────

    private static IEnumerable<XElement> Templates() => Templates(XDocument.Load(PanelPath));

    private static IEnumerable<XElement> Templates(XDocument doc) =>
        doc.Descendants().Where(e => e.Name.LocalName == "DataTemplate");

    private static bool InItemTemplate(XElement element) => element.AncestorsAndSelf()
        .Any(a => a.Name.LocalName == "DataTemplate" &&
                  a.Attributes().Any(attr => attr.Name.LocalName == "DataType" &&
                                              attr.Value == "vm:ModItem"));

    private static IEnumerable<string> AttributeValues(XElement element) =>
        element.Attributes().Select(a => a.Value);

    // Kolekcja par (element, stany bindowania) po potomkach — atrybuty z „{Binding ...” sparsowane do Path.
    // Bindingi rozwijane na właściwościach ({Binding X}) i w formie elementowej (<Binding Path="X"/>).
    private static IEnumerable<(XElement Element, XElement Binding)> BindingSites(XElement root) =>
        root.DescendantsAndSelf()
            .SelectMany(e => e.Attributes()
                .Where(a => a.Value.StartsWith("{Binding", StringComparison.Ordinal))
                .Select(a =>
                {
                    var value = a.Value;
                    var inner = value["{Binding".Length..];
                    // Tylko pierwszy argument (przed przecinkiem) i bez przypadkowego '}' z markupu.
                    var comma = inner.IndexOf(',');
                    if (comma >= 0) inner = inner[..comma];
                    inner = inner.Trim('}', ' ', '\t');
                    var path = inner.Split(',')[0].Trim();
                    var binding = new XElement("Binding", new XAttribute("Path", path), new XAttribute("__raw", value));
                    return (Element: e, Binding: binding);
                }))
            // Forma elementowa: <Binding Path="X"/> — elementem jest sam <Binding> (kontekst dziedziczony).
            .Concat(root.Descendants()
                .Where(e => e.Name.LocalName == "Binding")
                .Select(e => (Element: e, Binding: e)))
            .Where(s => !string.IsNullOrEmpty((string?)s.Binding.Attribute("Path")));

    private static IEnumerable<XElement> Bindings(XElement root) => BindingSites(root).Select(s => s.Binding);

    private static PropertyInfo? ResolvePath(Type type, string path)
    {
        PropertyInfo? current = null;
        foreach (var segment in path.Split('.'))
        {
            var index = segment.IndexOf('[');
            var name = index >= 0 ? segment[..index] : segment;
            // Pierwszy segment: właściwość typu root; kolejne: właściwość typu bieżącego
            // (kolekcje tylko z indeksem [i], bez zgadywania IEnumerable).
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

    private static void AssertBindingPath<T>(XElement binding, string path, Type owner)
    {
        Assert.Equal(path, (string?)binding.Attribute("Path"));
        var property = ResolvePath(owner, path);
        Assert.True(property is not null, $"Brak {path} na {owner.Name}");
        Assert.Equal(typeof(T), property!.PropertyType);
    }

    private static void AssertCountEqualsZeroBinding(XElement binding, string collection)
    {
        Assert.Equal($"{collection}.Count", (string?)binding.Attribute("Path"));
        Assert.Equal("{x:Static ObjectConverters.Equal}", (string?)binding.Attribute("Converter"));
        Assert.Equal("0", (string?)binding.Attribute("ConverterParameter"));
        // Count na ObservableCollection<ModItem> → int; porównanie Equal z „0” ma sens tylko dla liczby.
        var property = ResolvePath(VmType, $"{collection}.Count")!;
        Assert.Equal(typeof(int), property.PropertyType);
        Assert.Equal(ItemType, ElementType(ResolvePath(VmType, collection)!.PropertyType));
    }

    private static void AssertItemCommand(XElement element, string command)
    {
        // Komenda rodzica wołana z wnętrza szablonu + parametr = sam wiersz (ModItem).
        Assert.Equal($"{{Binding #Root.DataContext.{command}}}", (string?)element.Attribute("Command"));
        Assert.Equal("{Binding}", (string?)element.Attribute("CommandParameter"));

        var property = ResolvePath(VmType, command);
        Assert.True(property is not null, $"Brak komendy {command}");
        Assert.True(typeof(System.Windows.Input.ICommand).IsAssignableFrom(property!.PropertyType),
            $"{command} nie jest komendą");
        // ReactiveCommand<TParameter, Unit> — parametr musi być ModItem, inaczej komenda odrzuci wiersz.
        var arguments = property.PropertyType.GetGenericArguments();
        Assert.Equal(2, arguments.Length);
        Assert.Equal(ItemType, arguments[0]);
    }

    private static string DescendantText(XElement root, string elementName, string attribute) =>
        string.Join(" ", root.Descendants()
            .Where(e => e.Name.LocalName == elementName)
            .Select(e => (string?)e.Attribute(attribute))
            .Where(v => v is not null));

    private static void AssertIconBinding(XElement image, string path, Type owner)
    {
        var source = (string?)image.Attribute("Source") ?? string.Empty;
        Assert.StartsWith($"{{Binding {path}", source, StringComparison.Ordinal);
        Assert.Contains("Converter={StaticResource StringToBitmapConverter}", source);
        var property = ResolvePath(owner, path);
        Assert.True(property is not null, $"Brak {path} na {owner.Name}");
        Assert.Equal(typeof(string), property!.PropertyType);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Views", "MainWindow.axaml"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
