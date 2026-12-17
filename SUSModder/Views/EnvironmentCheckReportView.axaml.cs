using Avalonia.Controls;
using Avalonia.Interactivity;
using SUSModder.ViewModels.Helpers;

namespace SUSModder.Views;

/// <summary>Treść <see cref="EnvironmentCheckReportDialog"/>: wiersze wyników i ich akcje (otwarcie ustawień Windows/Steam).</summary>
public partial class EnvironmentCheckReportView : UserControl
{
    public EnvironmentCheckReportView()
    {
        InitializeComponent();
    }

    private void OnRowActionClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is not EnvironmentCheckRow row)
            return;

        switch (row.Action)
        {
            case EnvironmentCheckAction.OpenWindowsSecurity:
                TryOpen("ms-settings:windowsdefender");
                break;
            case EnvironmentCheckAction.OpenSteam:
                // Instrukcja tekstowa jest zawsze widoczna, więc best-effort wystarczy.
                TryOpen(SteamLinks.AmongUsGameProperties);
                break;
        }
    }

    private static void TryOpen(string uri)
    {
        Services.Desktop.OpenUrl(uri);
    }
}
