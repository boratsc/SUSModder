using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using SUSModder.Core.Configuration;
using SUSModder.Core.Data;
using SUSModder.Core.Services;
using SUSModder.Services;
using SUSModder.ViewModels;
using SUSModder.Views;

namespace SUSModder.Tests.Headless;

/// <summary>
/// Wspólna baza testów ustawień i resetu fabrycznego (SUS-72). Najważniejsze: Desktop.RestartApp() jest od razu
/// przechwycone (inaczej Environment.Exit(0) zabiłby proces testów), a statyki dotykane przez ustawienia wracają do stanu
/// sprzed testu w <see cref="Dispose"/>.
/// </summary>
public abstract class SettingsFlowTestBase : MainWindowHeadlessTestBase
{
    // Setter Application.ApplicationLifetime rzuca po starcie aplikacji, więc podmieniamy pole (tylko w testach).
    private static readonly System.Reflection.FieldInfo LifetimeField = typeof(Application)
        .GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
        .Single(f => f.FieldType == typeof(IApplicationLifetime));

    private IApplicationLifetime? _previousLifetime;
    private bool _lifetimeReplaced;
    private Window? _mainWindow;

    /// <summary>Ile razy kod aplikacji poprosił o restart.</summary>
    protected int RestartCalls { get; private set; }

    /// <summary>Wynik "restartu": false = nowa instancja nie wystartowała (aplikacja zostaje otwarta).</summary>
    protected bool RestartSucceeds { get; set; } = true;

    protected SettingsFlowTestBase()
    {
        Desktop.RestartAppOverride = () =>
        {
            RestartCalls++;
            return RestartSucceeds;
        };
    }

    public override void Dispose()
    {
        Desktop.RestartAppOverride = null;
        if (_lifetimeReplaced)
            LifetimeField.SetValue(Application.Current, _previousLifetime);
        _mainWindow?.Close();
        DeveloperModeSettings.ClearCache();
        base.Dispose();
    }

    /// <summary>Okno główne z nakładką modalną: bez niego Desktop.GetMainWindow() daje null.</summary>
    protected ModalOverlayHost UseMainWindow()
    {
        var host = new ModalOverlayHost();
        _mainWindow = new Window { Width = 1000, Height = 800, Content = new Grid { Children = { host } } };
        _mainWindow.Show();
        _previousLifetime = Application.Current!.ApplicationLifetime;
        _lifetimeReplaced = true;
        LifetimeField.SetValue(Application.Current, new ClassicDesktopStyleApplicationLifetime { MainWindow = _mainWindow });
        return host;
    }

    /// <summary>Tworzy bazę SQLite i VM (bez modów), potem zapisuje wyjściowe ustawienia przez serwis aplikacji.</summary>
    protected async Task<MainWindowViewModel> InitAsync(Action<UserSettings>? seed = null)
    {
        var vm = await CreateViewModelAsync();
        new UserSettingsService().UpdateUserSetting(s =>
        {
            s.Mode = "steam";
            s.ModsInstallPath = ModsRoot;
            seed?.Invoke(s);
        });
        return vm;
    }

    /// <summary>Ustawienia czytane prosto z bazy świeżym repozytorium (bez pamięci podręcznej serwisu).</summary>
    protected UserSettings Stored => new UserSettingsRepository(Db).LoadSettings();

    protected static async Task WaitUntilAsync(Func<bool> condition, string what, int attempts = 1500)
    {
        for (var i = 0; i < attempts && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs();
        Assert.True(condition(), $"Warunek nie został spełniony w limicie czasu: {what}.");
    }

    /// <summary>Czeka na komunikat (MessageDialog) w nakładce okna głównego i zwraca go.</summary>
    protected static async Task<MessageDialog> MessageAsync(ModalOverlayHost host)
    {
        await WaitUntilAsync(() => host.TopDialog is MessageDialog, "okno komunikatu");
        return (MessageDialog)host.TopDialog!;
    }

    /// <summary>Zamyka komunikat jedynym przyciskiem OK i czeka, aż zniknie z nakładki.</summary>
    protected static async Task DismissAsync(ModalOverlayHost host, MessageDialog dialog)
    {
        Click(dialog.GetLogicalDescendants().OfType<Button>().Single());
        await WaitUntilAsync(() => !ReferenceEquals(host.TopDialog, dialog), "zamknięcie komunikatu");
    }

    protected static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }
}
