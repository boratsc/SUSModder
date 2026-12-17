using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using SUSModder.ViewModels;
using SUSModder.Views;
using static SUSModder.Tests.Headless.HeadlessViewHelpers;

namespace SUSModder.Tests.Headless;

/// <summary>
/// SUS-70 partia 5: InfoPanel na prawdziwym MainWindowViewModel. Przycisków z Click (Discord, mail, wsparcie) nie
/// klikamy, bo otwierają URL w systemie; CheckForAppUpdatesCommand nie wykonujemy (uderza w sieć).
/// </summary>
[Collection(HeadlessUiCollection.Name)]
public sealed class InfoPanelHeadlessTests : MainWindowHeadlessTestBase
{
    private async Task<(MainWindowViewModel Vm, InfoPanel Panel, Window Window)> OpenAsync()
    {
        var vm = await CreateViewModelAsync();
        var panel = new InfoPanel { DataContext = vm };
        return (vm, panel, Host(panel));
    }

    [AvaloniaFact]
    public async Task AfterStart_VersionTextIsEmpty()
    {
        var (vm, panel, window) = await OpenAsync();

        // Wersję wczytuje dopiero InitializeApplicationAsync, więc po samym starcie VM pole jest puste.
        Assert.Equal(string.Empty, vm.InfoPanelVersionText);
        Assert.Contains(string.Empty, Texts(panel).Select(t => t ?? "x"));
        window.Close();
    }

    [AvaloniaFact]
    public async Task VersionText_ShowsFormattedAppVersion()
    {
        var (vm, panel, window) = await OpenAsync();

        vm.AppVersion = "9.8.7";
        Dispatcher.UIThread.RunJobs();

        Assert.Contains("About.VersionShort|9.8.7", Texts(panel));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Hero_ShowsAppNameAndTagline()
    {
        var (_, panel, window) = await OpenAsync();

        var texts = Texts(panel).ToArray();
        Assert.Contains("About.AppName", texts);
        Assert.Contains("About.Tagline", texts);
        window.Close();
    }

    [AvaloniaFact]
    public async Task CheckUpdatesButton_IsBoundToCommandAndEnabled()
    {
        var (vm, panel, window) = await OpenAsync();

        var button = ButtonFor(panel, vm.CheckForAppUpdatesCommand);
        Assert.Equal("UI.Menu.CheckAppUpdates", button.Content?.ToString());
        Assert.True(button.IsEnabled);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Credits_ListCreatorGraphicsAndFirstCommunityMember()
    {
        var (_, panel, window) = await OpenAsync();

        var texts = Texts(panel).ToArray();
        Assert.Contains("About.CreatorAndGraphicsHeader", texts);
        Assert.Contains("boracik", texts);
        Assert.Contains("About.CreatorLabel", texts);
        Assert.Contains("Pacia", texts);
        Assert.Contains("About.GraphicsLabel", texts);
        Assert.Contains("pxtrez", texts);
        Assert.Contains("About.FirstCommunityLabel", texts);
        window.Close();
    }

    [AvaloniaFact]
    public async Task SpecialThanks_ListsAllContributorsInOrder()
    {
        var (_, panel, window) = await OpenAsync();

        var chips = All<Border>(panel).Where(b => b.Classes.Contains("thanks-chip"))
            .Select(b => ((TextBlock)b.Child!).Text).ToArray();
        Assert.Equal(new[]
        {
            "notpe", "ma1ked", "bobofrucik", "Pacia", "Hefe", "Sheep aka Syzyf", "ananasia", "tumcio13", "Sylwex", "luki290",
        }, chips);
        Assert.Contains("About.SpecialThanksLabel", Texts(panel));
        Assert.Contains("About.SpecialThanksMessage", Texts(panel));
        window.Close();
    }

    [AvaloniaFact]
    public async Task ContactButtons_HaveTooltipsForDiscordAndEmail()
    {
        var (_, panel, window) = await OpenAsync();

        var tips = All<Button>(panel).Where(b => b.Classes.Contains("contact-icon"))
            .Select(b => ToolTip.GetTip(b)?.ToString()).ToArray();
        Assert.Equal(new[] { "About.Discord", "About.Email" }, tips);
        window.Close();
    }

    [AvaloniaFact]
    public async Task SupportCard_ShowsTitleMessageAndLinkButton()
    {
        var (_, panel, window) = await OpenAsync();

        var texts = Texts(panel).ToArray();
        Assert.Contains("Support.CardTitle", texts);
        Assert.Contains("Support.CardMessage", texts);
        var link = All<Button>(panel).Single(b => b.Content?.ToString() == "Support.CardLink");
        // Przycisk wsparcia obsługuje Click w code-behind, nie komendę z VM.
        Assert.Null(link.Command);
        Assert.True(link.IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task OnlyCheckUpdatesButtonUsesViewModelCommand()
    {
        var (vm, panel, window) = await OpenAsync();

        var withCommand = All<Button>(panel).Where(b => b.Command != null).ToArray();
        Assert.Single(withCommand);
        Assert.Same(vm.CheckForAppUpdatesCommand, withCommand[0].Command);
        // Discord, mail i wsparcie: trzy przyciski bez komendy (obsługa w code-behind).
        Assert.Equal(3, All<Button>(panel).Count(b => b.Command == null));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Footer_ShowsCopyright()
    {
        var (_, panel, window) = await OpenAsync();

        Assert.Contains("About.Copyright", Texts(panel));
        window.Close();
    }

    [AvaloniaFact]
    public async Task NoRequestsLeaveFakeHost()
    {
        var (_, _, window) = await OpenAsync();

        await Task.Delay(300);
        Assert.All(Http.Requests, uri => Assert.Equal(FakeHost, uri.Host));
        window.Close();
    }
}
