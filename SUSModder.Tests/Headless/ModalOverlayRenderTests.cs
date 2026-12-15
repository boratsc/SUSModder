using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SUSModder.Views;

namespace SUSModder.Tests.Headless;

/// <summary>
/// SUS-50: dialog w nakładce jest faktycznie WIDOCZNY (render Skia), nie tylko obecny w drzewie.
/// Regresja z vm201: animacje wejścia okna zostawały na klatce 0% i karta pokazywała same przyciski.
/// Klatki zapisywane w %TEMP% albo /tmp jako sus50-overlay-&lt;dialog&gt;.png do obejrzenia.
/// </summary>
public sealed class ModalOverlayRenderTests : HeadlessViewTestBase
{
    public static TheoryData<string> Dialogs => new()
    {
        nameof(UninstallConfirmDialog), nameof(FactoryResetConfirmDialog), nameof(MessageDialog),
        nameof(ConfirmDialog), nameof(PromptDialog), nameof(UpdateProgressDialog), nameof(DllUpdateProgressDialog)
    };

    private static ModalDialog Create(string name) => name switch
    {
        nameof(UninstallConfirmDialog) => new UninstallConfirmDialog("MojMod", ""),
        nameof(FactoryResetConfirmDialog) => new FactoryResetConfirmDialog(Array.Empty<string>()),
        nameof(MessageDialog) => new MessageDialog("Błąd", "Coś poszło nie tak"),
        nameof(ConfirmDialog) => new ConfirmDialog("Usunąć?", "Na pewno?"),
        nameof(PromptDialog) => new PromptDialog("Nazwa", "Podaj nazwę", "tekst"),
        nameof(UpdateProgressDialog) => new UpdateProgressDialog("MojMod"),
        nameof(DllUpdateProgressDialog) => new DllUpdateProgressDialog("MojDll"),
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };

    /// <summary>Okno z zasobami i stylami aplikacji (jak MainWindow) i nakładką.</summary>
    private static Window OwnerWithAppStyles()
    {
        var owner = new Window { Width = 1000, Height = 800, Content = new Grid { Children = { new ModalOverlayHost() } } };
        var root = new Uri("avares://SUSModder/");
        owner.Resources.MergedDictionaries.Add(new ResourceInclude(root) { Source = new Uri("avares://SUSModder/Themes/DarkTheme.axaml") });
        foreach (var style in new[] { "AnimationStyles", "ModalStyle", "StatusBarStyle" })
            owner.Styles.Add(new StyleInclude(root) { Source = new Uri($"avares://SUSModder/Styles/{style}.axaml") });
        owner.Show();
        return owner;
    }

    private static void LetAnimationsRun()
    {
        for (var i = 0; i < 40; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(20);
        }
    }

    /// <summary>Jasne piksele (tekst, ikona) w górnej części karty, nad paskiem przycisków.</summary>
    private static int BrightPixelsAboveActions(WriteableBitmap frame, Rect card)
    {
        using var buffer = frame.Lock();
        var bytes = new byte[buffer.RowBytes * buffer.Size.Height];
        Marshal.Copy(buffer.Address, bytes, 0, bytes.Length);
        var bright = 0;
        for (var y = (int)card.Top + 10; y < (int)(card.Bottom - 100); y++)
        for (var x = (int)card.Left + 10; x < (int)card.Right - 10; x++)
        {
            var i = y * buffer.RowBytes + x * 4;
            if (bytes[i] + bytes[i + 1] + bytes[i + 2] > 3 * 140)
                bright++;
        }
        return bright;
    }

    [AvaloniaTheory]
    [MemberData(nameof(Dialogs))]
    public void ContentAboveButtonsIsRenderedInOverlay(string name)
    {
        var owner = OwnerWithAppStyles();
        var dialog = Create(name);
        _ = dialog.ShowDialog(owner);
        LetAnimationsRun();

        Assert.True(dialog.IsInOverlay);
        var card = owner.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("modal-card"));

        // Każda widoczna kontrolka treści ma pełną nieprzezroczystość i (tekst/ikona) niezerowy rozmiar.
        foreach (var control in card.GetLogicalDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible))
            Assert.True(control.Opacity == 1, $"{control.GetType().Name} {control.Name} Opacity={control.Opacity}");
        var title = card.GetLogicalDescendants().OfType<TextBlock>().First(t => t.Classes.Contains("modal-title"));
        Assert.True(title.Bounds.Width > 0 && title.Bounds.Height > 0);
        var icon = card.GetLogicalDescendants().OfType<Border>().First(b => b.Classes.Contains("modal-icon"));
        Assert.True(icon.Bounds.Width > 0 && icon.Bounds.Height > 0);

        var frame = owner.CaptureRenderedFrame()!;
        frame.Save(Path.Combine(Path.GetTempPath(), $"sus50-overlay-{name}.png"), new PngBitmapEncoderOptions());
        var cardRect = new Rect(card.TranslatePoint(new Point(), owner)!.Value, card.Bounds.Size);
        Assert.True(BrightPixelsAboveActions(frame, cardRect) > 200, "Karta bez treści nad przyciskami");
    }

    [AvaloniaFact]
    public void WindowModeStillGetsEntranceAnimationClasses()
    {
        var owner = new Window();
        owner.Show();
        var dialog = new UninstallConfirmDialog("MojMod", "");
        _ = dialog.ShowDialog(owner);

        Assert.Contains("modal-fade", dialog.Classes);
        Assert.Contains(dialog.GetLogicalDescendants().OfType<Border>(), b => b.Classes.Contains("modal-icon-anim"));
        Assert.Contains(dialog.GetLogicalDescendants().OfType<Panel>(), p => p.Classes.Contains("content-panel"));
        dialog.Close();
    }
}
