using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using static SUSModder.Tests.Localization.LocalizationTestHelpers;
using SUSModder.Services.Localization;
using Xunit;

namespace SUSModder.Tests.Localization;

/// <summary>
/// E9c (M2): każdy klucz lokalizacji używany z C# (literały Get/GetFormatted)
/// i z AXAML (markup Localize w namespace SUSModder.Services.Localization) musi istnieć
/// w PL i EN z identycznymi placeholderami.
/// Łapie błędy klasy brakujących Security.*/Updates.* (klucz wołany, ale nieobecny w JSON).
/// Markup Localize może wystąpić pod dowolnym prefiksem (loc/local/localize), więc
/// prefiks rozwiązujemy z xmlns w zasięgu danego elementu, a nie z nazwy.
/// </summary>
public class LocalizationKeyUsageTests
{
    // Jedyna prawdziwa lokalizacja: LocalizeExtension w SUSModder.Services.Localization.
    private const string LocalizationNamespace = "SUSModder.Services.Localization";

    private static readonly Regex CsharpKeyRegex = new(@"(?:Get|GetFormatted)\(\s*""([A-Za-z0-9_.]+)""", RegexOptions.Compiled);

    // {prefiks:Localize KLUCZ} — pozycyjny klucz. (?!Key\s*=) wyklucza składnię named,
    // żeby nie wyciągnąć słowa „Key” jako klucza z {loc:Localize Key=UI.Foo}.
    private static readonly Regex LocalizeMarkupRegex = new(
        @"\{\s*(?<prefix>[A-Za-z_][\w.-]*):Localize\s+(?!Key\s*=)(?<key>[A-Za-z0-9_.]+)", RegexOptions.Compiled);

    // {prefiks:Localize Key=KLUCZ} — składnia Avalonii z jawnym atrybutem Key.
    private static readonly Regex LocalizeKeyParameterRegex = new(
        @"\{\s*(?<prefix>[A-Za-z_][\w.-]*):Localize\s+Key\s*=\s*(?<key>[A-Za-z0-9_.]+)", RegexOptions.Compiled);

    [Fact]
    public void AllKeysUsedFromCodeAndXamlExistInBothLocalesWithMatchingPlaceholders()
    {
        var root = RepoRoot();
        var pl = Read("pl", _ => false, "usage");
        var en = Read("en", _ => false, "usage");
        var used = XamlLocalizeKeysFromRepository(root);

        foreach (var file in SourceFiles(root, "*.cs"))
        foreach (Match match in CsharpKeyRegex.Matches(File.ReadAllText(file)))
            used.Add(match.Groups[1].Value);

        Assert.NotEmpty(used);
        AssertNoMissingResources(used, pl, en);
    }

    // Klucze Localize z wszystkich plików AXAML w repo — ta sama ścieżka co w głównym teście.
    private static HashSet<string> XamlLocalizeKeysFromRepository(string root)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in SourceFiles(root, "*.axaml"))
        foreach (var key in ExtractXamlLocalizeKeys(File.ReadAllText(file)))
            keys.Add(key);
        return keys;
    }

    // Wspólna walidacja: klucz musi istnieć w PL i EN, oba teksty niepuste, te same placeholdery.
    // Zbieramy wszystkie problemy każdego klucza (PL i EN naraz), a nie tylko pierwszy.
    private static void AssertNoMissingResources(
        IEnumerable<string> used, IReadOnlyDictionary<string, string> pl, IReadOnlyDictionary<string, string> en)
    {
        var problems = new List<string>();
        foreach (var key in used.Order())
        {
            pl.TryGetValue(key, out var polish);
            en.TryGetValue(key, out var english);
            if (polish is null) problems.Add($"Missing Polish: {key}");
            if (english is null) problems.Add($"Missing English: {key}");
            if (polish is not null && english is not null)
            {
                if (string.IsNullOrWhiteSpace(polish) || string.IsNullOrWhiteSpace(english))
                    problems.Add($"Empty translation: {key}");
                else if (!Placeholders(polish).SequenceEqual(Placeholders(english)))
                    problems.Add($"Placeholder mismatch: {key}");
            }
        }

        Assert.Empty(problems);
    }

    [Fact]
    public void SplashLoadingKeyIsDetectedFromLocalizeMarkup() =>
        Assert.Contains("Splash.Loading", ExtractXamlLocalizeKeys("""
            <Window xmlns="https://github.com/avaloniaui"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                    xmlns:local="clr-namespace:SUSModder.Services.Localization">
                <TextBlock Text="{local:Localize Splash.Loading}"/>
            </Window>
            """));

    [Theory]
    [InlineData("loc")]
    [InlineData("local")]
    [InlineData("localize")]
    public void LocalizeMarkupIsDetectedForAnyPrefixAlias(string prefix)
    {
        var xaml = """
            <UserControl xmlns="https://github.com/avaloniaui"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:PREFIX="using:SUSModder.Services.Localization">
                <TextBlock AutomationProperties.Name="{PREFIX:Localize Splash.Loading}"
                           Text="{PREFIX:Localize Splash.Loading}"/>
            </UserControl>
            """.Replace("PREFIX", prefix);
        Assert.Contains("Splash.Loading", ExtractXamlLocalizeKeys(xaml));
    }

    [Fact]
    public void LocalizeMarkupWithForeignNamespaceIsNotLocalization()
    {
        // Ten sam prefiks i nazwa „Localize”, ale z innego namespace — nie jest to nasz Localize.
        Assert.Empty(ExtractXamlLocalizeKeys("""
            <UserControl xmlns="https://github.com/avaloniaui"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:local="clr-namespace:SomeOther.Toolkit">
                <TextBlock Text="{local:Localize Splash.Loading}"/>
            </UserControl>
            """));

        // Prefiks zadeklarowany na lokalizację, ale inny prefiks nieznanego namespace wskazuje Localize.
        var mixed = ExtractXamlLocalizeKeys("""
            <UserControl xmlns="https://github.com/avaloniaui"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:local="using:SUSModder.Services.Localization"
                         xmlns:other="clr-namespace:SomeOther.Toolkit">
                <TextBlock Text="{other:Localize Some.Foreign.Key}"/>
                <TextBlock Text="{local:Localize Settings.Main.Title}"/>
            </UserControl>
            """);
        Assert.Contains("Settings.Main.Title", mixed);
        Assert.DoesNotContain("Some.Foreign.Key", mixed);
    }

    [Fact]
    public void MissingKeyUsedInLocalizeMarkupFailsSharedValidationInBothLocales()
    {
        var used = ExtractXamlLocalizeKeys("""
            <UserControl xmlns="https://github.com/avaloniaui"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:loc="using:SUSModder.Services.Localization">
                <TextBlock Text="{loc:Localize This.Key.Does.Not.Exist}"/>
            </UserControl>
            """);

        Assert.Contains("This.Key.Does.Not.Exist", used);

        // Ta sama funkcja walidacji co główny test — brak klucza też się przez nią wykrywa,
        // i to osobno dla PL i EN (walidator zbiera wszystkie problemy, nie kończy na pierwszym).
        var pl = Read("pl", _ => false, "usage");
        var en = Read("en", _ => false, "usage");
        var ex = Assert.ThrowsAny<Exception>(() => AssertNoMissingResources(used, pl, en));
        Assert.Contains("Missing Polish: This.Key.Does.Not.Exist", ex.Message);
        Assert.Contains("Missing English: This.Key.Does.Not.Exist", ex.Message);

        // Czytamy oba zasoby: błędny klucz jest nieobecny w każdym z nich.
        Assert.False(pl.ContainsKey("This.Key.Does.Not.Exist"));
        Assert.False(en.ContainsKey("This.Key.Does.Not.Exist"));
    }

    [Fact]
    public void SharedValidationDetectsPlaceholderMismatchBetweenLocales()
    {
        // Istniejący klucz, ale placeholdery różne — walidacja musi to złapać, nie tylko brak klucza.
        var key = "UI.TopBar.ChatToggleUnreadOne";
        var pl = Read("pl", _ => false, "usage");
        pl[key] = pl[key] + " {extra}";
        var en = Read("en", _ => false, "usage");
        Assert.ThrowsAny<Exception>(() => AssertNoMissingResources([key], pl, en));
    }

    [Fact]
    public void NamedKeySyntaxYieldsTheKeyAndNotTheWordKey() =>
        Assert.Equal(["UI.Foo"], ExtractXamlLocalizeKeys("""
            <UserControl xmlns="https://github.com/avaloniaui"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:loc="using:SUSModder.Services.Localization">
                <TextBlock Text="{loc:Localize Key=UI.Foo}"/>
            </UserControl>
            """));

    [Fact]
    public void NamedKeySyntaxIsResolvedPerPrefixScope()
    {
        var used = ExtractXamlLocalizeKeys("""
            <UserControl xmlns="https://github.com/avaloniaui"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:loc="using:SUSModder.Services.Localization">
                <TextBlock Text="{loc:Localize Key=UI.Real}"/>
                <Border xmlns:loc="using:SomeOther.Toolkit">
                    <TextBlock Text="{loc:Localize Key=Foreign.Key}"/>
                </Border>
            </UserControl>
            """);

        Assert.Contains("UI.Real", used);
        Assert.DoesNotContain("Foreign.Key", used);
    }

    [Fact]
    public void NamedKeyWithoutValueDoesNotYieldTheWordKey()
    {
        // Rozszerzenie Key= bez wartości nie jest poprawnym kluczem — nie może nim zostać „Key”.
        Assert.Empty(ExtractXamlLocalizeKeys("""
            <UserControl xmlns="https://github.com/avaloniaui"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:loc="using:SUSModder.Services.Localization">
                <TextBlock Text="{loc:Localize Key= }"/>
            </UserControl>
            """));
    }

    [Fact]
    public void UsingsAssemblyFormAndPlainClrNamespaceAreBothRecognized()
    {
        var used = ExtractXamlLocalizeKeys("""
            <UserControl xmlns="https://github.com/avaloniaui"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:loc="clr-namespace:SUSModder.Services.Localization;assembly=SUSModder">
                <TextBlock Text="{loc:Localize UI.Alpha}"/>
                <TextBlock Tag="{loc:Localize   UI.Bravo }"/>
            </UserControl>
            """);

        Assert.Contains("UI.Alpha", used);
        Assert.Contains("UI.Bravo", used);
    }

    [Fact]
    public void SingularUnreadKeysRenderCorrectlyInBothLocales()
    {
        var loc = new LocalizationService();
        Assert.Equal("Czat społeczności — 1 nowa wiadomość", loc.GetFormatted("UI.TopBar.ChatToggleUnreadOne", 1));
        Assert.Equal("1 nowa wiadomość", loc.GetFormatted("UI.CommunityChat.NewMessagesOne", 1));
        loc.ChangeCulture("en");
        Assert.Equal("Community chat — 1 new message", loc.GetFormatted("UI.TopBar.ChatToggleUnreadOne", 1));
        Assert.Equal("1 new message", loc.GetFormatted("UI.CommunityChat.NewMessagesOne", 1));
    }

    [Fact]
    public void LocalizeMarkupInsideXmlCommentIsIgnored()
    {
        var used = ExtractXamlLocalizeKeys("""
            <UserControl xmlns="https://github.com/avaloniaui"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:loc="using:SUSModder.Services.Localization">
                <!-- <TextBlock Text="{loc:Localize Commented.Out.Key}"/> -->
                <TextBlock Text="{loc:Localize Real.Key}"/>
            </UserControl>
            """);

        Assert.Contains("Real.Key", used);
        Assert.DoesNotContain("Commented.Out.Key", used);
    }

    [Fact]
    public void NestedNamespaceRedeclarationOverridesAliasForItsScope()
    {
        var used = ExtractXamlLocalizeKeys("""
            <UserControl xmlns="https://github.com/avaloniaui"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:loc="using:SUSModder.Services.Localization">
                <StackPanel>
                    <TextBlock Text="{loc:Localize Outer.Real}"/>
                    <Border xmlns:loc="clr-namespace:SomeOther.Toolkit">
                        <TextBlock Text="{loc:Localize Inner.Foreign}"/>
                    </Border>
                    <TextBlock Text="{loc:Localize Outer.Again}"/>
                </StackPanel>
            </UserControl>
            """);

        Assert.Contains("Outer.Real", used);
        Assert.Contains("Outer.Again", used);
        Assert.DoesNotContain("Inner.Foreign", used);
    }

    [Fact]
    public void NestedNamespaceRedeclarationCanIntroduceLocalizationInsideForeignScope()
    {
        // Prefiks zadeklarowany na obcym namespace na korzeniu: sam markup na korzeniu nie jest nasz,
        // ale zadeklarowany ponownie na elemencie potomnym wskazuje już na lokalizację.
        var used = ExtractXamlLocalizeKeys("""
            <UserControl xmlns="https://github.com/avaloniaui"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:loc="using:SomeOther.Toolkit">
                <TextBlock Text="{loc:Localize Root.Foreign}"/>
                <Border xmlns:loc="using:SUSModder.Services.Localization">
                    <TextBlock Text="{loc:Localize Nested.Real}"/>
                </Border>
            </UserControl>
            """);

        Assert.Contains("Nested.Real", used);
        Assert.DoesNotContain("Root.Foreign", used);
    }

    [Fact]
    public void InvalidXamlIsNotSilentlyMasked()
    {
        // Brief: nie wolno ukrywać błędów XML. Niezamknięty element musi zgłosić problem z linią.
        var ex = Assert.Throws<InvalidOperationException>(() => ExtractXamlLocalizeKeys("""
            <UserControl xmlns="https://github.com/avaloniaui"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:loc="using:SUSModder.Services.Localization">
                <StackPanel>
                    <TextBlock Text="{loc:Load.Real}">
            </UserControl>
            """.Trim()));
        Assert.Contains("line", ex.Message);
    }

    /// <summary>
    /// Zwraca klucze używane przez markup {prefiks:Localize KLUCZ}. XAML parsujemy jako prawdziwy
    /// XML (XDocument), więc komentarze są ignorowane, a namespace każdego prefiksu rozwiązujemy
    /// w kontekście elementu (in-scope), uwzględniając redeklaracje xmlns na elementach potomnych.
    /// Niepoprawny XML nie jest maskowany — rzucamy wyjątek z linią i pozycją błędu.
    /// </summary>
    internal static List<string> ExtractXamlLocalizeKeys(string xaml)
    {
        var doc = ParseXaml(xaml);
        var keys = new List<string>();
        foreach (var element in doc.Descendants())
        foreach (var attribute in element.Attributes())
            keys.AddRange(ExtractLocalizeKeys(attribute.Value, prefix => IsLocalizationPrefix(element, prefix)));
        return keys.Distinct(StringComparer.Ordinal).ToList();
    }

    private static XDocument ParseXaml(string xaml)
    {
        try
        {
            using var reader = new StringReader(xaml);
            return XDocument.Load(reader, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            throw new InvalidOperationException(
                $"Invalid XAML at line {ex.LineNumber}, position {ex.LinePosition}: {ex.Message}", ex);
        }
    }

    // Prefiks jest lokalizacyjny, gdy w zasięgu danego elementu XML wskazuje LocalizationNamespace.
    // GetNamespaceOfPrefix rozwiązuje xmlns z tego elementu i przodków, więc redeklaracja na
    // elemencie potomnym przesłania deklarację z korzenia (zasięg namespace per element).
    // Declaracje mają postać "using:NS" lub "clr-namespace:NS;assembly=X" — porównujemy samo NS.
    private static bool IsLocalizationPrefix(XElement element, string prefix)
    {
        var ns = element.GetNamespaceOfPrefix(prefix)?.ToString();
        if (string.IsNullOrEmpty(ns)) return false;
        var colon = ns.IndexOf(':');
        if (colon < 0) return false;
        ns = ns[(colon + 1)..];
        var semicolon = ns.IndexOf(';');
        if (semicolon >= 0) ns = ns[..semicolon];
        return ns.Trim() == LocalizationNamespace;
    }

    private static IEnumerable<string> ExtractLocalizeKeys(string value, Func<string, bool> isLocalizationPrefix)
    {
        // Named Key= najpierw; pozycyjny regex wyklucza „Key=”, więc każdy klucz ma jednego właściciela.
        foreach (Match match in LocalizeKeyParameterRegex.Matches(value))
            if (isLocalizationPrefix(match.Groups["prefix"].Value))
                yield return match.Groups["key"].Value;

        foreach (Match match in LocalizeMarkupRegex.Matches(value))
            if (isLocalizationPrefix(match.Groups["prefix"].Value))
                yield return match.Groups["key"].Value;
    }

    private static IEnumerable<string> SourceFiles(string root, string pattern) =>
        // SUSModder.Core też: klucze użyte przez CoreText.Get/GetFormatted muszą istnieć w pl i en.
        new[] { "SUSModder", "SUSModder.Core" }
            .SelectMany(project => Directory.GetFiles(Path.Combine(root, project), pattern, SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "Localization", "pl.json"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }
}
