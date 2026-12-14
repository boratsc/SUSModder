using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SUSModder.Tests.Support;
using SUSModder.Views;

namespace SUSModder.Tests.Headless;

/// <summary>SUS-70: dialog z hashem (bindingi DataContext) i okno postępu aktualizacji DLL.</summary>
public sealed class HashAndProgressDialogsHeadlessTests : HeadlessViewTestBase
{
    private static T Find<T>(Control root, string name) where T : Control =>
        root.FindControl<T>(name) ?? throw new InvalidOperationException($"Brak kontrolki {name}");

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public void HashDisplay_ShowsHashAndMessageFromConstructor()
    {
        var dialog = new HashDisplayDialog("ABCD1234");
        dialog.Show();

        Assert.Equal("ABCD1234", dialog.Hash);
        Assert.Equal("ABCD1234", Find<TextBox>(dialog, "HashTextBox").Text);
        Assert.Equal("Tools.HashDisplay.SuccessMessage", dialog.Message);
        Assert.Equal("Tools.HashDisplay.WindowTitle", dialog.Title);
    }

    [AvaloniaFact]
    public void HashDisplay_HashBindingFollowsPropertyChange()
    {
        var dialog = new HashDisplayDialog("stary");
        dialog.Show();

        dialog.Hash = "nowy";
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("nowy", Find<TextBox>(dialog, "HashTextBox").Text);
    }

    [AvaloniaFact]
    public void DllUpdateProgress_ShowsModNameAndTitle()
    {
        var dialog = new DllUpdateProgressDialog("MojDll");
        dialog.Show();

        Assert.Equal("MojDll", Find<TextBlock>(dialog, "DllModNameText").Text);
        Assert.Equal("DllManager.UpdateProgress.WindowTitle|MojDll", dialog.Title);
    }

    [AvaloniaFact]
    public void DllUpdateProgress_UpdateProgressSetsPercentAndStatus()
    {
        var dialog = new DllUpdateProgressDialog("MojDll");
        dialog.Show();

        dialog.UpdateProgress(2, 4, "LokacjaA", "Kopiowanie");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("50%", Find<TextBlock>(dialog, "PercentText").Text);
        Assert.Equal("50%", Find<TextBlock>(dialog, "BigPercentText").Text);
        Assert.Equal("DllManager.UpdateProgress.LocationPrefixLokacjaA", Find<TextBlock>(dialog, "CurrentLocationText").Text);
        Assert.Equal("Kopiowanie", Find<TextBlock>(dialog, "StatusText").Text);
    }

    [AvaloniaFact]
    public void DllUpdateProgress_SetCompletedAndErrorUpdateStatus()
    {
        var dialog = new DllUpdateProgressDialog("MojDll");
        dialog.Show();

        dialog.SetCompleted();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("DllManager.UpdateProgress.UpdateCompleted", Find<TextBlock>(dialog, "StatusText").Text);

        dialog.SetError("boom");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("DllManager.UpdateProgress.UpdateError|boom", Find<TextBlock>(dialog, "StatusText").Text);
    }

    [AvaloniaFact]
    public void Changelog_PopulatesVersionDateAndSections()
    {
        var data = new SUSModder.Core.Models.ChangelogData
        {
            Version = "4.1.0",
            Date = "2026-01-01",
            Sections =
            {
                new SUSModder.Core.Models.ChangelogSection
                {
                    Title = "Nowe",
                    Items = { "Punkt A", "Punkt B" }
                }
            }
        };

        var dialog = new ChangelogDialog(data, new FakeLocalizationService());
        dialog.Show();

        // Fake lokalizacji zwraca sam klucz, więc szablon wersji/data pozostaje kluczem.
        Assert.Equal("Changelog.VersionDate", Find<TextBlock>(dialog, "VersionDateText").Text);
        var container = Find<StackPanel>(dialog, "SectionsContainer");
        Assert.Single(container.Children);
    }

    [AvaloniaFact]
    public void Changelog_CloseButtonClosesWindow()
    {
        var data = new SUSModder.Core.Models.ChangelogData { Version = "1", Date = "2026-01-01" };
        var dialog = new ChangelogDialog(data, new FakeLocalizationService());
        dialog.Show();
        var closed = false;
        dialog.Closed += (_, _) => closed = true;

        Click(Find<Button>(dialog, "CloseButton"));
        Dispatcher.UIThread.RunJobs();

        Assert.True(closed);
    }
}
