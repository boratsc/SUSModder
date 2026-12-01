using System.IO;
using SUSModder.Core.GameIntegration;
using Xunit;

namespace SUSModder.Core.Tests.GameIntegration;

/// <summary>
/// Testy układu archiwum moda: który katalog rozpakowanego archiwum jest nakładany na grę.
/// Reprodukują błąd z archiwum CDN "Town of Us Mira 1.7.9-beta2", którego overlay leży w
/// <c>BepInEx/x64/</c> — dawniej kopiowano wtedy wrapper i loader trafiał pod grę zamiast obok niej.
/// </summary>
public sealed class ModOverlayLayoutTests : IDisposable
{
    private readonly string _root;

    public ModOverlayLayoutTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "SUSModder.Core.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void ResolveSourcePath_LoaderNestedUnderBepInExWrapper_ReturnsPayloadRoot()
    {
        // Rzeczywisty układ archiwum CDN: BepInEx/x64/{winhttp.dll, doorstop_config.ini, dotnet, BepInEx}.
        var extract = Create("BepInEx/x64/doorstop_config.ini",
                             "BepInEx/x64/winhttp.dll",
                             "BepInEx/x64/BepInEx/core/BepInEx.dll",
                             "BepInEx/x64/BepInEx/plugins/TownOfUsMira.dll",
                             "BepInEx/x64/dotnet/hostfxr.dll",
                             "BepInEx/x64/CorsacCosmetics/Bundles/data");

        var source = ModOverlayLayout.ResolveSourcePath(extract);

        Assert.Equal(Path.Combine(extract, "BepInEx", "x64"), source);
        Assert.False(Directory.Exists(Path.Combine(source!, "x64")));
    }

    [Fact]
    public void ResolveSourcePath_ClassicOverlayInArchiveRoot_ReturnsRoot()
    {
        var extract = Create("doorstop_config.ini",
                             "winhttp.dll",
                             "BepInEx/core/BepInEx.dll",
                             "BepInEx/plugins/Escobarland.dll",
                             "dotnet/hostfxr.dll");

        Assert.Equal(extract, ModOverlayLayout.ResolveSourcePath(extract));
    }

    [Fact]
    public void ResolveSourcePath_LoaderInsideSingleWrapper_ReturnsWrapper()
    {
        // Układ źródłowy release GitHub: jeden katalog TouMira-x64-Steam-Epic-MsStore z overlayem w środku.
        var extract = Create("TouMira-x64-Steam-Epic-MsStore/doorstop_config.ini",
                             "TouMira-x64-Steam-Epic-MsStore/winhttp.dll",
                             "TouMira-x64-Steam-Epic-MsStore/BepInEx/core/BepInEx.dll");

        Assert.Equal(Path.Combine(extract, "TouMira-x64-Steam-Epic-MsStore"),
                     ModOverlayLayout.ResolveSourcePath(extract));
    }

    [Fact]
    public void ResolveSourcePath_FullGameBundle_ReturnsBundleDirectory()
    {
        var extract = Create("Among Us 2026.9.29/Among Us.exe",
                             "Among Us 2026.9.29/doorstop_config.ini",
                             "Among Us 2026.9.29/winhttp.dll",
                             "Among Us 2026.9.29/BepInEx/core/BepInEx.dll");

        Assert.Equal(Path.Combine(extract, "Among Us 2026.9.29"),
                     ModOverlayLayout.ResolveSourcePath(extract));
    }

    [Fact]
    public void ResolveSourcePath_OverlayWithoutLoaderMarkers_KeepsLegacyRootRule()
    {
        var extract = Create("BepInEx/plugins/mod.dll");

        Assert.Equal(extract, ModOverlayLayout.ResolveSourcePath(extract));
    }

    [Fact]
    public void ResolveSourcePath_SingleWrapperWithoutMarkers_KeepsLegacyWrapperRule()
    {
        var extract = Create("MyMod/BepInEx/plugins/mod.dll");

        Assert.Equal(Path.Combine(extract, "MyMod"), ModOverlayLayout.ResolveSourcePath(extract));
    }

    [Fact]
    public void ResolveSourcePath_MultipleWrappersWithoutMarkers_ReturnsFirstDirectory()
    {
        // Dawna reguła ModManager/EpicVersionManager: wiele katalogów i tak daje pierwszy z nich.
        var extract = Create("Zebra-Mod/BepInEx/plugins/a.dll",
                             "Alpha-Mod/BepInEx/plugins/b.dll",
                             "Mid-Mod/plugins/c.dll");

        Assert.Equal(Path.Combine(extract, "Alpha-Mod"), ModOverlayLayout.ResolveSourcePath(extract));
    }

    [Fact]
    public void ResolveSourcePath_MultipleWrappersWithRootFiles_StillReturnsFirstDirectory()
    {
        var extract = Create("Among Us.exe",
                             "Zebra/BepInEx/plugins/a.dll",
                             "Alpha/BepInEx/plugins/b.dll");

        Assert.Equal(Path.Combine(extract, "Alpha"), ModOverlayLayout.ResolveSourcePath(extract));
    }

    [Fact]
    public void ResolveSourcePath_OnlyFilesInRoot_KeepsLegacyModManagerFailure()
    {
        // Bez BepInEx i bez podkatalogu dawna reguła nie miała czego kopiować — tak samo jest dziś.
        var extract = Create("Among Us.exe", "GameAssembly.dll");

        Assert.Null(ModOverlayLayout.ResolveSourcePath(extract));
    }

    [Fact]
    public void ResolveSourcePathStrict_MissingDirectory_ReturnsNull() =>
        Assert.Null(ModOverlayLayout.ResolveSourcePathStrict(Path.Combine(_root, "brak-katalogu")));

    [Fact]
    public void ResolveSourcePathStrict_LoaderNestedUnderBepInExWrapper_ReturnsPayloadRoot()
    {
        // Beta2 CDN przechodzi także przez EpicModInstaller — tam reguła markerów jest nadrzędna.
        var extract = Create("BepInEx/x64/doorstop_config.ini",
                             "BepInEx/x64/winhttp.dll",
                             "BepInEx/x64/BepInEx/core/BepInEx.dll");

        Assert.Equal(Path.Combine(extract, "BepInEx", "x64"), ModOverlayLayout.ResolveSourcePathStrict(extract));
    }

    [Fact]
    public void ResolveSourcePathStrict_MultipleWrappersWithoutRootFiles_ReturnsNull()
    {
        // Dawna reguła EpicModInstaller: układ wieloznaczny to błąd, a nie pierwszy katalog.
        var extract = Create("Zebra-Mod/BepInEx/plugins/a.dll", "Alpha-Mod/BepInEx/plugins/b.dll");

        Assert.Null(ModOverlayLayout.ResolveSourcePathStrict(extract));
    }

    [Fact]
    public void ResolveSourcePathStrict_MultipleWrappersWithRootFiles_ReturnsRoot()
    {
        var extract = Create("winhttp.dll", "wrapper-a/payload.dll", "wrapper-b/payload.dll");

        Assert.Equal(extract, ModOverlayLayout.ResolveSourcePathStrict(extract));
    }

    [Fact]
    public void ResolveSourcePathStrict_SingleWrapperWithoutMarkers_ReturnsWrapper()
    {
        var extract = Create("MyMod/BepInEx/plugins/mod.dll");

        Assert.Equal(Path.Combine(extract, "MyMod"), ModOverlayLayout.ResolveSourcePathStrict(extract));
    }

    [Fact]
    public void ResolveSourcePathStrict_OnlyFilesInRoot_ReturnsRoot()
    {
        var extract = Create("Among Us.exe", "GameAssembly.dll");

        Assert.Equal(extract, ModOverlayLayout.ResolveSourcePathStrict(extract));
    }

    [Fact]
    public void ResolveSourcePath_RootOverlayWinsOverNestedCopy()
    {
        var extract = Create("doorstop_config.ini",
                             "winhttp.dll",
                             "BepInEx/core/BepInEx.dll",
                             "BepInEx/x64/doorstop_config.ini",
                             "BepInEx/x64/winhttp.dll",
                             "BepInEx/x64/BepInEx/core/BepInEx.dll");

        Assert.Equal(extract, ModOverlayLayout.ResolveSourcePath(extract));
    }

    [Fact]
    public void ResolveSourcePath_MultipleArchitectures_ReturnsDeterministicShallowestMatch()
    {
        var extract = Create("BepInEx/x64/doorstop_config.ini",
                             "BepInEx/x64/BepInEx/core/BepInEx.dll",
                             "BepInEx/x86/winhttp.dll",
                             "BepInEx/x86/BepInEx/core/BepInEx.dll");

        Assert.Equal(Path.Combine(extract, "BepInEx", "x64"), ModOverlayLayout.ResolveSourcePath(extract));
    }

    [Fact]
    public void ResolveSourcePath_EmptyArchive_ReturnsNull()
    {
        var extract = Create();

        Assert.Null(ModOverlayLayout.ResolveSourcePath(extract));
    }

    [Fact]
    public void ResolveSourcePath_MissingDirectory_ReturnsNull() =>
        Assert.Null(ModOverlayLayout.ResolveSourcePath(Path.Combine(_root, "brak-katalogu")));

    private string Create(params string[] relativePaths)
    {
        var extract = Path.Combine(_root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(extract);

        foreach (var relative in relativePaths)
        {
            var full = Path.Combine(extract, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, relative);
        }

        return extract;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // pozostałość w katalogu tymczasowym testów
        }
    }
}
