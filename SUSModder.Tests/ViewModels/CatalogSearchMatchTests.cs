using SUSModder.Core.Models;
using SUSModder.ViewModels;
using Xunit;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// SUS-72: dopasowanie wyszukiwania w przeglądarce modów (MatchesCatalogMod, MatchesDllMod,
/// MatchesPackInstance + wspólny Contains). Testy charakteryzują obecne zachowanie.
/// Bez DI — czyste funkcje, wzorzec BrowserProjectionTests.
/// </summary>
public class CatalogSearchMatchTests
{
    private static ModItem Mod(
        string name = "Town of Us", string description = "Dodatkowe role",
        string modVersion = "5.1.0", string amongVersion = "2025.9.9", string modType = "full") =>
        new()
        {
            Name = name,
            Description = description,
            ModVersion = modVersion,
            AmongVersion = amongVersion,
            ModType = modType
        };

    private static ModInstanceItem Pack(string displayName = "Zestaw testowy", string baseModName = "Town of Us",
        string fullModVersion = "5.1.0", int dllCount = 2, bool touConfig = false) =>
        new(new ModInstance
        {
            InstanceId = "i1",
            DisplayName = displayName,
            BaseModName = baseModName,
            FullModVersion = fullModVersion
        }, null, dllCount, touConfig);

    // ── MatchesCatalogMod: puste zapytanie ──

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public void CatalogEmptyOrWhitespaceQueryMatchesEverything(string? query)
    {
        Assert.True(MainWindowViewModel.MatchesCatalogMod(Mod(), query));
        // także mod bez żadnych danych
        Assert.True(MainWindowViewModel.MatchesCatalogMod(new ModItem(), query));
    }

    // ── MatchesCatalogMod: pola ──

    [Theory]
    [InlineData("Town")]          // Name
    [InlineData("role")]          // Description
    [InlineData("5.1")]           // ModVersion
    [InlineData("2025.9")]        // AmongVersion
    [InlineData("full")]          // ModType
    public void CatalogMatchesEachSearchedField(string query)
    {
        Assert.True(MainWindowViewModel.MatchesCatalogMod(Mod(), query));
    }

    [Fact]
    public void CatalogMatchesOnlyThroughOneFieldAtATime()
    {
        Assert.True(MainWindowViewModel.MatchesCatalogMod(Mod(name: "Alfa", description: "x", modVersion: "1", amongVersion: "2", modType: "dll"), "alf"));
        Assert.True(MainWindowViewModel.MatchesCatalogMod(Mod(name: "x", description: "Beta opis", modVersion: "1", amongVersion: "2", modType: "dll"), "beta"));
        Assert.True(MainWindowViewModel.MatchesCatalogMod(Mod(name: "x", description: "y", modVersion: "9.9", amongVersion: "2", modType: "dll"), "9.9"));
    }

    [Fact]
    public void CatalogNoMatchReturnsFalse()
    {
        Assert.False(MainWindowViewModel.MatchesCatalogMod(Mod(), "nieistnieje"));
    }

    [Fact]
    public void CatalogDoesNotSearchOtherFields()
    {
        // BUG?: ModItem nie ma w wyszukiwaniu autora ani tagów (jeśli istnieją w modelu); sprawdzane jest
        // tylko pięć pól. Nazwa pliku ikony nie jest przeszukiwana.
        var mod = Mod();
        mod.PngFileName = "unikalnaikona.png";
        Assert.False(MainWindowViewModel.MatchesCatalogMod(mod, "unikalnaikona"));
    }

    // ── MatchesCatalogMod: wielkość liter i polskie znaki ──

    [Theory]
    [InlineData("TOWN OF US")]
    [InlineData("town of us")]
    [InlineData("ToWn")]
    public void CatalogIsCaseInsensitive(string query)
    {
        Assert.True(MainWindowViewModel.MatchesCatalogMod(Mod(), query));
    }

    [Fact]
    public void CatalogIsCaseInsensitiveForPolishLetters()
    {
        var mod = Mod(name: "Zażółć gęślą jaźń");
        Assert.True(MainWindowViewModel.MatchesCatalogMod(mod, "ZAŻÓŁĆ"));
        Assert.True(MainWindowViewModel.MatchesCatalogMod(mod, "jaźń"));
    }

    [Fact]
    public void CatalogDoesNotNormalizeDiacritics()
    {
        // BUG?: brak normalizacji diakrytyków - "zazolc" nie znajdzie "Zażółć" (porównanie OrdinalIgnoreCase).
        var mod = Mod(name: "Zażółć");
        Assert.False(MainWindowViewModel.MatchesCatalogMod(mod, "zazolc"));
    }

    // ── MatchesCatalogMod: wiele słów i białe znaki ──

    [Fact]
    public void CatalogMultiWordQueryIsOneSubstring()
    {
        Assert.True(MainWindowViewModel.MatchesCatalogMod(Mod(), "of us"));
        // BUG?: słowa nie są rozbijane (brak AND): "town us" nie pasuje, bo to nie ciągły podciąg.
        Assert.False(MainWindowViewModel.MatchesCatalogMod(Mod(), "town us"));
    }

    [Fact]
    public void CatalogMultiWordQueryDoesNotSpanFields()
    {
        // BUG?: słowa z różnych pól (nazwa + opis) nie są łączone.
        Assert.False(MainWindowViewModel.MatchesCatalogMod(Mod(), "town role"));
    }

    [Fact]
    public void CatalogQueryIsNotTrimmed()
    {
        // BUG?: zapytanie nie jest przycinane - spacja na końcu psuje dopasowanie "Town".
        Assert.False(MainWindowViewModel.MatchesCatalogMod(Mod(name: "Town"), "Town "));
        Assert.True(MainWindowViewModel.MatchesCatalogMod(Mod(name: "Town of Us"), "Town "));
    }

    // ── MatchesCatalogMod: null ──

    [Fact]
    public void CatalogNullFieldsAreSkippedWithoutThrowing()
    {
        var mod = new ModItem { Name = null!, Description = null!, ModVersion = null!, AmongVersion = null!, ModType = null! };
        Assert.False(MainWindowViewModel.MatchesCatalogMod(mod, "cokolwiek"));
    }

    [Fact]
    public void CatalogNullFieldDoesNotBlockMatchInAnotherField()
    {
        var mod = Mod(name: "Alfa");
        mod.Description = null!;
        Assert.True(MainWindowViewModel.MatchesCatalogMod(mod, "alfa"));
    }

    // ── MatchesDllMod ──

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void DllEmptyQueryMatchesEverything(string? query)
    {
        Assert.True(MainWindowViewModel.MatchesDllMod(new ModItem(), query));
    }

    [Fact]
    public void DllMatchesNameDescriptionVersionAndInstalledSummary()
    {
        var dll = Mod(name: "Submerged", description: "Nowa mapa", modVersion: "1.2.3", modType: "dll");
        dll.InstalledInSummary = "Zestaw Anii";
        Assert.True(MainWindowViewModel.MatchesDllMod(dll, "SUBMER"));
        Assert.True(MainWindowViewModel.MatchesDllMod(dll, "mapa"));
        Assert.True(MainWindowViewModel.MatchesDllMod(dll, "1.2"));
        Assert.True(MainWindowViewModel.MatchesDllMod(dll, "anii"));
        Assert.False(MainWindowViewModel.MatchesDllMod(dll, "brak"));
    }

    [Fact]
    public void DllDoesNotSearchAmongVersionNorModType()
    {
        // Różnica względem katalogu: AmongVersion i ModType nie są przeszukiwane dla DLL.
        var dll = Mod(name: "Submerged", description: "x", modVersion: "1", amongVersion: "2025.9.9", modType: "dll");
        Assert.False(MainWindowViewModel.MatchesDllMod(dll, "2025.9"));
        Assert.False(MainWindowViewModel.MatchesDllMod(dll, "dll"));
    }

    [Fact]
    public void DllNullFieldsAreSkippedWithoutThrowing()
    {
        var dll = new ModItem { Name = null!, Description = null!, ModVersion = null!, InstalledInSummary = null! };
        Assert.False(MainWindowViewModel.MatchesDllMod(dll, "x"));
    }

    // ── MatchesPackInstance ──

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    public void PackEmptyQueryMatchesEverything(string? query)
    {
        Assert.True(MainWindowViewModel.MatchesPackInstance(Pack(), query));
    }

    [Fact]
    public void PackMatchesNameBaseModVersionAndContents()
    {
        var pack = Pack(displayName: "Zestaw Bartka", baseModName: "Town of Us", fullModVersion: "5.1.0", dllCount: 3, touConfig: true);
        Assert.True(MainWindowViewModel.MatchesPackInstance(pack, "BARTKA"));   // DisplayName
        Assert.True(MainWindowViewModel.MatchesPackInstance(pack, "town"));     // BaseModName
        Assert.True(MainWindowViewModel.MatchesPackInstance(pack, "5.1.0"));    // FullModVersion
        Assert.True(MainWindowViewModel.MatchesPackInstance(pack, "3 dll"));    // ContentsSummary
        Assert.True(MainWindowViewModel.MatchesPackInstance(pack, "config tou"));
        Assert.False(MainWindowViewModel.MatchesPackInstance(pack, "nieistnieje"));
    }

    [Fact]
    public void PackContentsSummaryWithoutTouConfigHasNoConfigText()
    {
        Assert.False(MainWindowViewModel.MatchesPackInstance(Pack(touConfig: false), "config"));
    }

    [Fact]
    public void PackNullNamesAreSkippedWithoutThrowing()
    {
        var pack = new ModInstanceItem(
            new ModInstance { InstanceId = "i1", DisplayName = null!, BaseModName = null!, FullModVersion = null! },
            null, 0, false);
        Assert.False(MainWindowViewModel.MatchesPackInstance(pack, "zzz"));
        Assert.True(MainWindowViewModel.MatchesPackInstance(pack, "0 dll"));
    }
}
