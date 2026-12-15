using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace SUSModder.Controls;

/// <summary>
/// Kilkanaście wolno opadających płatków śniegu jako tło (SUS-79). Nie przechwytuje kliknięć,
/// animuje się tylko wtedy, gdy jest widoczna i w drzewie wizualnym.
/// </summary>
public sealed class SnowOverlay : Control
{
    private const int FlakeCount = 14;
    private static readonly IBrush FlakeBrush = new SolidColorBrush(Colors.White, 0.55);

    // X i faza jako ułamek 0-1, prędkość w wysokościach kontrolki na sekundę, promień w px.
    private readonly (double X, double Phase, double Speed, double Radius)[] _flakes = new (double, double, double, double)[FlakeCount];
    private readonly DispatcherTimer _timer;
    private double _seconds;

    public SnowOverlay()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;

        var random = new Random();
        for (var i = 0; i < FlakeCount; i++)
        {
            _flakes[i] = (random.NextDouble(), random.NextDouble(), 0.03 + random.NextDouble() * 0.04, 1 + random.NextDouble() * 1.5);
        }

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) =>
        {
            _seconds += _timer.Interval.TotalSeconds;
            InvalidateVisual();
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (IsVisible)
        {
            _timer.Start();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _timer.Stop();
        base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        var height = Bounds.Height + 10;
        foreach (var flake in _flakes)
        {
            var fall = (flake.Phase + _seconds * flake.Speed) % 1;
            var x = flake.X * width + Math.Sin(_seconds * 0.6 + flake.Phase * Math.Tau) * 6;
            context.DrawEllipse(FlakeBrush, null, new Point(x, fall * height - 5), flake.Radius, flake.Radius);
        }
    }
}
