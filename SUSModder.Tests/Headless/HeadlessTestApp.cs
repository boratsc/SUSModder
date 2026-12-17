using Avalonia;
using Avalonia.Headless;
using Avalonia.Themes.Fluent;
using ReactiveUI.Avalonia.Reactive;
using SUSModder.Tests.Headless;

// Rejestracja dotyczy tylko testów z [AvaloniaFact]/[AvaloniaTheory]; pozostałe testy w assembly
// nie startują platformy Avalonii. Bootstrap jest leniwy: dopiero przy pierwszym [AvaloniaFact].
[assembly: AvaloniaTestApplication(typeof(HeadlessTestAppBuilder))]

namespace SUSModder.Tests.Headless;

/// <summary>
/// Minimalna aplikacja tylko dla testów headless. Celowo NIE używa SUSModder.App
/// (ten podnosi DI, tray, WebView, Velopack); widoki dostają usługi przez podmianę App._serviceProvider
/// w <see cref="HeadlessViewTestBase"/>.
/// </summary>
public sealed class HeadlessTestApp : Application
{
    public override void Initialize() => Styles.Add(new FluentTheme());
}

public static class HeadlessTestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<HeadlessTestApp>()
            // Skia zamiast atrapy rysowania: testy widoczności mogą wyrenderować klatkę (CaptureRenderedFrame).
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            // Jak Program.cs: aktywacja widoków ReactiveUI (MainWindow jest ReactiveWindow i woła WhenActivated).
            .UseReactiveUI(_ => { });
}
