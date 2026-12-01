using System.Collections.Generic;
using System.IO;
using System.Linq;
using SUSModder.Services.Localization;
using SUSModder.Tests.Support;
using SUSModder.ViewModels.Helpers;

namespace SUSModder.Tests.ViewModels;

/// <summary>
/// Wykrywanie starego, błędnego układu plików moda (loader pod BepInEx/x64 zamiast obok gry)
/// oraz treść ostrzeżenia. Dysk podstawiony — test udowadnia też brak skanowania rekurencyjnego:
/// liczą się tylko cztery stałe ścieżki.
/// </summary>
public class OldOverlayLayoutCheckTests
{
    private const string Root = @"C:\susmodder-tests\OldOverlayLayout";

    /// <summary>Wirtualny dysk: ścieżki bez ukośnika na końcu to pliki, z ukośnikiem — katalogi.</summary>
    private sealed class FakeDisk
    {
        private readonly HashSet<string> _files = new(System.StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _directories = new(System.StringComparer.OrdinalIgnoreCase);

        public FakeDisk(IEnumerable<string> entries)
        {
            foreach (var entry in entries)
            {
                var full = Path.GetFullPath(Path.Combine(Root, entry.TrimStart('\\', '/')));
                if (entry.EndsWith('/') || entry.EndsWith('\\'))
                    _directories.Add(Normalize(full));
                else
                    _files.Add(Normalize(full));
            }
        }

        public bool FileExists(string path) => _files.Contains(Normalize(path));
        public bool DirectoryExists(string path) => _directories.Contains(Normalize(path));

        private static string Normalize(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);
    }

    private static bool Detect(params string[] entries)
    {
        var disk = new FakeDisk(entries);
        return OldOverlayLayoutCheck.IsDetected(Root, disk.FileExists, disk.DirectoryExists);
    }

    [Fact]
    public void DetectsLoaderTwoLevelsBelowGameExe()
    {
        Assert.True(Detect(
            @"Among Us.exe",
            @"BepInEx/x64/winhttp.dll",
            @"BepInEx/x64/doorstop_config.ini",
            @"BepInEx/x64/BepInEx/",
            @"BepInEx/x64/BepInEx/plugins/ToU Mira.dll",
            @"BepInEx/x64/dotnet/hostfxr.dll"));
    }

    [Fact]
    public void DetectsSameLayoutInNestedEpicGameFolder()
    {
        Assert.True(Detect(
            @"AmongUs/Among Us.exe",
            @"AmongUs/BepInEx/x64/winhttp.dll",
            @"AmongUs/BepInEx/x64/BepInEx/"));
    }

    [Fact]
    public void HealthyInstallWithLeftoversIsNotFlagged()
    {
        // loader obok gry = działa; pozostałości pod BepInEx/x64 nie mogą generować alarmu
        Assert.False(Detect(
            @"Among Us.exe",
            @"winhttp.dll",
            @"doorstop_config.ini",
            @"BepInEx/x64/winhttp.dll",
            @"BepInEx/x64/BepInEx/"));
    }

    [Fact]
    public void VanillaCopyWithoutModFilesIsNotFlagged()
    {
        Assert.False(Detect(@"Among Us.exe", @"Among Us_Data/"));
    }

    [Fact]
    public void MissingGameExeIsNotFlagged()
    {
        Assert.False(Detect(
            @"BepInEx/x64/winhttp.dll",
            @"BepInEx/x64/BepInEx/"));
    }

    [Fact]
    public void NestedWinhttpWithoutBepInExFolderIsNotFlagged()
    {
        Assert.False(Detect(
            @"Among Us.exe",
            @"BepInEx/x64/winhttp.dll"));
    }

    [Fact]
    public void OtherArchitectureFolderIsNotFlagged()
    {
        // ściśle x64 z tej znanej wady — x86 albo inny podkatalog to nie ten układ
        Assert.False(Detect(
            @"Among Us.exe",
            @"BepInEx/x86/winhttp.dll",
            @"BepInEx/x86/BepInEx/",
            @"BepInEx/plugins/Mod.dll"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EmptyInstallPathIsNotFlagged(string? installPath) =>
        Assert.False(OldOverlayLayoutCheck.IsDetected(
            installPath,
            _ => true,
            _ => true));

    [Fact]
    public void DetectionUsesOnlyFixedPaths_NoRecursiveWalk()
    {
        var probed = new List<string>();
        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(Root, "Among Us.exe"),
            Path.Combine(Root, "BepInEx", "x64", "winhttp.dll"),
            Path.Combine(Root, "BepInEx", "x64", "BepInEx"),
        };

        bool Exists(string path)
        {
            probed.Add(path);
            return present.Contains(path);
        }

        Assert.True(OldOverlayLayoutCheck.IsDetected(Root, Exists, Exists));

        // Tylko cztery stałe ścieżki, ani jednej więcej: żadnych listowań katalogu, żadnych masek.
        Assert.Equal(
            new[]
            {
                Path.Combine(Root, "Among Us.exe"),
                Path.Combine(Root, "winhttp.dll"),
                Path.Combine(Root, "BepInEx", "x64", "winhttp.dll"),
                Path.Combine(Root, "BepInEx", "x64", "BepInEx"),
            }.Order(StringComparer.OrdinalIgnoreCase),
            probed.Order(StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void WarningComesFromStableKeysAndNamesTheMod()
    {
        var warning = OldOverlayLayoutCheck.BuildWarning(new FakeLocalizationService(), "ToU Mira");

        Assert.Equal("Dialogs.OldModLayout.Title", warning.Title);

        // sama treść = jedno zdanie z klucza Summary: żadnych kroków ani notatek doczepionych dalej
        Assert.Equal("Dialogs.OldModLayout.Summary|ToU Mira", warning.Message);

        Assert.Equal("Dialogs.OldModLayout.LaunchWithoutMod", warning.LaunchWithoutMod);
        Assert.Equal("Dialogs.OldModLayout.ReinstallFirst", warning.ReinstallFirst);
    }

    [Theory]
    [InlineData("Dialogs.OldModLayout.StepsHeader")]
    [InlineData("Dialogs.OldModLayout.Step1")]
    [InlineData("Dialogs.OldModLayout.Step2")]
    [InlineData("Dialogs.OldModLayout.Step3")]
    [InlineData("Dialogs.OldModLayout.Step4")]
    [InlineData("Dialogs.OldModLayout.CopyNote")]
    public void InstructionKeysNoLongerExistInEitherLocale(string key)
    {
        var missing = $"[{key}]";
        foreach (var culture in new[] { "pl", "en" })
        {
            var loc = new LocalizationService();
            loc.ChangeCulture(culture);

            // usunięty klucz oddaje "[klucz]" — instrukcji nie ma już ani w PL, ani w EN
            Assert.Equal(missing, loc.Get(key));
        }
    }

    [Fact]
    public void WarningTextNeverShowsFileNamesOrPaths()
    {
        var warning = OldOverlayLayoutCheck.BuildWarning(new LocalizationService(), "ToU Mira");

        Assert.Contains("ToU Mira", warning.Message);
        Assert.DoesNotContain("winhttp", warning.Message, System.StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("BepInEx", warning.Message, System.StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Root, warning.Message, System.StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("{0}", warning.Message);
        Assert.DoesNotContain("{1}", warning.Message);
    }

    [Theory]
    [InlineData("pl", "wypakowany", "przeinstalować")]
    [InlineData("en", "unpacked", "installed again")]
    public void BothLocalesRenderPlainStatementAndButtons(string culture, string faultWord, string fixWord)
    {
        var loc = new LocalizationService();
        loc.ChangeCulture(culture);

        var warning = OldOverlayLayoutCheck.BuildWarning(loc, "ToU Mira");

        Assert.DoesNotContain("Dialogs.OldModLayout", warning.Title);
        Assert.DoesNotContain("Dialogs.OldModLayout", warning.Message);
        Assert.DoesNotContain("UI.TopBar.More", warning.Message);
        Assert.DoesNotContain("UI.Buttons.Install", warning.Message);
        Assert.Contains("ToU Mira", warning.Message);

        // komunikat tylko oznajmia fakt: złe wypakowanie + potrzeba przeinstalowania
        Assert.Contains(faultWord, warning.Message, System.StringComparison.OrdinalIgnoreCase);
        Assert.Contains(fixWord, warning.Message, System.StringComparison.OrdinalIgnoreCase);

        // dwie decyzje zostają: uruchom mimo to / anuluj i przeinstaluj
        Assert.False(string.IsNullOrWhiteSpace(warning.LaunchWithoutMod));
        Assert.False(string.IsNullOrWhiteSpace(warning.ReinstallFirst));
        Assert.NotEqual(warning.LaunchWithoutMod, warning.ReinstallFirst);

        // treść jest sama w sobie: bez listy kroków i bez odwołań do pozycji menu
        Assert.DoesNotContain(Environment.NewLine, warning.Message);
        foreach (var marker in new[] { "1.", "2.", "3.", "4.", "→", "kliknij", "click" })
            Assert.DoesNotContain(marker, warning.Message, System.StringComparison.OrdinalIgnoreCase);
        foreach (var menuLabel in new[]
                 {
                     loc.Get("UI.TopBar.More"),
                     loc.Get("UI.Buttons.OpenFolder"),
                     loc.Get("UI.Buttons.Delete"),
                 })
            Assert.DoesNotContain(menuLabel, warning.Message, System.StringComparison.OrdinalIgnoreCase);

        // ani słowa o kopiowaniu ani o usuwaniu plików moda
        foreach (var word in new[] { "kopiuj", "kopiowanie", "copy", "usuń", "delete", "remove" })
            Assert.DoesNotContain(word, warning.Message, System.StringComparison.OrdinalIgnoreCase);

        // brak obietnic co do skutku
        Assert.DoesNotContain("mod zadziała", warning.Message, System.StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("the mod will work", warning.Message, System.StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("will work", warning.Message, System.StringComparison.OrdinalIgnoreCase);
    }

    #region Decyzja przed startem: odmowa = żadnego zapisu i żadnego startu

    private static FakeDisk BrokenDisk() => new(new[]
    {
        @"Among Us.exe",
        @"BepInEx/x64/winhttp.dll",
        @"BepInEx/x64/BepInEx/",
    });

    private static FakeDisk HealthyDisk() => new(new[]
    {
        @"Among Us.exe",
        @"winhttp.dll",
        @"BepInEx/x64/winhttp.dll",
        @"BepInEx/x64/BepInEx/",
    });

    /// <summary>
    /// Tak samo jak MainWindowViewModel: najpierw ostrzeżenie i decyzja, dopiero potem dalsza
    /// część uruchamiania (UI „busy", zapisy SUStats w folderze moda, start gry).
    /// </summary>
    private static Task RunGuardAsync(FakeDisk disk, bool userConsents, List<string> steps) =>
        OldOverlayLayoutCheck.GuardLaunchAsync(
            Root,
            "ToU Mira",
            new LocalizationService(),
            disk.FileExists,
            disk.DirectoryExists,
            warning =>
            {
                steps.Add("dialog");
                Assert.Contains("ToU Mira", warning.Message);
                return Task.FromResult(userConsents);
            },
            () =>
            {
                steps.Add("writes");
                steps.Add("launch");
                return Task.CompletedTask;
            });

    [Fact]
    public async Task RefusalStopsBeforeAnyWriteAndLaunch()
    {
        var steps = new List<string>();

        await RunGuardAsync(BrokenDisk(), userConsents: false, steps);

        Assert.Equal(new[] { "dialog" }, steps);
    }

    [Fact]
    public async Task ConsentAsksOnceAndThenContinues()
    {
        var steps = new List<string>();

        await RunGuardAsync(BrokenDisk(), userConsents: true, steps);

        Assert.Equal(new[] { "dialog", "writes", "launch" }, steps);
    }

    [Fact]
    public async Task HealthyLayoutNeverAsksAndContinues()
    {
        var steps = new List<string>();

        await RunGuardAsync(HealthyDisk(), userConsents: false, steps);

        Assert.Equal(new[] { "writes", "launch" }, steps);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task UnknownInstallPathNeverAsksAndContinues(string? installPath)
    {
        var steps = new List<string>();

        await OldOverlayLayoutCheck.GuardLaunchAsync(
            installPath,
            "ToU Mira",
            new LocalizationService(),
            _ => true,
            _ => true,
            _ =>
            {
                steps.Add("dialog");
                return Task.FromResult(false);
            },
            () =>
            {
                steps.Add("launch");
                return Task.CompletedTask;
            });

        Assert.Equal(new[] { "launch" }, steps);
    }

    #endregion
}
