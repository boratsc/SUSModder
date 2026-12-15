using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SUSModder.Core.Configuration;
using SUSModder.Core.Diagnostics;
using SUSModder.Core.GameIntegration;
using SUSModder.Core.Models;
using SUSModder.Core.Services;
using SUSModder.Tests.Support;
using SUSModder.ViewModels;
using SUSModder.Views;

namespace SUSModder.Tests.Headless;

/// <summary>
/// SUS-50: KAŻDY dialog na ModalDialog jest faktycznie WIDOCZNY (render Skia), w nakładce prawdziwego MainWindow
/// i jako zwykłe okno (fallback), ze stylami i zasobami z App.axaml. Regresja z vm201: animacje wejścia zostawały
/// na klatce 0% i karta pokazywała same przyciski, a testy struktury przechodziły.
///
/// Nowy dialog = nowa fabryka w <see cref="Factories"/> (klasa pochodna) albo w <see cref="DirectUses"/>
/// (<c>new ModalDialog(...)</c> w kodzie); testy kompletności padają, gdy jej brakuje.
/// Klatki: katalog tymczasowy, sus50-&lt;tryb&gt;-&lt;dialog&gt;.png.
/// </summary>
public sealed class ModalOverlayRenderTests : HeadlessViewTestBase
{
    // MainWindow tworzy ToastHost, który bierze ToastService z DI.
    public ModalOverlayRenderTests() : base(s => s.AddSingleton<ToastService>()) { }

    // ---------- dane przykładowe ----------

    private sealed class NullDiagnostics : IDiagnosticsOutput
    {
        public void Write(string line) { }
    }

    private static readonly Dictionary<Type, Func<ModalDialog>> Factories = new()
    {
        [typeof(UninstallConfirmDialog)] = () => new UninstallConfirmDialog("MojMod", ""),
        [typeof(FactoryResetConfirmDialog)] = () => new FactoryResetConfirmDialog(Array.Empty<string>()),
        [typeof(MessageDialog)] = () => new MessageDialog("Błąd", "Coś poszło nie tak"),
        [typeof(ConfirmDialog)] = () => new ConfirmDialog("Usunąć?", "Na pewno?"),
        [typeof(PromptDialog)] = () => new PromptDialog("Nazwa", "Podaj nazwę", "tekst"),
        [typeof(UpdateProgressDialog)] = () => new UpdateProgressDialog("MojMod"),
        [typeof(DllUpdateProgressDialog)] = () => new DllUpdateProgressDialog("MojDll"),
        [typeof(NoUpdateDialog)] = () => new NoUpdateDialog("4.1.0"),
        [typeof(SUStatsConfirmDialog)] = () => new SUStatsConfirmDialog("Serwer Polska"),
        [typeof(DllUpdateConfirmDialog)] = () => new DllUpdateConfirmDialog(new DllUpdateInfo
        {
            DllMod = new ModConfiguration { ModName = "MojDll" },
            NewVersion = "2.0",
            LocationUpdates = new List<DllLocationUpdate>
            {
                new() { FullMod = new ModConfiguration { ModName = "Full1" }, CurrentVersion = "1.1", NewVersion = "2.0" }
            }
        }),
        [typeof(UpdateModConfirmDialog)] = () => new UpdateModConfirmDialog(
            new ModUpdateInfo { ModName = "MojMod", CurrentVersion = "1.0", NewVersion = "2.0", RemoteMod = new ModConfiguration { AmongVersion = "2025.1" } },
            new UpdatePreview { TargetVersion = "2.0", TargetAmongVersion = "2025.1", TargetKey = "2.0|steam|2025.1", ConfigStatus = UpdateConfigStatus.NotGuaranteed }),
        [typeof(VelopackUpdateDialog)] = () => new VelopackUpdateDialog(
            "4.0.0", VelopackUpdateCheckResult.NoUpdate("4.1.0"),
            new VelopackUpdateService("4.0.0", new ConfigurationBuilder().Build(), new NullDiagnostics())),
        [typeof(ChangelogDialog)] = () => new ChangelogDialog(new ChangelogData
        {
            Version = "4.1.0",
            Date = "2026-12-15",
            Sections = { new ChangelogSection { Title = "Nowe", Items = { "a", "b" } } }
        }, new FakeLocalizationService()),
    };

    /// <summary>Pliki z <c>new ModalDialog(...)</c> w kodzie produkcyjnym -> dialog z tymi samymi opcjami. Dziś brak.</summary>
    private static readonly Dictionary<string, Func<ModalDialog>> DirectUses = new();

    public static TheoryData<string, bool> Cases()
    {
        var data = new TheoryData<string, bool>();
        foreach (var name in Factories.Keys.Select(t => t.Name).Concat(DirectUses.Keys))
        {
            data.Add(name, true);
            data.Add(name, false);
        }
        return data;
    }

    private static ModalDialog Create(string name) =>
        DirectUses.TryGetValue(name, out var direct) ? direct() : Factories.Single(f => f.Key.Name == name).Value();

    // ---------- kompletność pokrycia ----------

    [Fact]
    public void EveryModalDialogSubclassHasRenderFactory()
    {
        var missing = typeof(ModalDialog).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(ModalDialog)) && !t.IsAbstract && !Factories.ContainsKey(t))
            .Select(t => t.FullName)
            .ToList();
        Assert.True(missing.Count == 0,
            "Dialog bez testu widoczności. Dodaj fabrykę do ModalOverlayRenderTests.Factories dla: " + string.Join(", ", missing));
    }

    [Fact]
    public void EveryDirectNewModalDialogIsListed()
    {
        var root = RepoRoot();
        var found = Directory.EnumerateFiles(Path.Combine(root, "SUSModder"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => File.ReadLines(f).Any(l => l.Contains("new ModalDialog(") && !l.TrimStart().StartsWith("//")))
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .OrderBy(f => f)
            .ToList();
        Assert.True(found.SequenceEqual(DirectUses.Keys.OrderBy(k => k)),
            "Użycia new ModalDialog( bez testu widoczności. Dopisz do ModalOverlayRenderTests.DirectUses: " + string.Join(", ", found.Except(DirectUses.Keys)));
    }

    // ---------- style aplikacji ----------

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "App.axaml"))) return dir.FullName;
        for (var dir = new DirectoryInfo(Directory.GetCurrentDirectory()); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "SUSModder", "App.axaml"))) return dir.FullName;
        throw new InvalidOperationException("Repository root not found");
    }

    /// <summary>
    /// Zasoby i style z App.axaml (czytane ze źródła, więc lista nie rozjedzie się z aplikacją) dodane do aplikacji
    /// testowej na czas testu; motyw ciemny jak w App.
    /// </summary>
    private static IDisposable ApplyAppStyles()
    {
        var app = Application.Current!;
        var xaml = File.ReadAllText(Path.Combine(RepoRoot(), "SUSModder", "App.axaml"));
        var baseUri = new Uri("avares://SUSModder/");
        var resources = Regex.Matches(xaml, "<ResourceInclude Source=\"([^\"]+)\"")
            .Select(m => new ResourceInclude(baseUri) { Source = new Uri("avares://SUSModder" + m.Groups[1].Value) })
            .ToList();
        var styles = Regex.Matches(xaml, "<StyleInclude Source=\"([^\"]+)\"")
            .Select(m => new StyleInclude(baseUri) { Source = new Uri("avares://SUSModder" + m.Groups[1].Value) })
            .ToList();
        Assert.NotEmpty(resources);
        Assert.Contains(styles, s => s.Source!.ToString().EndsWith("ModalStyle.axaml"));

        var previousTheme = app.RequestedThemeVariant;
        foreach (var r in resources) app.Resources.MergedDictionaries.Add(r);
        foreach (var s in styles) app.Styles.Add(s);
        app.RequestedThemeVariant = ThemeVariant.Dark;
        return new Restore(() =>
        {
            foreach (var r in resources) app.Resources.MergedDictionaries.Remove(r);
            foreach (var s in styles) app.Styles.Remove(s);
            app.RequestedThemeVariant = previousTheme;
        });
    }

    private sealed class Restore(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    private static IEnumerable<Control> VisibleParts(Control card) =>
        card.GetLogicalDescendants().OfType<Control>().Prepend(card).Where(c => c.IsEffectivelyVisible);

    /// <summary>
    /// Pcha zegar renderu (czas rzeczywisty), aż przez 0,8 s wszystko ma Opacity 1 (dłużej niż najdłuższe wejście:
    /// opóźnienie 0,2 s + 0,4 s; w czasie opóźnienia Opacity jest jeszcze 1, a pierwsze okno w procesie startuje
    /// animacje z poślizgiem), najwyżej 8 s. Gdy treść zostaje niewidoczna, asercje niżej to zgłoszą.
    /// </summary>
    private static void LetAnimationsRun(Control card, Window? window)
    {
        var deadline = DateTime.UtcNow.AddSeconds(8);
        var stableSince = DateTime.UtcNow;
        while (DateTime.UtcNow < deadline && DateTime.UtcNow - stableSince < TimeSpan.FromMilliseconds(800))
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(16);
            if (window?.Opacity < 1 || VisibleParts(card).Any(c => c.Opacity < 1))
                stableSince = DateTime.UtcNow;
        }
    }

    // ---------- render ----------

    /// <summary>Obszar treści nad paskiem przycisków (albo do dołu karty, gdy przycisków brak), we współrzędnych okna.</summary>
    private static Rect ContentArea(Control card, Visual root)
    {
        var top = card.TranslatePoint(new Point(), root)!.Value;
        var actions = card.GetLogicalDescendants().OfType<StackPanel>()
            .FirstOrDefault(p => p.Classes.Contains("modal-actions") && p.IsEffectivelyVisible);
        var bottom = actions != null ? actions.TranslatePoint(new Point(), root)!.Value.Y : top.Y + card.Bounds.Height;
        return new Rect(top.X + 16, top.Y + 16, card.Bounds.Width - 32, bottom - top.Y - 24);
    }

    /// <summary>Odsetek pikseli różnych od tła (piksel przy lewym górnym rogu obszaru) i liczba jasnych pikseli.</summary>
    private static (double InkRatio, int Bright) Measure(WriteableBitmap frame, Rect area)
    {
        using var buffer = frame.Lock();
        var bytes = new byte[buffer.RowBytes * buffer.Size.Height];
        Marshal.Copy(buffer.Address, bytes, 0, bytes.Length);
        int Index(int x, int y) => y * buffer.RowBytes + x * 4;
        var bg = Index((int)area.Left, (int)area.Top);
        int ink = 0, bright = 0, total = 0;
        for (var y = (int)area.Top; y < (int)area.Bottom && y < buffer.Size.Height; y++)
        for (var x = (int)area.Left; x < (int)area.Right && x < buffer.Size.Width; x++)
        {
            var i = Index(x, y);
            total++;
            if (Math.Abs(bytes[i] - bytes[bg]) + Math.Abs(bytes[i + 1] - bytes[bg + 1]) + Math.Abs(bytes[i + 2] - bytes[bg + 2]) > 60)
                ink++;
            if (bytes[i] + bytes[i + 1] + bytes[i + 2] > 3 * 140)
                bright++;
        }
        return (total == 0 ? 0 : (double)ink / total, bright);
    }

    private static void AssertContentVisible(string name, Control card, Visual root, WriteableBitmap frame, string mode)
    {
        // Nakładka nie ma animacji poza fade-in-panel: wszystko ma być w pełni widoczne. W oknie animacje wejścia
        // w headless potrafią stanąć w połowie (zegar animacji przestaje tykać, także na kodzie sprzed SUS-50),
        // więc tam wymagamy tylko, żeby nic nie zostało na klatce 0% (Opacity 0), a resztę sprawdza render.
        foreach (var control in VisibleParts(card))
            Assert.True(mode == "overlay" ? control.Opacity == 1 : control.Opacity > 0,
                $"{name} ({mode}): {control.GetType().Name} {control.Name} Opacity={control.Opacity}");
        var title = card.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("modal-title"));
        Assert.True(title.Bounds.Width > 0 && title.Bounds.Height > 0, $"{name} ({mode}): tytuł bez rozmiaru");
        var icon = card.GetLogicalDescendants().OfType<Border>().First(b => b.Classes.Contains("modal-icon"));
        Assert.True(icon.Bounds.Width > 0 && icon.Bounds.Height > 0, $"{name} ({mode}): ikona bez rozmiaru");

        var area = ContentArea(card, root);
        var (inkRatio, bright) = Measure(frame, area);
        // Jasne piksele (pełny kontrast tekstu) tylko w nakładce; w oknie zatrzymana w połowie animacja przygasza tekst.
        Assert.True(inkRatio > 0.01 && (mode != "overlay" || bright > 150),
            $"{name} ({mode}): pusty obszar treści nad przyciskami (piksele różne od tła {inkRatio:P2}, jasne {bright})");
    }

    [AvaloniaTheory]
    [MemberData(nameof(Cases))]
    public void ContentIsRendered(string name, bool overlay)
    {
        using var appStyles = ApplyAppStyles();
        var dialog = Create(name);
        var mode = overlay ? "overlay" : "window";
        Window shot;
        Window host;
        Control card;
        if (overlay)
        {
            var main = new MainWindow { Width = 1270, Height = 960 };
            host = main;
            main.Show();
            _ = dialog.ShowDialog(main);
            Assert.True(dialog.IsInOverlay);
            shot = main;
            card = main.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("modal-card"));
            LetAnimationsRun(card, null);
        }
        else
        {
            var owner = new Window();
            host = owner;
            owner.Show();
            _ = dialog.ShowDialog(owner);
            Assert.False(dialog.IsInOverlay);
            Assert.True(dialog.IsVisible);
            shot = dialog;
            card = (Control)dialog.Content!;
            LetAnimationsRun(card, dialog);
            Assert.True(dialog.Opacity > 0, $"{name} (window): okno Opacity={dialog.Opacity}");
        }

        var frame = shot.CaptureRenderedFrame()!;
        frame.Save(Path.Combine(Path.GetTempPath(), $"sus50-{mode}-{name}.png"), new PngBitmapEncoderOptions());
        AssertContentVisible(name, card, shot, frame, mode);
        dialog.Close();
        // Zamknięte okna nie zostają w platformie i nie spowalniają kolejnych przypadków.
        host.Close();
        Dispatcher.UIThread.RunJobs();
    }
}
